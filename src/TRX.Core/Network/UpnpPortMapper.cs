using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TRX.Core.Network;

public enum UpnpState
{
    /// <summary>Ainda não começou ou foi desligado.</summary>
    Off,
    Searching,
    /// <summary>A porta está aberta no roteador.</summary>
    Mapped,
    /// <summary>Nenhum roteador com UPnP respondeu (desligado no roteador, ou rede sem UPnP).</summary>
    NoRouter,
    /// <summary>O roteador respondeu mas recusou abrir a porta.</summary>
    Failed,
}

/// <param name="ExternalPort">A porta aberta no roteador; pode ser outra se a do TRX já era de outro aparelho.</param>
public sealed record UpnpStatus(UpnpState State, string? Message = null, IPAddress? ExternalAddress = null, string? Router = null,
    int? ExternalPort = null);

/// <summary>Um roteador (Internet Gateway Device) e o serviço que abre portas nele.</summary>
public sealed record UpnpGateway(Uri ControlUrl, string ServiceType, IPAddress LocalAddress, string? Name);

/// <summary>
/// Abre a porta do TRX no roteador por UPnP IGD: sem isso, quem está atrás de NAT só conecta
/// para fora e perde metade dos peers. Abre TCP (peers) e UDP (DHT) na mesma porta, renova
/// antes de vencer e fecha ao sair.
/// Cuidados: só aceita roteador da rede local (o endereço da descrição precisa ser o mesmo que
/// respondeu), lê o XML sem DTD e com tamanho limitado.
/// </summary>
public sealed class UpnpPortMapper(HttpClient httpClient) : IAsyncDisposable
{
    private const string Description = "TRX Torrent";
    private static readonly IPEndPoint SsdpGroup = new(IPAddress.Parse("239.255.255.250"), 1900);
    private static readonly TimeSpan Lease = TimeSpan.FromHours(1);
    private const int MaxXmlBytes = 256 * 1024;

    private readonly CancellationTokenSource _stop = new();
    private UpnpGateway? _gateway;
    private int _port;
    private int _externalPort;
    private bool _permanentLease;
    private Task? _loop;

    public UpnpStatus Status { get; private set; } = new(UpnpState.Off);

    public event Action<UpnpStatus>? StatusChanged;

    /// <summary>Procura o roteador e abre <paramref name="port"/>; depois renova sozinho.</summary>
    public void Start(int port)
    {
        if (_loop is not null || port is <= 0 or > 65535)
            return;
        _port = port;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                if (_gateway is null)
                {
                    SetStatus(new UpnpStatus(UpnpState.Searching, "Procurando o roteador"));
                    _gateway = await DiscoverAsync(httpClient, token).ConfigureAwait(false);
                }
                if (_gateway is null)
                {
                    SetStatus(new UpnpStatus(UpnpState.NoRouter, "Nenhum roteador com UPnP respondeu"));
                    wait = TimeSpan.FromMinutes(10);
                }
                else
                {
                    await MapAsync(_gateway, token).ConfigureAwait(false);
                    var external = await GetExternalAddressAsync(_gateway, token).ConfigureAwait(false);
                    SetStatus(new UpnpStatus(UpnpState.Mapped,
                        _externalPort == _port ? $"Porta {_port} aberta no roteador" : $"Porta {_externalPort} do roteador leva à {_port} daqui",
                        external, _gateway.Name, _externalPort));
                    // Renova bem antes de a reserva vencer (ou de vez em quando, se for permanente).
                    wait = TimeSpan.FromMinutes(20);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (UpnpException e)
            {
                SetStatus(new UpnpStatus(UpnpState.Failed, e.Message, Router: _gateway?.Name));
                wait = TimeSpan.FromMinutes(10);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or IOException or XmlException or OperationCanceledException)
            {
                // Roteador sumiu ou mudou (troca de rede): procura de novo depois.
                _gateway = null;
                SetStatus(new UpnpStatus(UpnpState.NoRouter, "O roteador parou de responder"));
                wait = TimeSpan.FromMinutes(5);
            }
            try
            {
                await Task.Delay(wait, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Abre a porta neste roteador uma vez e devolve a porta externa usada (para os testes).</summary>
    internal async Task<int> MapOnceAsync(UpnpGateway gateway, int port, CancellationToken token)
    {
        _port = port;
        await MapAsync(gateway, token).ConfigureAwait(false);
        return _externalPort;
    }

    /// <summary>Quantas portas externas tentar quando a do TRX já é de outro aparelho da rede.</summary>
    private const int PortAttempts = 10;

    /// <summary>
    /// Abre TCP e UDP. Se a porta já está reservada para este computador (sobra de outra vez),
    /// apaga e abre de novo; se é de outro aparelho, tenta a próxima porta externa.
    /// </summary>
    private async Task MapAsync(UpnpGateway gateway, CancellationToken token)
    {
        var start = _externalPort == 0 ? _port : _externalPort;
        for (var attempt = 0; attempt < PortAttempts; attempt++)
        {
            var external = start + attempt;
            if (external > 65535)
                break;
            if (await TryMapPortAsync(gateway, external, token).ConfigureAwait(false))
            {
                _externalPort = external;
                return;
            }
        }
        throw new UpnpException(718, $"O roteador já usa as portas {start} a {start + PortAttempts - 1} para outros aparelhos");
    }

    /// <summary>True se TCP e UDP ficaram abertos em <paramref name="external"/>; false se outro aparelho já usa.</summary>
    private async Task<bool> TryMapPortAsync(UpnpGateway gateway, int external, CancellationToken token)
    {
        foreach (var protocol in new[] { "TCP", "UDP" })
        {
            try
            {
                await AddWithLeaseFallbackAsync(gateway, protocol, external, token).ConfigureAwait(false);
            }
            catch (UpnpException e) when (e.Code == 718)
            {
                var owner = await GetMappingClientAsync(gateway, protocol, external, token).ConfigureAwait(false);
                if (owner is null || !owner.Equals(gateway.LocalAddress))
                {
                    System.Diagnostics.Trace.WriteLine($"UPnP: porta {external}/{protocol} é de outro aparelho");
                    if (protocol == "UDP")
                        await DeleteAsync(gateway, "TCP", external, token).ConfigureAwait(false);
                    return false;
                }
                // É nossa (o TRX fechou sem apagar): apaga e abre de novo, com a reserva de agora.
                await DeleteAsync(gateway, protocol, external, token).ConfigureAwait(false);
                await AddWithLeaseFallbackAsync(gateway, protocol, external, token).ConfigureAwait(false);
            }
        }
        return true;
    }

    private async Task AddWithLeaseFallbackAsync(UpnpGateway gateway, string protocol, int external, CancellationToken token)
    {
        try
        {
            await AddMappingAsync(gateway, protocol, external, _permanentLease ? TimeSpan.Zero : Lease, token).ConfigureAwait(false);
        }
        catch (UpnpException e) when (e.Code == 725 && !_permanentLease)
        {
            // OnlyPermanentLeasesSupported: roteadores antigos só aceitam reserva sem prazo.
            _permanentLease = true;
            await AddMappingAsync(gateway, protocol, external, TimeSpan.Zero, token).ConfigureAwait(false);
        }
    }

    private async Task<IPAddress?> GetMappingClientAsync(UpnpGateway gateway, string protocol, int external, CancellationToken token)
    {
        try
        {
            var reply = await SoapAsync(httpClient, gateway, "GetSpecificPortMappingEntry",
                [("NewRemoteHost", ""), ("NewExternalPort", external.ToString()), ("NewProtocol", protocol)], token).ConfigureAwait(false);
            return reply.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewInternalClient") is { } element
                   && IPAddress.TryParse(element.Value.Trim(), out var address) ? address : null;
        }
        catch (UpnpException)
        {
            return null;
        }
    }

    private async Task DeleteAsync(UpnpGateway gateway, string protocol, int external, CancellationToken token)
    {
        try
        {
            await SoapAsync(httpClient, gateway, "DeletePortMapping",
                [("NewRemoteHost", ""), ("NewExternalPort", external.ToString()), ("NewProtocol", protocol)], token).ConfigureAwait(false);
        }
        catch (UpnpException)
        {
            // Já não existia.
        }
    }

    private Task AddMappingAsync(UpnpGateway gateway, string protocol, int external, TimeSpan lease, CancellationToken token) =>
        SoapAsync(httpClient, gateway, "AddPortMapping",
        [
            ("NewRemoteHost", ""),
            ("NewExternalPort", external.ToString()),
            ("NewProtocol", protocol),
            ("NewInternalPort", _port.ToString()),
            ("NewInternalClient", gateway.LocalAddress.ToString()),
            ("NewEnabled", "1"),
            ("NewPortMappingDescription", Description),
            ("NewLeaseDuration", ((int)lease.TotalSeconds).ToString()),
        ], token);

    private async Task<IPAddress?> GetExternalAddressAsync(UpnpGateway gateway, CancellationToken token)
    {
        try
        {
            var reply = await SoapAsync(httpClient, gateway, "GetExternalIPAddress", [], token).ConfigureAwait(false);
            return reply.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress") is { } element
                   && IPAddress.TryParse(element.Value.Trim(), out var address) ? address : null;
        }
        catch (UpnpException)
        {
            return null;
        }
    }

    private static readonly string[] SearchTargets =
    [
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
    ];

    /// <summary>
    /// Manda M-SEARCH em cada placa de rede ativa (duas vezes: UDP se perde) e usa o primeiro
    /// roteador que tiver o serviço de abrir portas.
    /// </summary>
    public static async Task<UpnpGateway?> DiscoverAsync(HttpClient http, CancellationToken token, TimeSpan? listen = null)
    {
        var sockets = new List<Socket>();
        try
        {
            foreach (var local in LocalAddresses())
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    socket.Bind(new IPEndPoint(local, 0));
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                    sockets.Add(socket);
                }
                catch (SocketException)
                {
                    socket.Dispose();
                }
            }
            if (sockets.Count == 0)
                return null;

            using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(listen ?? TimeSpan.FromSeconds(4));
            var found = new TaskCompletionSource<UpnpGateway?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seen = new HashSet<Uri>();
            var listeners = sockets.Select(s => ListenAsync(s, http, seen, found, window.Token)).ToList();

            for (var round = 0; round < 2 && !found.Task.IsCompleted; round++)
            {
                foreach (var socket in sockets)
                    foreach (var target in SearchTargets)
                    {
                        var search = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n" + $"ST: {target}\r\n\r\n";
                        try
                        {
                            await socket.SendToAsync(Encoding.ASCII.GetBytes(search), SocketFlags.None, SsdpGroup, token).ConfigureAwait(false);
                        }
                        catch (SocketException)
                        {
                        }
                    }
                try
                {
                    await Task.WhenAny(found.Task, Task.Delay(TimeSpan.FromSeconds(1), window.Token)).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            var all = Task.WhenAll(listeners);
            await Task.WhenAny(found.Task, all).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return found.Task.IsCompleted ? await found.Task.ConfigureAwait(false) : null;
        }
        finally
        {
            foreach (var socket in sockets)
                socket.Dispose();
        }
    }

    private static async Task ListenAsync(Socket socket, HttpClient http, HashSet<Uri> seen,
        TaskCompletionSource<UpnpGateway?> found, CancellationToken token)
    {
        var buffer = new byte[8 * 1024];
        while (!token.IsCancellationRequested && !found.Task.IsCompleted)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested || e is ObjectDisposedException)
                    return;
                continue;
            }
            var from = ((IPEndPoint)result.RemoteEndPoint).Address;
            var location = ParseSsdpLocation(Encoding.ASCII.GetString(buffer, 0, result.ReceivedBytes), from);
            if (location is null)
                continue;
            lock (seen)
                if (!seen.Add(location))
                    continue;
            try
            {
                if (await LoadGatewayAsync(http, location, token).ConfigureAwait(false) is { } gateway)
                    found.TrySetResult(gateway);
            }
            catch (Exception e) when (e is HttpRequestException or XmlException or IOException or UpnpException
                                          or OperationCanceledException or SocketException)
            {
                // Outro aparelho UPnP (TV, impressora) ou descrição quebrada: espera o próximo.
                System.Diagnostics.Trace.WriteLine($"UPnP: {location} não serve: {e.Message}");
            }
        }
    }

    /// <summary>Endereços IPv4 das placas ativas que têm gateway (as que levam à internet).</summary>
    private static IEnumerable<IPAddress> LocalAddresses()
    {
        var result = new List<IPAddress>();
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                continue;
            var props = nic.GetIPProperties();
            if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                continue;
            result.AddRange(props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address));
        }
        return result.Count > 0 ? result : [IPAddress.Any];
    }

    /// <summary>
    /// O LOCATION de uma resposta SSDP, se for http e apontar para quem respondeu
    /// (um aparelho não pode mandar o TRX buscar XML em outro endereço).
    /// </summary>
    public static Uri? ParseSsdpLocation(string response, IPAddress from)
    {
        if (!response.StartsWith("HTTP/1.1 200", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var line in response.Split("\r\n"))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || !line[..colon].Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Uri.TryCreate(line[(colon + 1)..].Trim(), UriKind.Absolute, out var url) || url.Scheme != "http")
                return null;
            return IPAddress.TryParse(url.Host, out var host) && host.Equals(from) ? url : null;
        }
        return null;
    }

    /// <summary>Lê a descrição do aparelho e acha o serviço WANIPConnection (ou WANPPPConnection).</summary>
    public static async Task<UpnpGateway?> LoadGatewayAsync(HttpClient http, Uri location, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var xml = await ReadXmlAsync(response.Content, timeout.Token).ConfigureAwait(false);
        if (ParseDescription(xml, location) is not { } service)
            return null;
        return new UpnpGateway(service.ControlUrl, service.ServiceType, LocalAddressFor(location), service.Name);
    }

    public static (Uri ControlUrl, string ServiceType, string? Name)? ParseDescription(XDocument xml, Uri location)
    {
        var elements = xml.Descendants().ToList();
        var baseText = elements.FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        var baseUrl = Uri.TryCreate(baseText, UriKind.Absolute, out var b) && b.Host == location.Host ? b : location;
        var name = elements.FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value.Trim();

        // IP antes de PPP: num modem com os dois, o IP é o que está em uso quase sempre.
        foreach (var wanted in new[] { "WANIPConnection", "WANPPPConnection" })
            foreach (var service in elements.Where(e => e.Name.LocalName == "service"))
            {
                string? Child(string local) => service.Elements().FirstOrDefault(c => c.Name.LocalName == local)?.Value.Trim();
                var type = Child("serviceType");
                var control = Child("controlURL");
                if (type is null || control is null || !type.StartsWith($"urn:schemas-upnp-org:service:{wanted}:", StringComparison.Ordinal))
                    continue;
                if (!Uri.TryCreate(baseUrl, control, out var url) || url.Scheme != "http" || url.Host != location.Host)
                    continue;
                return (url, type, string.IsNullOrEmpty(name) ? null : name);
            }
        return null;
    }

    /// <summary>Chama uma ação SOAP do serviço; erro UPnP vira <see cref="UpnpException"/> com o código.</summary>
    public static async Task<XDocument> SoapAsync(HttpClient http, UpnpGateway gateway, string action,
        IReadOnlyList<(string Name, string Value)> args, CancellationToken token)
    {
        var body = new StringBuilder()
            .Append("<?xml version=\"1.0\"?>")
            .Append("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">")
            .Append("<s:Body><u:").Append(action).Append(" xmlns:u=\"").Append(SecurityElement.Escape(gateway.ServiceType)).Append("\">");
        foreach (var (name, value) in args)
            body.Append('<').Append(name).Append('>').Append(SecurityElement.Escape(value)).Append("</").Append(name).Append('>');
        body.Append("</u:").Append(action).Append("></s:Body></s:Envelope>");

        using var request = new HttpRequestMessage(HttpMethod.Post, gateway.ControlUrl)
        {
            Content = new StringContent(body.ToString(), Encoding.UTF8),
        };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/xml; charset=\"utf-8\"");
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{gateway.ServiceType}#{action}\"");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        XDocument? xml = null;
        try
        {
            xml = await ReadXmlAsync(response.Content, timeout.Token).ConfigureAwait(false);
        }
        catch (XmlException) when (!response.IsSuccessStatusCode)
        {
        }
        if (response.IsSuccessStatusCode && xml is not null)
            return xml;

        var code = xml?.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorCode")?.Value.Trim();
        var text = xml?.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorDescription")?.Value.Trim();
        var number = int.TryParse(code, out var n) ? n : 0;
        throw new UpnpException(number, Explain(number, text, (int)response.StatusCode));
    }

    private static string Explain(int code, string? text, int http) => code switch
    {
        718 => "O roteador já usa essa porta para outro aparelho",
        725 => "O roteador só aceita portas permanentes",
        606 or 401 => "O roteador não deixa abrir portas (UPnP restrito)",
        0 => $"O roteador recusou (HTTP {http})",
        _ => $"O roteador recusou: {text ?? "erro " + code}",
    };

    private static async Task<XDocument> ReadXmlAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > MaxXmlBytes)
            throw new XmlException("Descrição UPnP grande demais.");
        await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxXmlBytes)
                throw new XmlException("Descrição UPnP grande demais.");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        using var reader = XmlReader.Create(buffer, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    /// <summary>O endereço deste computador na rede do roteador (o que o roteador deve usar para encaminhar).</summary>
    private static IPAddress LocalAddressFor(Uri location)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect(IPAddress.Parse(location.Host), location.Port);
        return ((IPEndPoint)probe.LocalEndPoint!).Address;
    }

    private void SetStatus(UpnpStatus status)
    {
        System.Diagnostics.Trace.WriteLine($"UPnP: {status.State} {status.Message}");
        Status = status;
        StatusChanged?.Invoke(status);
    }

    /// <summary>Para de renovar e fecha a porta no roteador (no máximo 2 s).</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
            await _loop.ConfigureAwait(false);
        if (_gateway is { } gateway && Status.State == UpnpState.Mapped)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await Task.WhenAll(DeleteAsync(gateway, "TCP", _externalPort, timeout.Token),
                    DeleteAsync(gateway, "UDP", _externalPort, timeout.Token)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
            {
                // Melhor esforço: a reserva vence sozinha em uma hora.
            }
        }
        _stop.Dispose();
    }
}

public sealed class UpnpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
