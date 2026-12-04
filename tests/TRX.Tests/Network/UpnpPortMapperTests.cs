using System.Net;
using System.Text;
using System.Xml.Linq;
using TRX.Core.Network;

namespace TRX.Tests.Network;

public class UpnpPortMapperTests
{
    private static readonly Uri Location = new("http://192.168.0.1:49152/rootDesc.xml");

    private const string Description = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <device>
            <friendlyName>Roteador da Sala</friendlyName>
            <deviceList><device><deviceList><device>
              <serviceList>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:WANPPPConnection:1</serviceType>
                  <controlURL>/ctl/PPP</controlURL>
                </service>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                  <controlURL>/ctl/IPConn</controlURL>
                </service>
              </serviceList>
            </device></deviceList></device></deviceList>
          </device>
        </root>
        """;

    [Fact]
    public void Acha_o_servico_WANIPConnection_e_monta_a_url_de_controle()
    {
        var service = UpnpPortMapper.ParseDescription(XDocument.Parse(Description), Location);
        Assert.NotNull(service);
        Assert.Equal(new Uri("http://192.168.0.1:49152/ctl/IPConn"), service.Value.ControlUrl);
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", service.Value.ServiceType);
        Assert.Equal("Roteador da Sala", service.Value.Name);
    }

    [Fact]
    public void Recusa_controle_em_outro_endereco()
    {
        var evil = Description.Replace("/ctl/IPConn", "http://10.9.9.9/ctl").Replace("/ctl/PPP", "http://10.9.9.9/ppp");
        Assert.Null(UpnpPortMapper.ParseDescription(XDocument.Parse(evil), Location));
    }

    [Fact]
    public void Resposta_SSDP_so_vale_se_o_LOCATION_for_de_quem_respondeu()
    {
        const string reply = "HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n" +
                             "LOCATION: http://192.168.0.1:49152/rootDesc.xml\r\n\r\n";
        Assert.Equal(Location, UpnpPortMapper.ParseSsdpLocation(reply, IPAddress.Parse("192.168.0.1")));
        Assert.Null(UpnpPortMapper.ParseSsdpLocation(reply, IPAddress.Parse("192.168.0.50")));
        Assert.Null(UpnpPortMapper.ParseSsdpLocation(reply.Replace("http://", "https://"), IPAddress.Parse("192.168.0.1")));
        Assert.Null(UpnpPortMapper.ParseSsdpLocation("NOTIFY * HTTP/1.1\r\nLOCATION: http://192.168.0.1/\r\n", IPAddress.Parse("192.168.0.1")));
    }

    [Fact]
    public async Task Pede_ao_roteador_para_abrir_a_porta_com_SOAP()
    {
        var router = new FakeRouter();
        using var http = new HttpClient(router);
        var gateway = new UpnpGateway(new Uri("http://192.168.0.1:49152/ctl/IPConn"),
            "urn:schemas-upnp-org:service:WANIPConnection:1", IPAddress.Parse("192.168.0.20"), "Roteador");

        await UpnpPortMapper.SoapAsync(http, gateway, "AddPortMapping",
            [("NewExternalPort", "6881"), ("NewProtocol", "TCP"), ("NewInternalClient", "192.168.0.20"), ("NewPortMappingDescription", "TRX <&>")],
            CancellationToken.None);

        var (action, body) = Assert.Single(router.Calls);
        Assert.Equal("\"urn:schemas-upnp-org:service:WANIPConnection:1#AddPortMapping\"", action);
        var xml = XDocument.Parse(body);
        Assert.Equal("6881", xml.Descendants("NewExternalPort").Single().Value);
        Assert.Equal("TRX <&>", xml.Descendants("NewPortMappingDescription").Single().Value);
    }

    [Fact]
    public async Task Erro_do_roteador_vira_UpnpException_com_o_codigo()
    {
        var router = new FakeRouter { FailWith = 718 };
        using var http = new HttpClient(router);
        var gateway = new UpnpGateway(new Uri("http://192.168.0.1/ctl"), "urn:schemas-upnp-org:service:WANIPConnection:1",
            IPAddress.Parse("192.168.0.20"), null);
        var e = await Assert.ThrowsAsync<UpnpException>(() =>
            UpnpPortMapper.SoapAsync(http, gateway, "AddPortMapping", [], CancellationToken.None));
        Assert.Equal(718, e.Code);
        Assert.Contains("outro aparelho", e.Message);
    }

    [Fact]
    public async Task Descricao_com_DTD_e_recusada()
    {
        const string bomb = """<?xml version="1.0"?><!DOCTYPE r [<!ENTITY a "aaaa">]><root>&a;</root>""";
        var router = new FakeRouter { DescriptionXml = bomb };
        using var http = new HttpClient(router);
        await Assert.ThrowsAsync<System.Xml.XmlException>(() =>
            UpnpPortMapper.LoadGatewayAsync(http, Location, CancellationToken.None));
    }

    private static readonly UpnpGateway Gateway = new(new Uri("http://192.168.0.1:49152/ctl/IPConn"),
        "urn:schemas-upnp-org:service:WANIPConnection:1", IPAddress.Parse("192.168.0.20"), "Roteador");

    [Fact]
    public async Task Porta_que_sobrou_de_outra_vez_e_retomada()
    {
        // Este computador fechou sem apagar: o roteador (rígido) recusa com 718 até apagarmos.
        var router = new MappingRouter();
        router.Mappings[(6881, "TCP")] = "192.168.0.20";
        router.Mappings[(6881, "UDP")] = "192.168.0.20";
        using var http = new HttpClient(router);
        await using var mapper = new UpnpPortMapper(http);

        Assert.Equal(6881, await mapper.MapOnceAsync(Gateway, 6881, CancellationToken.None));
        Assert.Equal("192.168.0.20", router.Mappings[(6881, "TCP")]);
        Assert.Contains("DeletePortMapping", router.Actions);
    }

    [Fact]
    public async Task Porta_de_outro_aparelho_faz_usar_a_proxima()
    {
        var router = new MappingRouter();
        router.Mappings[(6881, "TCP")] = "192.168.0.99"; // outro cliente de torrent na rede
        using var http = new HttpClient(router);
        await using var mapper = new UpnpPortMapper(http);

        Assert.Equal(6882, await mapper.MapOnceAsync(Gateway, 6881, CancellationToken.None));
        Assert.Equal("192.168.0.99", router.Mappings[(6881, "TCP")]); // não mexeu no dos outros
        Assert.Equal("192.168.0.20", router.Mappings[(6882, "TCP")]);
        Assert.Equal("192.168.0.20", router.Mappings[(6882, "UDP")]);
        Assert.False(router.Mappings.ContainsKey((6881, "UDP")));
    }

    /// <summary>Roteador que guarda as portas abertas e recusa (718) qualquer porta já usada.</summary>
    private sealed class MappingRouter : HttpMessageHandler
    {
        public Dictionary<(int Port, string Protocol), string> Mappings { get; } = [];
        public List<string> Actions { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var action = request.Headers.GetValues("SOAPAction").Single().Trim('"').Split('#')[1];
            Actions.Add(action);
            var xml = XDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            string Arg(string name) => xml.Descendants(name).Single().Value;
            var key = (int.Parse(Arg("NewExternalPort")), Arg("NewProtocol"));
            switch (action)
            {
                case "AddPortMapping" when Mappings.ContainsKey(key):
                    return Fault(718);
                case "AddPortMapping":
                    Mappings[key] = Arg("NewInternalClient");
                    return Ok("");
                case "DeletePortMapping":
                    return Mappings.Remove(key) ? Ok("") : Fault(714);
                case "GetSpecificPortMappingEntry":
                    return Mappings.TryGetValue(key, out var client)
                        ? Ok($"<NewInternalClient>{client}</NewInternalClient>")
                        : Fault(714);
                default:
                    return Fault(401);
            }
        }

        private static HttpResponseMessage Ok(string inner) => new(HttpStatusCode.OK)
        {
            Content = new StringContent($"""<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:R xmlns:u="x">{inner}</u:R></s:Body></s:Envelope>""",
                Encoding.UTF8, "text/xml"),
        };

        private static HttpResponseMessage Fault(int code) => new(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent($"""<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><s:Fault><detail><UPnPError xmlns="urn:schemas-upnp-org:control-1-0"><errorCode>{code}</errorCode></UPnPError></detail></s:Fault></s:Body></s:Envelope>""",
                Encoding.UTF8, "text/xml"),
        };
    }

    private sealed class FakeRouter : HttpMessageHandler
    {
        public List<(string Action, string Body)> Calls { get; } = [];
        public int? FailWith { get; init; }
        public string DescriptionXml { get; init; } = Description;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(DescriptionXml, Encoding.UTF8, "text/xml") };

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.Headers.GetValues("SOAPAction").Single(), body));
            if (FailWith is { } code)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent($"""
                        <?xml version="1.0"?>
                        <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><s:Fault>
                          <detail><UPnPError xmlns="urn:schemas-upnp-org:control-1-0"><errorCode>{code}</errorCode>
                          <errorDescription>ConflictInMappingEntry</errorDescription></UPnPError></detail>
                        </s:Fault></s:Body></s:Envelope>
                        """, Encoding.UTF8, "text/xml"),
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body/></s:Envelope>""",
                    Encoding.UTF8, "text/xml"),
            };
        }
    }
}
