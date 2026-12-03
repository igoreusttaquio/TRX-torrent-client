using System.Net;
using System.Text;
using TRX.Core.Trackers;

namespace TRX.Tests.Trackers;

public class TrackerResponseParserTests
{
    private static TrackerAnnounceResponse Parse(byte[] body) => TrackerResponseParser.Parse(body);

    private static byte[] Bytes(params object[] parts)
    {
        var buffer = new List<byte>();
        foreach (var part in parts)
            buffer.AddRange(part as byte[] ?? Encoding.ASCII.GetBytes((string)part));
        return [.. buffer];
    }

    [Fact]
    public void Le_lista_compacta_ipv4()
    {
        byte[] peers = [10, 0, 0, 1, 0x1A, 0xE1, 192, 168, 1, 20, 0xC8, 0xD5];
        var response = Parse(Bytes("d8:completei5e10:incompletei3e8:intervali1800e5:peers12:", peers, "e"));

        Assert.Equal(TimeSpan.FromMinutes(30), response.Interval);
        Assert.Equal(5, response.Seeders);
        Assert.Equal(3, response.Leechers);
        Assert.Equal(
            [new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881), new IPEndPoint(IPAddress.Parse("192.168.1.20"), 51413)],
            response.Peers);
    }

    [Fact]
    public void Le_lista_compacta_ipv6()
    {
        var address = IPAddress.Parse("2001:db8::1");
        var peers6 = Bytes(address.GetAddressBytes(), new byte[] { 0x1A, 0xE1 });
        var response = Parse(Bytes("d8:intervali60e5:peers0:6:peers618:", peers6, "e"));

        Assert.Equal(new IPEndPoint(address, 6881), Assert.Single(response.Peers));
    }

    [Fact]
    public void Le_lista_de_peers_em_dicionarios()
    {
        var response = Parse(Bytes(
            "d8:intervali60e5:peersl",
            "d2:ip8:10.0.0.27:peer id20:aaaaaaaaaaaaaaaaaaaa4:porti6881ee",
            "d2:ip11:não é um ip4:porti1ee", // ignorado
            "ee"));

        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881), Assert.Single(response.Peers));
    }

    [Fact]
    public void Le_campos_opcionais()
    {
        var response = Parse(Bytes(
            "d8:intervali900e12:min intervali60e5:peers0:10:tracker id3:abc15:warning message5:cuidae"));

        Assert.Equal(TimeSpan.FromSeconds(60), response.MinInterval);
        Assert.Equal("abc", response.TrackerId);
        Assert.Equal("cuida", response.WarningMessage);
        Assert.Null(response.Seeders);
        Assert.Empty(response.Peers);
    }

    [Fact]
    public void Ignora_peers_repetidos_e_porta_zero()
    {
        byte[] peers = [1, 2, 3, 4, 0, 80, 1, 2, 3, 4, 0, 80, 5, 6, 7, 8, 0, 0];
        var response = Parse(Bytes("d8:intervali60e5:peers18:", peers, "e"));
        Assert.Equal(new IPEndPoint(IPAddress.Parse("1.2.3.4"), 80), Assert.Single(response.Peers));
    }

    [Fact]
    public void Failure_reason_vira_excecao_com_a_mensagem()
    {
        var error = Assert.Throws<TrackerException>(() => Parse(Bytes("d14:failure reason17:torrent not founde")));
        Assert.Contains("torrent not found", error.Message);
    }

    [Theory]
    [InlineData("<html>erro</html>")]
    [InlineData("d5:peers0:e")] // sem interval
    [InlineData("d8:intervali60e5:peers5:abcdee")] // compacto com tamanho que não é múltiplo de 6
    public void Recusa_respostas_invalidas(string body)
        => Assert.Throws<TrackerException>(() => Parse(Encoding.UTF8.GetBytes(body)));
}
