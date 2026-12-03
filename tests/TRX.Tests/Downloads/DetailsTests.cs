using System.Text;
using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Torrents;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

public class DetailsTests
{
    private static readonly DownloadOptions Offline = new() { UseTrackers = false, PeerRetryDelay = TimeSpan.FromMilliseconds(200) };

    [Theory]
    [InlineData("-qB5120-abcdefghijkl", "qBittorrent 5.1.2")]
    [InlineData("-TR4060-abcdefghijkl", "Transmission 4.0.6")]
    [InlineData("-TR2940-abcdefghijkl", "Transmission 2.94")]
    [InlineData("-DE2110-abcdefghijkl", "Deluge 2.1.1")]
    [InlineData("-LT2A00-abcdefghijkl", "libtorrent 2.10")]
    [InlineData("-TX0001-abcdefghijkl", "TRX 0.0.0.1")]
    [InlineData("-ZZ1000-abcdefghijkl", "ZZ 1.0")]
    [InlineData("M7-2-2--abcdefghijkl", "Mainline")]
    [InlineData("xxxxxxxxxxxxxxxxxxxx", "Desconhecido")]
    public void Nome_do_cliente_pelo_peer_id(string peerId, string expected)
        => Assert.Equal(expected, PeerClient.Describe(Encoding.ASCII.GetBytes(peerId)));

    [Fact]
    public void Magnet_tem_hash_nome_tamanho_e_trackers()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.5-live-server-amd64.iso.torrent");
        var torrent = TorrentMetainfo.Parse(File.ReadAllBytes(path));

        var magnet = torrent.ToMagnetLink();

        Assert.StartsWith("magnet:?xt=urn:btih:a3b4136a174e30b121a6bb6ab75b577ea7eda5f3&dn=ubuntu-24.04.5-live-server-amd64.iso&xl=4080486400", magnet);
        Assert.Contains("&tr=https%3A%2F%2Ftorrent.ubuntu.com%2Fannounce", magnet);
    }

    [Fact]
    public async Task Detalhes_mostram_o_peer_os_pedacos_e_a_disponibilidade()
    {
        var torrent = TestTorrent.Create(32 * 1024, ("filme.mkv", 400_000));
        using var root = new TempDirectory();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(40));
        await using var downloader = new TorrentDownloader(torrent.Metainfo, root.Path,
            Offline with { SeedAfterCompletion = false });
        downloader.AddPeers([seeder.EndPoint]);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = downloader.RunAsync(cts.Token);

        TorrentDetails details;
        do
        {
            await Task.Delay(20, cts.Token);
            details = downloader.GetDetails();
        } while (details.Peers.Count == 0 || !details.Pieces.Contains(PieceState.Have));

        var peer = Assert.Single(details.Peers);
        Assert.Equal(seeder.EndPoint, peer.EndPoint);
        Assert.False(peer.Incoming);
        Assert.Equal(1.0, peer.Progress);
        Assert.Equal(1, details.ConnectedSeeds);
        Assert.All(details.Availability, copies => Assert.Equal(1, copies));
        Assert.Equal(torrent.Metainfo.PieceCount, details.Pieces.Length);

        var health = TorrentHealth.Evaluate(downloader.GetStatus(), details);
        Assert.Equal(HealthLevel.Good, health.Level); // 1 seed, 1 cópia de cada

        await run;
        Assert.All(downloader.GetDetails().Pieces, p => Assert.Equal(PieceState.Have, p));
    }

    [Fact]
    public void Saude_avisa_quando_falta_pedaco_sem_copia()
    {
        var status = new DownloadStatus(DownloadState.Downloading, 1, 3, 10, 30, 10, 1, 1, null);
        var details = new TorrentDetails(
            [new PeerInfo(new(System.Net.IPAddress.Loopback, 1), "x", false, 0.33, 0, 0, false, true, false)],
            [], [PieceState.Have, PieceState.Missing, PieceState.Missing], [1, 1, 0], 0, 0, TimeSpan.Zero);

        var health = TorrentHealth.Evaluate(status, details);

        Assert.Equal(HealthLevel.AtRisk, health.Level);
        Assert.Contains("1 pedaço não tem", health.Explanation);
    }

    [Fact]
    public async Task Ratio_e_totais_sobrevivem_ao_reabrir()
    {
        var torrent = TestTorrent.CreateWithSeed(5, 32 * 1024, ("filme.mkv", 200_000));
        using var root = new TempDirectory();
        var data = Path.Combine(root.Path, "dados");
        await using var seeder = new TestSeeder(torrent);

        long downloaded;
        await using (var manager = new DownloadManager(data, null, Offline) { DefaultDownloadDirectory = Path.Combine(root.Path, "b") })
        {
            var download = await manager.AddAsync(torrent.SaveTo(root.Path));
            download.AddPeers([seeder.EndPoint]);
            while (!download.IsCompleted)
                await Task.Delay(20);
            await manager.PauseAsync(download);
            downloaded = download.TotalDownloaded;
            Assert.True(downloaded >= 200_000);
        }

        await using var reopened = new DownloadManager(data, null, Offline);
        await reopened.LoadAsync();
        Assert.Equal(downloaded, reopened.Downloads.Single().TotalDownloaded);
    }
}
