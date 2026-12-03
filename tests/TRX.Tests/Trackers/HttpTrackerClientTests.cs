using System.Net;
using System.Text;
using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Tests.Trackers;

public class HttpTrackerClientTests
{
    private static readonly InfoHash Hash = InfoHash.FromHex("a1dfefec1a9dd7fa8a041ebeeea271db55126d2f");
    private static readonly byte[] TestPeerId = "-TX0100-abcdefghijkl"u8.ToArray();

    private static TrackerAnnounceRequest Request(TrackerEvent trackerEvent = TrackerEvent.Started) => new(
        Hash, TestPeerId, Port: 6881, Uploaded: 0, Downloaded: 10, Left: 990, trackerEvent);

    [Fact]
    public void Codifica_bytes_crus_em_porcentagem()
    {
        byte[] bytes = [0x12, 0x34, (byte)'a', (byte)'~', (byte)' ', 0xFF, (byte)'/'];
        Assert.Equal("%124a~%20%FF%2F", HttpTrackerClient.PercentEncode(bytes));
    }

    [Fact]
    public void Monta_a_url_do_anuncio()
    {
        var url = HttpTrackerClient.BuildAnnounceUrl(new Uri("https://tracker.exemplo/announce"), Request());

        Assert.Equal(
            "https://tracker.exemplo/announce" +
            "?info_hash=%A1%DF%EF%EC%1A%9D%D7%FA%8A%04%1E%BE%EE%A2q%DBU%12m%2F" +
            "&peer_id=-TX0100-abcdefghijkl&port=6881&uploaded=0&downloaded=10&left=990&compact=1&event=started",
            url.AbsoluteUri);
    }

    [Fact]
    public void Preserva_a_query_que_o_tracker_ja_tem_e_omite_evento_vazio()
    {
        var url = HttpTrackerClient.BuildAnnounceUrl(
            new Uri("http://tracker.exemplo/announce?passkey=xyz"), Request(TrackerEvent.None));

        Assert.StartsWith("http://tracker.exemplo/announce?passkey=xyz&info_hash=", url.AbsoluteUri);
        Assert.DoesNotContain("event=", url.AbsoluteUri);
    }

    [Fact]
    public void Peer_id_gerado_tem_prefixo_e_20_bytes()
    {
        var id = PeerId.Generate();
        Assert.Equal(20, id.Length);
        Assert.StartsWith("-TX0100-", Encoding.ASCII.GetString(id));
        Assert.NotEqual(id, PeerId.Generate());
    }

    [Fact]
    public async Task Anuncia_e_le_os_peers()
    {
        byte[] peers = [127, 0, 0, 1, 0x1A, 0xE1];
        var body = Encoding.ASCII.GetBytes("d8:intervali1800e5:peers6:").Concat(peers).Append((byte)'e').ToArray();
        var handler = new FakeHandler(HttpStatusCode.OK, body);
        var client = new HttpTrackerClient(new HttpClient(handler));

        var response = await client.AnnounceAsync(new Uri("http://tracker.exemplo/announce"), Request());

        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 6881), Assert.Single(response.Peers));
        Assert.Contains("info_hash=%A1%DF%EF%EC", handler.LastRequest!.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Erro_http_vira_TrackerException()
    {
        var client = new HttpTrackerClient(new HttpClient(new FakeHandler(HttpStatusCode.NotFound, [])));
        await Assert.ThrowsAsync<TrackerException>(
            () => client.AnnounceAsync(new Uri("http://tracker.exemplo/announce"), Request()));
    }

    [Fact]
    public async Task Recusa_tracker_udp()
    {
        var client = new HttpTrackerClient(new HttpClient(new FakeHandler(HttpStatusCode.OK, [])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => client.AnnounceAsync(new Uri("udp://tracker.exemplo:1337"), Request()));
    }

    private sealed class FakeHandler(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }
}
