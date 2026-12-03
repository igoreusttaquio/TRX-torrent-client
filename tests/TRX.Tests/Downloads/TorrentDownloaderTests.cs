using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Storage;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

public class TorrentDownloaderTests
{
    private static readonly DownloadOptions Offline = new()
    {
        UseTrackers = false,
        PeerRetryDelay = TimeSpan.FromMilliseconds(200),
        SeedAfterCompletion = false,
    };

    // 32 KiB por pedaço (2 blocos), 3 arquivos, último pedaço incompleto.
    private static TestTorrent MultiFile() => TestTorrent.Create(32 * 1024,
        ("video.mkv", 150_000), ("legendas/pt.srt", 4_321), ("leia.txt", 77));

    private static async Task RunAsync(TorrentDownloader downloader, int seconds = 30)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        await downloader.RunAsync(timeout.Token);
    }

    private static async Task AssertFilesMatch(TestTorrent torrent, string dir)
    {
        foreach (var (path, data) in torrent.Files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(dir, "teste", path)));
    }

    [Fact]
    public async Task Baixa_um_torrent_com_varios_arquivos_de_um_seed()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        await using var seeder = new TestSeeder(torrent);
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, Offline);
        downloader.AddPeers([seeder.EndPoint]);

        await RunAsync(downloader);

        var status = downloader.GetStatus();
        Assert.Equal(DownloadState.Completed, status.State);
        Assert.Equal(1.0, status.Progress);
        Assert.Equal(torrent.Metainfo.PieceCount, status.PiecesHave);
        await AssertFilesMatch(torrent, dir.Path);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(64)]
    public async Task Respeita_o_limite_de_pedidos_em_aberto_por_peer(int limit)
    {
        // 600 KB = 37 blocos: com limite 64 tudo cabe de uma vez.
        var torrent = TestTorrent.Create(32 * 1024, ("grande.bin", 600_000));
        using var dir = new TempDirectory();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(5));
        await using var downloader = new TorrentDownloader(
            torrent.Metainfo, dir.Path, Offline with { MaxPendingRequests = limit });
        downloader.AddPeers([seeder.EndPoint]);

        await RunAsync(downloader);

        var blocks = (600_000 + 16_383) / 16_384;
        Assert.InRange(seeder.MaxOutstanding, Math.Min(limit, blocks) / 2, Math.Min(limit, blocks));
    }

    [Fact]
    public void O_padrao_e_64_pedidos_por_peer()
        => Assert.Equal(64, new DownloadOptions().MaxPendingRequests);

    [Fact]
    public async Task Descarta_dados_corrompidos_e_termina_com_o_seed_bom()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        await using var bad = new TestSeeder(torrent, corrupt: true);
        await using var good = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(2));
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, Offline);
        downloader.AddPeers([bad.EndPoint, good.EndPoint]);

        await RunAsync(downloader);

        Assert.Equal(DownloadState.Completed, downloader.GetStatus().State);
        await AssertFilesMatch(torrent, dir.Path);
    }

    [Fact]
    public async Task Retoma_sem_baixar_de_novo_o_que_ja_esta_no_disco()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        using (var storage = new TorrentStorage(torrent.Metainfo, dir.Path))
        {
            for (var i = 0; i < torrent.Metainfo.PieceCount - 1; i++)
                await storage.WritePieceAsync(i, torrent.Piece(i), CancellationToken.None);
        }

        await using var seeder = new TestSeeder(torrent);
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, Offline);
        downloader.AddPeers([seeder.EndPoint]);
        await RunAsync(downloader);

        // Só o último pedaço: 154.398 - 4 x 32.768 = 23.326 bytes, ou seja, 2 blocos.
        Assert.Equal(
            new RequestMessage[] { new(4, 0, 16_384), new(4, 16_384, 6_942) },
            seeder.Log.OrderBy(r => r.Begin).ToArray());
        await AssertFilesMatch(torrent, dir.Path);
    }

    [Fact]
    public async Task Cancelar_para_o_download()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(200));
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, Offline);
        downloader.AddPeers([seeder.EndPoint]);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.RunAsync(cts.Token));

        var status = downloader.GetStatus();
        Assert.Equal(DownloadState.Stopped, status.State);
        Assert.True(status.PiecesHave < torrent.Metainfo.PieceCount);
    }

    [Fact]
    public async Task Torrent_ja_completo_termina_na_hora()
    {
        var torrent = TestTorrent.Create(16 * 1024, ("a.bin", 20_000));
        using var dir = new TempDirectory();
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, "a.bin"), torrent.Content);

        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, Offline);
        await RunAsync(downloader, seconds: 5);

        Assert.Equal(DownloadState.Completed, downloader.GetStatus().State);
    }
}
