using TRX.Core.Downloads;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

public class DownloadManagerTests
{
    private static readonly DownloadOptions Offline = new() { UseTrackers = false, PeerRetryDelay = TimeSpan.FromMilliseconds(200) };

    private static TestTorrent Torrent(int seed = 1) => TestTorrent.CreateWithSeed(seed, 32 * 1024, ("filme.mkv", 200_000));

    private sealed class Fixture : IDisposable
    {
        public TempDirectory Root { get; } = new();
        public string Data => Path.Combine(Root.Path, "dados");
        public string Downloads => Path.Combine(Root.Path, "baixados");

        public DownloadManager CreateManager() => new(Data, null, Offline) { DefaultDownloadDirectory = Downloads };

        public void Dispose() => Root.Dispose();
    }

    private static async Task WaitAsync(Func<bool> condition, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Tempo esgotado esperando a condição.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Adiciona_e_baixa_ate_o_fim()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent);
        await using var manager = f.CreateManager();

        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path));
        download.AddPeers([seeder.EndPoint]);
        await WaitAsync(() => download.IsCompleted);

        Assert.Equal(DownloadState.Seeding, download.GetStatus().State); // segue semeando
        Assert.Equal(torrent.Content, await File.ReadAllBytesAsync(Path.Combine(f.Downloads, "filme.mkv")));
    }

    [Fact]
    public async Task Mesmo_torrent_duas_vezes_nao_duplica()
    {
        using var f = new Fixture();
        var path = Torrent().SaveTo(f.Root.Path);
        await using var manager = f.CreateManager();

        var first = await manager.AddAsync(path, start: false);
        var second = await manager.AddAsync(path, start: false);

        Assert.Same(first, second);
        Assert.Single(manager.Downloads);
    }

    [Fact]
    public async Task Pausa_e_retoma()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(30));
        await using var manager = f.CreateManager();

        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path));
        download.AddPeers([seeder.EndPoint]);
        await WaitAsync(() => download.GetStatus().PiecesHave > 0);

        await manager.PauseAsync(download);
        Assert.False(download.IsRunning);
        Assert.Equal(DownloadState.Paused, download.GetStatus().State);
        Assert.True(download.GetStatus().BytesVerified > 0);

        await manager.ResumeAsync(download);
        await WaitAsync(() => download.IsCompleted);
        Assert.Equal(torrent.Content, await File.ReadAllBytesAsync(Path.Combine(f.Downloads, "filme.mkv")));
    }

    [Fact]
    public async Task Lembra_a_lista_depois_de_reabrir()
    {
        using var f = new Fixture();
        var a = Torrent(1);
        var b = TestTorrent.CreateWithSeed(2, 32 * 1024, ("outro.iso", 50_000));

        await using (var manager = f.CreateManager())
        {
            manager.DefaultDownloadDirectory = Path.Combine(f.Root.Path, "escolhida");
            await manager.AddAsync(a.SaveTo(f.Root.Path), start: false);
            await manager.AddAsync(b.SaveTo(f.Root.Path), Path.Combine(f.Root.Path, "outra"), start: false);
        }

        await using var reopened = new DownloadManager(f.Data, null, Offline);
        await reopened.LoadAsync();

        Assert.Equal(Path.Combine(f.Root.Path, "escolhida"), reopened.DefaultDownloadDirectory);
        Assert.Equal(
            [a.Metainfo.InfoHash, b.Metainfo.InfoHash],
            reopened.Downloads.Select(d => d.Torrent.InfoHash));
        Assert.Equal(Path.Combine(f.Root.Path, "outra"), reopened.Downloads[1].DownloadDirectory);
        Assert.All(reopened.Downloads, d => Assert.False(d.IsRunning)); // estavam pausados
    }

    [Fact]
    public async Task Retoma_ao_reabrir_o_que_estava_rodando_e_nao_o_pausado()
    {
        using var f = new Fixture();
        var running = Torrent(1);
        var paused = TestTorrent.CreateWithSeed(2, 32 * 1024, ("pausado.bin", 50_000));

        await using (var manager = f.CreateManager())
        {
            await manager.AddAsync(running.SaveTo(f.Root.Path)); // sem peers: fica rodando
            await manager.AddAsync(paused.SaveTo(f.Root.Path), start: false);
        }

        await using var reopened = f.CreateManager();
        await reopened.LoadAsync();

        Assert.True(reopened.Downloads.Single(d => d.Torrent.InfoHash == running.Metainfo.InfoHash).IsRunning);
        Assert.False(reopened.Downloads.Single(d => d.Torrent.InfoHash == paused.Metainfo.InfoHash).IsRunning);
    }

    [Fact]
    public async Task Concluido_volta_a_semear_ao_reabrir_sem_reconferir_o_disco()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent);

        await using (var manager = f.CreateManager())
        {
            var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path));
            download.AddPeers([seeder.EndPoint]);
            await WaitAsync(() => download.IsCompleted);
        }

        // Estraga um byte: se o disco fosse conferido, o pedaço 0 deixaria de contar.
        var file = Path.Combine(f.Downloads, "filme.mkv");
        var bytes = await File.ReadAllBytesAsync(file);
        bytes[10] ^= 0xFF;
        await File.WriteAllBytesAsync(file, bytes);

        await using var reopened = f.CreateManager();
        await reopened.LoadAsync();
        var again = Assert.Single(reopened.Downloads);
        await WaitAsync(() => again.GetStatus().State == DownloadState.Seeding);
        Assert.True(again.IsCompleted);
        Assert.Equal(1.0, again.GetStatus().Progress);
    }

    [Fact]
    public async Task Retoma_pelo_bitfield_salvo()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(30));

        long verified;
        await using (var manager = f.CreateManager())
        {
            var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path));
            download.AddPeers([seeder.EndPoint]);
            await WaitAsync(() => download.GetStatus().PiecesHave >= 2);
            await manager.PauseAsync(download);
            verified = download.GetStatus().BytesVerified;
        }

        await using var reopened = f.CreateManager();
        await reopened.LoadAsync();
        var again = Assert.Single(reopened.Downloads);
        Assert.Equal(verified, again.GetStatus().BytesVerified);
        Assert.Equal(verified, Convert.ToInt64(again.GetHave()!.CountSet) * 32 * 1024);
    }

    [Fact]
    public async Task Remover_com_arquivos_apaga_o_conteudo()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent);
        await using var manager = f.CreateManager();

        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path));
        download.AddPeers([seeder.EndPoint]);
        await WaitAsync(() => download.IsCompleted);

        ManagedDownload? removed = null;
        manager.DownloadRemoved += (_, d) => removed = d;
        await manager.RemoveAsync(download, deleteFiles: true);

        Assert.Same(download, removed);
        Assert.Empty(manager.Downloads);
        Assert.False(File.Exists(Path.Combine(f.Downloads, "filme.mkv")));

        await using var reopened = f.CreateManager();
        await reopened.LoadAsync();
        Assert.Empty(reopened.Downloads);
    }

    [Fact]
    public async Task Lista_corrompida_nao_derruba_o_app()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(f.Data);
        await File.WriteAllTextAsync(Path.Combine(f.Data, "downloads.json"), """{"DefaultDownloadDirectory": "C:\Users"}"""); // barra sem escape: JSON inválido

        await using var manager = f.CreateManager();
        await manager.LoadAsync();

        Assert.Empty(manager.Downloads);
        Assert.True(File.Exists(Path.Combine(f.Data, "downloads.json.corrompido")));
    }

    [Fact]
    public async Task Magnet_sem_tracker_busca_os_metadados_e_baixa()
    {
        using var f = new Fixture();
        var torrent = UploadTests.Torrent();
        using var seedDir = new TempDirectory();
        await using var seed = new UploadTests.SeedingTrx(torrent, seedDir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);
        await using var manager = f.CreateManager();

        var link = $"magnet:?xt=urn:btih:{torrent.Metainfo.InfoHash.ToHex()}&dn=teste&x.pe=127.0.0.1:{seed.Listener.Port}";
        Assert.Null(await manager.AddMagnetAsync(link));

        await WaitAsync(() => manager.Downloads.Count == 1);
        Assert.Empty(manager.PendingMagnets);
        var download = manager.Downloads[0];
        Assert.Equal(torrent.Metainfo.InfoHash, download.Torrent.InfoHash);
        await WaitAsync(() => download.IsCompleted);
        foreach (var (path, data) in torrent.Files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(f.Downloads, "teste", path)));

        // O mesmo link de novo devolve o download que já existe.
        Assert.Same(download, await manager.AddMagnetAsync(link));
    }

    [Fact]
    public async Task Magnet_esperando_fica_salvo_e_pode_ser_cancelado()
    {
        using var f = new Fixture();
        var link = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=sumido&x.pe=127.0.0.1:1";
        await using (var manager = f.CreateManager())
        {
            await manager.AddMagnetAsync(link);
            Assert.Equal("sumido", Assert.Single(manager.PendingMagnets).Link.Title);
        }

        await using var again = f.CreateManager();
        await again.LoadAsync();
        var pending = Assert.Single(again.PendingMagnets);
        Assert.Equal(f.Downloads, pending.DownloadDirectory);

        await again.CancelMagnetAsync(pending);
        Assert.Empty(again.PendingMagnets);
        await using var third = f.CreateManager();
        await third.LoadAsync();
        Assert.Empty(third.PendingMagnets);
    }
}
