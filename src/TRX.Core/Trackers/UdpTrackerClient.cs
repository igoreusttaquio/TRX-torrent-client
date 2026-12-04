using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace TRX.Core.Trackers;

/// <summary>
/// Anúncio a trackers <c>udp://</c> (BEP 15). São a maioria nos torrents públicos: uma troca
/// de dois pacotes pequenos no lugar de uma conexão HTTP.
/// 1. connect: o tracker devolve um connection id (vale 1 minuto, guardado por tracker);
/// 2. announce: com esse id, devolve intervalo, seeders, leechers e a lista compacta de peers.
/// </summary>
public sealed class UdpTrackerClient
{
    private const long ProtocolId = 0x41727101980;
    private const int ActionConnect = 0, ActionAnnounce = 1, ActionError = 3;
    private static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, (long Id, DateTimeOffset Expires)> _connections = [];
    private readonly Lock _gate = new();
    private readonly uint _key = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));

    /// <summary>
    /// Espera por resposta em cada tentativa. A BEP 15 sugere 15 s dobrando até 8 vezes (uma hora),
    /// longo demais para quem está esperando o download começar: três tentativas, ~10 s no total.
    /// </summary>
    public IReadOnlyList<TimeSpan> Timeouts { get; init; } =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];

    public async Task<TrackerAnnounceResponse> AnnounceAsync(
        Uri announceUrl, TrackerAnnounceRequest request, CancellationToken cancellationToken = default)
    {
        if (announceUrl.Scheme != "udp")
            throw new ArgumentException("Só trackers udp:// aqui.", nameof(announceUrl));
        if (request.PeerId.Length != PeerId.Length)
            throw new ArgumentException($"O peer id precisa ter {PeerId.Length} bytes.", nameof(request));
        if (announceUrl.Port is <= 0 or > 65535)
            throw new TrackerException("O endereço do tracker UDP não tem porta.");

        var endPoint = await ResolveAsync(announceUrl, cancellationToken).ConfigureAwait(false);
        using var socket = new Socket(endPoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Connect(endPoint);
        }
        catch (SocketException e)
        {
            throw new TrackerException($"Não foi possível falar com o tracker: {e.Message}", e);
        }

        var key = endPoint.ToString();
        for (var round = 0; round < 2; round++)
        {
            var connectionId = await GetConnectionIdAsync(socket, key, cancellationToken).ConfigureAwait(false);
            var transaction = NewTransaction();
            var packet = BuildAnnounce(connectionId, transaction, request, _key);
            var reply = await ExchangeAsync(socket, packet, transaction, cancellationToken).ConfigureAwait(false);
            if (reply is null)
            {
                // Sem resposta ao announce: talvez o id tenha vencido do lado do tracker. Pede outro uma vez.
                lock (_gate)
                    _connections.Remove(key);
                continue;
            }
            return ParseAnnounce(reply, endPoint.AddressFamily == AddressFamily.InterNetworkV6);
        }
        throw new TrackerException("O tracker UDP não respondeu.");
    }

    private async Task<long> GetConnectionIdAsync(Socket socket, string key, CancellationToken token)
    {
        lock (_gate)
            if (_connections.TryGetValue(key, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
                return cached.Id;

        var transaction = NewTransaction();
        var packet = new byte[16];
        BinaryPrimitives.WriteInt64BigEndian(packet, ProtocolId);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(8), ActionConnect);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), transaction);
        var reply = await ExchangeAsync(socket, packet, transaction, token).ConfigureAwait(false)
                    ?? throw new TrackerException("O tracker UDP não respondeu.");
        if (BinaryPrimitives.ReadInt32BigEndian(reply) != ActionConnect || reply.Length < 16)
            throw new TrackerException("O tracker UDP mandou uma resposta inesperada.");
        var id = BinaryPrimitives.ReadInt64BigEndian(reply.AsSpan(8));
        lock (_gate)
            _connections[key] = (id, DateTimeOffset.UtcNow + ConnectionLifetime);
        return id;
    }

    /// <summary>Manda e espera a resposta com o mesmo transaction id, repetindo se não vier. Null se nada chegou.</summary>
    private async Task<byte[]?> ExchangeAsync(Socket socket, byte[] packet, uint transaction, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        foreach (var timeout in Timeouts)
        {
            try
            {
                await socket.SendAsync(packet, SocketFlags.None, token).ConfigureAwait(false);
            }
            catch (SocketException e)
            {
                throw new TrackerException($"Não foi possível falar com o tracker: {e.Message}", e);
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    var read = await socket.ReceiveAsync(buffer, SocketFlags.None, wait.Token).ConfigureAwait(false);
                    if (read < 8 || BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4)) != transaction)
                        continue; // resposta velha ou lixo: ignora
                    var reply = buffer.AsSpan(0, read).ToArray();
                    if (BinaryPrimitives.ReadInt32BigEndian(reply) == ActionError)
                    {
                        var message = System.Text.Encoding.UTF8.GetString(reply, 8, reply.Length - 8).Trim();
                        throw new TrackerException($"O tracker recusou o anúncio: {(message.Length > 0 ? message : "sem motivo")}");
                    }
                    return reply;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Passou o tempo desta tentativa: manda de novo.
            }
            catch (SocketException)
            {
                // ICMP "porta inacessível" no Windows vira erro no receive: conta como sem resposta.
                await Task.Delay(timeout, token).ConfigureAwait(false);
            }
        }
        return null;
    }

    public static byte[] BuildAnnounce(long connectionId, uint transaction, TrackerAnnounceRequest request, uint key)
    {
        var packet = new byte[98];
        var span = packet.AsSpan();
        BinaryPrimitives.WriteInt64BigEndian(span, connectionId);
        BinaryPrimitives.WriteInt32BigEndian(span[8..], ActionAnnounce);
        BinaryPrimitives.WriteUInt32BigEndian(span[12..], transaction);
        request.InfoHash.Span.CopyTo(span[16..]);
        request.PeerId.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt64BigEndian(span[56..], request.Downloaded);
        BinaryPrimitives.WriteInt64BigEndian(span[64..], Math.Max(0, request.Left));
        BinaryPrimitives.WriteInt64BigEndian(span[72..], request.Uploaded);
        BinaryPrimitives.WriteInt32BigEndian(span[80..], request.Event switch
        {
            TrackerEvent.Completed => 1,
            TrackerEvent.Started => 2,
            TrackerEvent.Stopped => 3,
            _ => 0,
        });
        // 84: IP = 0 (o tracker usa o de origem do pacote)
        BinaryPrimitives.WriteUInt32BigEndian(span[88..], key);
        BinaryPrimitives.WriteInt32BigEndian(span[92..], request.NumWant ?? -1);
        BinaryPrimitives.WriteUInt16BigEndian(span[96..], (ushort)request.Port);
        return packet;
    }

    public static TrackerAnnounceResponse ParseAnnounce(byte[] reply, bool ipv6)
    {
        if (reply.Length < 20 || BinaryPrimitives.ReadInt32BigEndian(reply) != ActionAnnounce)
            throw new TrackerException("O tracker UDP mandou uma resposta inesperada.");
        var interval = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(8));
        var leechers = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(12));
        var seeders = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(16));

        var size = ipv6 ? 18 : 6;
        var peers = new List<IPEndPoint>();
        for (var offset = 20; offset + size <= reply.Length; offset += size)
        {
            var address = new IPAddress(reply.AsSpan(offset, size - 2));
            var port = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(offset + size - 2));
            if (port != 0 && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any))
                peers.Add(new IPEndPoint(address, port));
        }

        // Intervalo absurdo (0 ou dias): fica entre 1 minuto e 1 hora.
        var seconds = Math.Clamp(interval, 60, 3600);
        return new TrackerAnnounceResponse(TimeSpan.FromSeconds(seconds), null,
            Math.Max(0, seeders), Math.Max(0, leechers), peers, null, null);
    }

    private static async Task<IPEndPoint> ResolveAsync(Uri url, CancellationToken token)
    {
        if (IPAddress.TryParse(url.DnsSafeHost, out var literal))
            return new IPEndPoint(literal, url.Port);
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(url.DnsSafeHost, token).ConfigureAwait(false);
        }
        catch (SocketException e)
        {
            throw new TrackerException($"Não foi possível achar o tracker {url.Host}: {e.Message}", e);
        }
        // IPv4 primeiro: é o que quase todo tracker e peer usa.
        var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                      ?? addresses.FirstOrDefault()
                      ?? throw new TrackerException($"Não foi possível achar o tracker {url.Host}.");
        return new IPEndPoint(address, url.Port);
    }

    private static uint NewTransaction() => BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
}
