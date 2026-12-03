using System.Security.Cryptography;
using TRX.Core.Bencode;

namespace TRX.Tests.Bencode;

/// <summary>Testes com o .torrent oficial do Ubuntu Server 24.04.3.</summary>
public class RealTorrentTests
{
    private static readonly byte[] TorrentBytes = File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.3-live-server-amd64.iso.torrent"));

    [Fact]
    public void Le_os_campos_principais()
    {
        var torrent = BencodeDecoder.DecodeDictionary(TorrentBytes);
        var info = torrent.Get<BDictionary>("info")!;

        Assert.Equal("https://torrent.ubuntu.com/announce", torrent.Get<BString>("announce")!.Text);
        Assert.Equal("ubuntu-24.04.3-live-server-amd64.iso", info.Get<BString>("name")!.Text);
        Assert.Equal(3_303_444_480, info.Get<BInteger>("length")!.Value);
        Assert.Equal(262_144, info.Get<BInteger>("piece length")!.Value);
        Assert.Equal(12_602 * 20, info.Get<BString>("pieces")!.Length);
    }

    [Fact]
    public void Info_hash_bate_com_o_valor_de_referencia()
    {
        var info = BencodeDecoder.DecodeDictionary(TorrentBytes).Get<BDictionary>("info")!;
        var hash = Convert.ToHexStringLower(SHA1.HashData(info.Raw.Span));
        Assert.Equal("a1dfefec1a9dd7fa8a041ebeeea271db55126d2f", hash);
    }

    [Fact]
    public void Ida_e_volta_reproduz_o_arquivo_byte_a_byte()
        => Assert.Equal(TorrentBytes, BencodeEncoder.Encode(BencodeDecoder.Decode(TorrentBytes)));
}
