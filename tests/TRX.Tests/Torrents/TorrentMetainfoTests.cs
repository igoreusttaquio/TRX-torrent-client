using TRX.Core.Bencode;
using TRX.Core.Torrents;

namespace TRX.Tests.Torrents;

public class TorrentMetainfoTests
{
    private static readonly string UbuntuTorrent =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.3-live-server-amd64.iso.torrent");

    [Fact]
    public async Task Le_o_torrent_do_Ubuntu()
    {
        var torrent = await TorrentMetainfo.LoadAsync(UbuntuTorrent);

        Assert.Equal("a1dfefec1a9dd7fa8a041ebeeea271db55126d2f", torrent.InfoHash.ToHex());
        Assert.Equal("ubuntu-24.04.3-live-server-amd64.iso", torrent.Name);
        Assert.False(torrent.IsMultiFile);
        Assert.False(torrent.IsPrivate);
        Assert.Equal(3_303_444_480, torrent.TotalLength);
        Assert.Equal(262_144, torrent.PieceLength);
        Assert.Equal(12_602, torrent.PieceCount);
        Assert.Equal(3_303_444_480 - 12_601L * 262_144, torrent.GetPieceSize(12_601));
        Assert.Equal(262_144, torrent.GetPieceSize(0));

        var file = Assert.Single(torrent.Files);
        Assert.Equal(torrent.TotalLength, file.Length);
        Assert.Equal(0, file.Offset);

        Assert.Equal(2, torrent.Trackers.Count);
        Assert.Equal(new Uri("https://torrent.ubuntu.com/announce"), torrent.Trackers[0][0]);
        Assert.Equal(new Uri("https://ipv6.torrent.ubuntu.com/announce"), torrent.Trackers[1][0]);
        Assert.Equal("Ubuntu CD releases.ubuntu.com", torrent.Comment);
        Assert.NotNull(torrent.CreationDate);
    }

    [Fact]
    public void Le_torrent_com_varios_arquivos()
    {
        var torrent = TorrentMetainfo.Parse(MultiFile(
            ("a.txt", 10), ("sub/b.bin", 25), ("c", 0)));

        Assert.True(torrent.IsMultiFile);
        Assert.Equal("pasta", torrent.Name);
        Assert.Equal(35, torrent.TotalLength);
        Assert.Equal(3, torrent.PieceCount); // pedaços de 16 bytes

        Assert.Equal(["pasta", "sub", "b.bin"], torrent.Files[1].Path);
        Assert.Equal([0L, 10L, 35L], torrent.Files.Select(f => f.Offset));
        Assert.Equal(3, torrent.GetPieceSize(2));
    }

    [Fact]
    public void Usa_o_announce_quando_nao_ha_announce_list()
    {
        var torrent = TorrentMetainfo.Parse(SingleFile(announce: "http://tracker.exemplo/announce"));
        Assert.Equal(new Uri("http://tracker.exemplo/announce"), Assert.Single(Assert.Single(torrent.Trackers)));
    }

    [Fact]
    public void Ignora_trackers_com_esquema_desconhecido()
    {
        var torrent = TorrentMetainfo.Parse(SingleFile(announce: "wss://tracker.exemplo"));
        Assert.Empty(torrent.Trackers);
    }

    [Fact]
    public void Info_hash_muda_quando_o_info_muda()
    {
        var a = TorrentMetainfo.Parse(SingleFile(name: "a"));
        var b = TorrentMetainfo.Parse(SingleFile(name: "b"));
        Assert.NotEqual(a.InfoHash, b.InfoHash);
        Assert.Equal(a.InfoHash, TorrentMetainfo.Parse(SingleFile(name: "a")).InfoHash);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("C:")]
    public void Recusa_caminhos_inseguros(string segment)
    {
        Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse(MultiFile((segment, 1))));
    }

    [Fact]
    public void Recusa_nome_inseguro()
        => Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse(SingleFile(name: "..")));

    [Fact]
    public void Recusa_arquivos_repetidos_ignorando_maiusculas()
        => Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse(MultiFile(("A.txt", 1), ("a.TXT", 1))));

    [Fact]
    public void Recusa_quantidade_errada_de_hashes()
        => Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse(SingleFile(length: 100, pieces: 2)));

    [Fact]
    public void Recusa_arquivo_que_nao_e_bencode()
        => Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse("isto não é um torrent"u8.ToArray()));

    [Fact]
    public void Recusa_torrent_sem_info()
        => Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.Parse("d8:announce3:urle"u8.ToArray()));

    private const int PieceLength = 16;

    private static byte[] SingleFile(string name = "arquivo.bin", long length = 20, int? pieces = null,
        string announce = "http://tracker.exemplo/announce")
    {
        var info = new BDictionary
        {
            ["name"] = new BString(name),
            ["length"] = new BInteger(length),
            ["piece length"] = new BInteger(PieceLength),
            ["pieces"] = new BString(new byte[20 * (pieces ?? PiecesFor(length))]),
        };
        return BencodeEncoder.Encode(new BDictionary { ["announce"] = new BString(announce), ["info"] = info });
    }

    private static byte[] MultiFile(params (string Path, long Length)[] files)
    {
        var list = new BList();
        foreach (var (path, length) in files)
        {
            var segments = new BList(path.Split('/').Select(s => (BValue)new BString(s)));
            if (path is "a/b") // caso de teste: a barra dentro de um único segmento
                segments = new BList([new BString("a/b")]);
            list.Add(new BDictionary { ["length"] = new BInteger(length), ["path"] = segments });
        }

        var total = files.Sum(f => f.Length);
        var info = new BDictionary
        {
            ["name"] = new BString("pasta"),
            ["files"] = list,
            ["piece length"] = new BInteger(PieceLength),
            ["pieces"] = new BString(new byte[20 * PiecesFor(total)]),
        };
        return BencodeEncoder.Encode(new BDictionary { ["info"] = info });
    }

    private static int PiecesFor(long length) => (int)((length + PieceLength - 1) / PieceLength);
}
