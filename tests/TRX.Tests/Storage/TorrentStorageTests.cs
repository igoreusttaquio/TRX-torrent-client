using TRX.Core.Storage;
using TRX.Core.Torrents;
using TRX.Tests.Support;

namespace TRX.Tests.Storage;

public class TorrentStorageTests
{
    // Pedaços de 16 bytes atravessando arquivos de 10, 0, 25 e 7 bytes.
    private static TestTorrent MultiFile() => TestTorrent.Create(16,
        ("a.txt", 10), ("vazio.txt", 0), ("sub/b.bin", 25), ("sub/c.bin", 7));

    [Fact]
    public async Task Grava_pedacos_que_atravessam_varios_arquivos()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        using (var storage = new TorrentStorage(torrent.Metainfo, dir.Path))
        {
            storage.CreateFiles();
            // Fora de ordem, como chegam dos peers.
            foreach (var i in new[] { 2, 0, 1 })
                await storage.WritePieceAsync(i, torrent.Piece(i), CancellationToken.None);
        }

        foreach (var (path, data) in torrent.Files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(dir.Path, "teste", path)));
    }

    [Fact]
    public async Task Le_e_confere_o_que_ja_esta_no_disco()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        using var storage = new TorrentStorage(torrent.Metainfo, dir.Path);

        Assert.Equal(0, (await storage.CheckExistingAsync(null, CancellationToken.None)).CountSet);

        await storage.WritePieceAsync(1, torrent.Piece(1), CancellationToken.None);
        var have = await storage.CheckExistingAsync(null, CancellationToken.None);

        Assert.False(have[0]);
        Assert.True(have[1]);
        Assert.False(have[2]);
        Assert.Equal(torrent.Piece(1), await storage.ReadPieceAsync(1, CancellationToken.None));
    }

    [Fact]
    public void Verifica_o_sha1_do_pedaco()
    {
        var torrent = MultiFile();
        using var dir = new TempDirectory();
        using var storage = new TorrentStorage(torrent.Metainfo, dir.Path);

        var piece = torrent.Piece(0);
        Assert.True(storage.VerifyPiece(0, piece));
        piece[3] ^= 1;
        Assert.False(storage.VerifyPiece(0, piece));
        Assert.False(storage.VerifyPiece(0, piece[..5]));
    }

    [Fact]
    public async Task Grava_torrent_de_um_arquivo_so()
    {
        var torrent = TestTorrent.Create(16, ("unico.iso", 40));
        using var dir = new TempDirectory();
        using (var storage = new TorrentStorage(torrent.Metainfo, dir.Path))
        {
            for (var i = 0; i < torrent.Metainfo.PieceCount; i++)
                await storage.WritePieceAsync(i, torrent.Piece(i), CancellationToken.None);
        }
        Assert.Equal(torrent.Content, await File.ReadAllBytesAsync(Path.Combine(dir.Path, "unico.iso")));
    }

    [Theory]
    [InlineData("a?b*.txt", "a_b_.txt")]
    [InlineData("nome. ", "nome")]
    public void Troca_caracteres_que_o_windows_nao_aceita(string name, string expected)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = TorrentStorage.ResolvePath(@"C:\downloads", new TorrentFile(["pasta", name], 1, 0));
        Assert.Equal(Path.Combine(@"C:\downloads", "pasta", expected), path);
    }

    [Fact]
    public void Renomeia_nomes_reservados_do_windows()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = TorrentStorage.ResolvePath(@"C:\downloads", new TorrentFile(["CON.txt"], 1, 0));
        Assert.Equal(@"C:\downloads\CON.txt_", path);
    }
}
