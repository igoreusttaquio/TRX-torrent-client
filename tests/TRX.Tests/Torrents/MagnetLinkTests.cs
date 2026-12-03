using TRX.Core.Bencode;
using TRX.Core.Torrents;

namespace TRX.Tests.Torrents;

public class MagnetLinkTests
{
    private static TorrentMetainfo Ubuntu()
        => TorrentMetainfo.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.5-live-server-amd64.iso.torrent")));

    [Fact]
    public void Le_hash_nome_tamanho_trackers_e_peers()
    {
        var link = MagnetLink.Parse(
            "magnet:?xt=urn:btih:A3B4136A174E30B121A6BB6AB75B577EA7EDA5F3&dn=ubuntu%2024.04&xl=4080486400" +
            "&tr=https%3A%2F%2Ftorrent.ubuntu.com%2Fannounce&tr.1=udp%3A%2F%2Ftracker.example%3A1337" +
            "&tr=ftp%3A%2F%2Fignorado&x.pe=203.0.113.5:51413");

        Assert.Equal("a3b4136a174e30b121a6bb6ab75b577ea7eda5f3", link.InfoHash.ToHex());
        Assert.Equal("ubuntu 24.04", link.DisplayName);
        Assert.Equal(4080486400, link.Size);
        Assert.Equal(["https://torrent.ubuntu.com/announce", "udp://tracker.example:1337/"], link.Trackers.Select(t => t.ToString()));
        Assert.Equal("203.0.113.5:51413", Assert.Single(link.Peers).ToString());
    }

    [Fact]
    public void Aceita_hash_em_base32()
    {
        // Os mesmos 20 bytes do hash acima, em base32.
        var bytes = Convert.FromHexString("a3b4136a174e30b121a6bb6ab75b577ea7eda5f3");
        var base32 = ToBase32(bytes);
        Assert.Equal(32, base32.Length);

        var link = MagnetLink.Parse("magnet:?xt=urn:btih:" + base32);
        Assert.Equal("a3b4136a174e30b121a6bb6ab75b577ea7eda5f3", link.InfoHash.ToHex());
        Assert.Equal(link.InfoHash.ToHex(), link.Title);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("magnet:?dn=sem-hash")]
    [InlineData("magnet:?xt=urn:btih:123")]
    [InlineData("magnet:?xt=urn:btih:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void Recusa_link_invalido(string text)
        => Assert.Throws<TorrentFormatException>(() => MagnetLink.Parse(text));

    [Fact]
    public void Magnet_do_torrent_volta_ao_mesmo_hash()
    {
        var torrent = Ubuntu();
        var link = MagnetLink.Parse(torrent.ToMagnetLink());
        Assert.Equal(torrent.InfoHash, link.InfoHash);
        Assert.Equal(torrent.Name, link.DisplayName);
        Assert.Equal(torrent.TotalLength, link.Size);
        Assert.NotEmpty(link.Trackers);
    }

    [Fact]
    public void Monta_o_torrent_com_os_bytes_do_info()
    {
        var original = Ubuntu();
        var trackers = new[] { new Uri("http://tracker.example/announce") };

        var bytes = TorrentMetainfo.BuildTorrentFile(original.InfoBytes.Span, original.InfoHash, trackers);
        var rebuilt = TorrentMetainfo.Parse(bytes);

        Assert.Equal(original.InfoHash, rebuilt.InfoHash);
        Assert.Equal(original.PieceCount, rebuilt.PieceCount);
        Assert.Equal("http://tracker.example/announce", rebuilt.Trackers.Single().Single().ToString());
    }

    [Fact]
    public void Recusa_metadados_que_nao_batem_com_o_hash()
    {
        var original = Ubuntu();
        var other = InfoHash.FromHex("0000000000000000000000000000000000000000");
        Assert.Throws<TorrentFormatException>(() => TorrentMetainfo.BuildTorrentFile(original.InfoBytes.Span, other, []));
    }

    [Fact]
    public void Leitura_tolerante_aceita_chaves_fora_de_ordem_e_dados_depois()
    {
        var data = "d1:zi1e1:ai2eeRESTO"u8.ToArray();
        var value = (BDictionary)BencodeDecoder.DecodeLenient(data, out var consumed);
        Assert.Equal(2, value.Get<BInteger>("a")!.Value);
        Assert.Equal("RESTO", System.Text.Encoding.ASCII.GetString(data, consumed, data.Length - consumed));
        Assert.Throws<BencodeException>(() => BencodeDecoder.Decode(data));
    }

    private static string ToBase32(byte[] bytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var result = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                result.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        return result.ToString();
    }
}
