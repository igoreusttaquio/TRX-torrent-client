using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Storage;
using TRX.Tests.Support;
using static TRX.Tests.Downloads.UploadTests;

namespace TRX.Tests.Downloads;

/// <summary>Baixar só parte do torrent: o que fica de fora nunca vira arquivo no disco.</summary>
public class FileSelectionTests
{
    private static readonly DownloadOptions Leecher = new()
    {
        UseTrackers = false,
        SeedAfterCompletion = false,
        PeerRetryDelay = TimeSpan.FromMilliseconds(200),
    };

    // Pedaços de 32 KiB: o .exe (50 000 bytes) divide pedaços com o filme e com a legenda.
    private static TestTorrent ScamTorrent() => TestTorrent.Create(32 * 1024,
        ("filme.mkv", 200_000), ("codec.exe", 50_000), ("legenda.srt", 30_000));

    [Fact]
    public void Padrao_deixa_de_fora_o_programa_de_um_torrent_suspeito()
    {
        var selection = FileSelection.Default(ScamTorrent().Metainfo);
        Assert.True(selection.IsWanted(0));
        Assert.False(selection.IsWanted(1));
        Assert.True(selection.IsWanted(2));
        Assert.Equal(230_000, selection.WantedBytes);
    }

    [Fact]
    public void Padrao_baixa_tudo_num_torrent_comum_e_num_de_programa()
    {
        var video = TestTorrent.Create(32 * 1024, ("filme.mkv", 100_000), ("legenda.srt", 2_000)).Metainfo;
        Assert.True(FileSelection.Default(video).IsAll);

        // Só programa: tirar o .exe deixaria o torrent vazio.
        var program = TestTorrent.Create(32 * 1024, ("setup.exe", 100_000)).Metainfo;
        Assert.True(FileSelection.Default(program).IsAll);

        // Nome disfarçado sai sempre, mesmo sem cara de golpe.
        var disguised = TestTorrent.Create(32 * 1024, ("app.zip", 100_000), ("foto.jpg.exe", 5_000)).Metainfo;
        Assert.False(FileSelection.Default(disguised).IsWanted(1));
    }

    [Fact]
    public void Pedacos_e_bytes_seguem_os_arquivos_escolhidos()
    {
        var torrent = ScamTorrent().Metainfo;
        var selection = FileSelection.All(torrent).With(0, false).With(1, false); // só a legenda
        // Legenda: bytes 250 000..280 000 → pedaços 7 e 8.
        Assert.Equal([7, 8], Enumerable.Range(0, torrent.PieceCount).Where(p => selection.Pieces[p]));

        var have = new Bitfield(torrent.PieceCount) { [7] = true };
        Assert.False(selection.IsComplete(have));
        Assert.Equal(8 * 32 * 1024 - 250_000, selection.VerifiedBytes(have));
        have[8] = true;
        Assert.True(selection.IsComplete(have));
        Assert.Equal(30_000, selection.VerifiedBytes(have));
    }

    [Fact]
    public void Picker_nao_pede_pedacos_fora_da_escolha()
    {
        var torrent = ScamTorrent().Metainfo;
        var selection = FileSelection.All(torrent).With(0, false).With(1, false);
        var picker = new PiecePicker(torrent, new Bitfield(torrent.PieceCount)) { Wanted = selection.Pieces };
        var peer = new Bitfield(torrent.PieceCount);
        peer.SetAll();
        picker.AddPeer(peer);

        var pending = new HashSet<BlockRequest>();
        while (picker.Pick(peer, pending) is { } block)
            pending.Add(block);
        Assert.All(pending, b => Assert.Contains(b.Piece, new[] { 7, 8 }));

        var onlyMovie = new Bitfield(torrent.PieceCount) { [0] = true };
        Assert.False(picker.IsInteresting(onlyMovie));
    }

    [Fact]
    public async Task Baixa_so_o_escolhido_e_o_programa_nem_chega_ao_disco()
    {
        var torrent = ScamTorrent();
        using var seedDir = new TempDirectory();
        using var leechDir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, seedDir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        var selection = FileSelection.Default(torrent.Metainfo);
        await using var leecher = new TorrentDownloader(torrent.Metainfo, leechDir.Path, Leecher, selection: selection);
        leecher.AddPeers([seed.EndPoint]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await leecher.RunAsync(timeout.Token);

        var root = Path.Combine(leechDir.Path, "teste");
        Assert.Equal(torrent.Files[0].Data, await File.ReadAllBytesAsync(Path.Combine(root, "filme.mkv")));
        Assert.Equal(torrent.Files[2].Data, await File.ReadAllBytesAsync(Path.Combine(root, "legenda.srt")));
        Assert.False(File.Exists(Path.Combine(root, "codec.exe")));

        var status = leecher.GetStatus();
        Assert.Equal(230_000, status.TotalBytes);
        Assert.Equal(1.0, status.Progress);
        // Os pedaços que o .exe divide com os outros ficam guardados à parte, para semear.
        Assert.NotEmpty(Directory.GetFiles(TorrentStorage.PartsDirectoryFor(leechDir.Path, torrent.Metainfo.InfoHash)));
    }

    [Fact]
    public async Task Marcar_depois_completa_o_arquivo_com_o_que_estava_guardado()
    {
        var torrent = ScamTorrent();
        using var seedDir = new TempDirectory();
        using var leechDir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, seedDir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        var skipExe = FileSelection.Default(torrent.Metainfo);
        await using (var first = new TorrentDownloader(torrent.Metainfo, leechDir.Path, Leecher, selection: skipExe))
        {
            first.AddPeers([seed.EndPoint]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await first.RunAsync(timeout.Token);
        }

        // Agora o usuário quer o .exe: baixa só o que faltava dele e junta com as partes guardadas.
        await using var second = new TorrentDownloader(torrent.Metainfo, leechDir.Path, Leecher,
            selection: skipExe.With(1, true));
        second.AddPeers([seed.EndPoint]);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            await second.RunAsync(timeout.Token);

        var root = Path.Combine(leechDir.Path, "teste");
        foreach (var (path, data) in torrent.Files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(root, path)));
        Assert.False(Directory.Exists(TorrentStorage.PartsDirectoryFor(leechDir.Path, torrent.Metainfo.InfoHash)));
    }

    [Fact]
    public async Task Quem_baixou_parte_tambem_semeia_os_pedacos_divididos()
    {
        var torrent = ScamTorrent();
        using var seedDir = new TempDirectory();
        using var partialDir = new TempDirectory();
        using var lastDir = new TempDirectory();

        // A semeia tudo e B baixa sem o .exe.
        await using (var seed = new SeedingTrx(torrent, seedDir))
        {
            await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);
            await using var partial = new TorrentDownloader(torrent.Metainfo, partialDir.Path, Leecher,
                selection: FileSelection.Default(torrent.Metainfo));
            partial.AddPeers([seed.EndPoint]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await partial.RunAsync(timeout.Token);
        }

        // A saiu. C quer só a legenda, cujo primeiro pedaço B guardou à parte (divide com o .exe).
        var listener = new PeerListener();
        listener.Start(preferredPort: 0, loopbackOnly: true);
        var partialSeeder = new TorrentDownloader(torrent.Metainfo, partialDir.Path,
            new DownloadOptions { UseTrackers = false }, listener: listener, selection: FileSelection.Default(torrent.Metainfo));
        using var seeding = new CancellationTokenSource();
        var run = partialSeeder.RunAsync(seeding.Token);
        try
        {
            await WaitAsync(() => partialSeeder.GetStatus().State == DownloadState.Seeding);
            var onlySubtitle = FileSelection.All(torrent.Metainfo).With(0, false).With(1, false);
            await using var last = new TorrentDownloader(torrent.Metainfo, lastDir.Path, Leecher, selection: onlySubtitle);
            last.AddPeers([new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, listener.Port)]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await last.RunAsync(timeout.Token);
            Assert.Equal(torrent.Files[2].Data, await File.ReadAllBytesAsync(Path.Combine(lastDir.Path, "teste", "legenda.srt")));
        }
        finally
        {
            await seeding.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
            await partialSeeder.DisposeAsync();
            await listener.DisposeAsync();
        }
    }

    [Fact]
    public async Task Gerenciador_salva_a_escolha_e_comeca_sem_o_suspeito()
    {
        var torrent = ScamTorrent();
        using var data = new TempDirectory();
        using var downloads = new TempDirectory();
        using var torrents = new TempDirectory();
        var file = torrent.SaveTo(torrents.Path);

        await using (var manager = new DownloadManager(data.Path, null, Leecher with { SeedAfterCompletion = true }))
        {
            var download = await manager.AddAsync(file, downloads.Path, start: false);
            Assert.False(download.Selection.IsWanted(1));
            await download.SetFileWantedAsync(2, false);
            await manager.SaveAsync();
        }

        await using var reloaded = new DownloadManager(data.Path, null, Leecher);
        await reloaded.LoadAsync();
        var again = Assert.Single(reloaded.Downloads);
        Assert.Equal([1, 2], again.Selection.Skipped);
        Assert.Equal(200_000, again.GetStatus().TotalBytes);
    }
}
