using System.Net;
using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Torrents;
using TRX.Core.Trackers;
using TRX.Tests.Downloads;
using TRX.Tests.Support;

namespace TRX.Tests.Peers;

/// <summary>Protocolo de extensões (BEP 10) e troca de metadados (BEP 9).</summary>
public class MetadataTests
{
    [Fact]
    public void Handshake_anuncia_extensoes_e_dht()
    {
        var handshake = Handshake.Parse(new Handshake(InfoHash.FromHex(new string('a', 40)), PeerId.Generate()).ToBytes());
        Assert.True(handshake.SupportsExtensions);
        Assert.True(handshake.SupportsDht);
    }

    [Fact]
    public void Mensagens_de_extensao_vao_e_voltam()
    {
        var handshake = ExtensionProtocol.CreateHandshake(40_000, 6881);
        var decoded = Assert.IsType<ExtendedMessage>(PeerMessageCodec.Decode(PeerMessageCodec.Encode(handshake)[4..]));
        var parsed = ExtensionProtocol.ParseHandshake(decoded.Payload);
        Assert.Equal(ExtensionProtocol.LocalUtMetadataId, parsed.UtMetadataId);
        Assert.Equal(40_000, parsed.MetadataSize);
        Assert.Equal(6881, parsed.ListenPort);
        Assert.Equal("TRX 0.1", parsed.Client);

        var data = ExtensionProtocol.CreateMetadataData(3, 2, 40_000, [1, 2, 3]);
        decoded = Assert.IsType<ExtendedMessage>(PeerMessageCodec.Decode(PeerMessageCodec.Encode(data)[4..]));
        Assert.Equal(3, decoded.ExtendedId);
        var metadata = ExtensionProtocol.ParseMetadata(decoded.Payload);
        Assert.Equal(MetadataMessageType.Data, metadata.Type);
        Assert.Equal(2, metadata.Piece);
        Assert.Equal(40_000, metadata.TotalSize);
        Assert.Equal([1, 2, 3], metadata.Data.ToArray());
    }

    [Fact]
    public async Task Busca_os_metadados_de_um_TRX_que_semeia()
    {
        // Muitos pedaços pequenos: o info passa de 16 KiB e vem em mais de um bloco.
        var torrent = TestTorrent.Create(1024, ("grande.bin", 1100 * 1024), ("leia.txt", 100));
        Assert.True(torrent.Metainfo.InfoBytes.Length > ExtensionProtocol.MetadataBlockSize);
        using var dir = new TempDirectory();
        await using var seed = new UploadTests.SeedingTrx(torrent, dir);
        await UploadTests.WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        var queue = new PeerQueue();
        queue.Add([new IPEndPoint(IPAddress.Loopback, 1), seed.EndPoint]); // o primeiro não existe
        var fetcher = new MetadataFetcher(torrent.Metainfo.InfoHash, PeerId.Generate()) { ConnectTimeout = TimeSpan.FromSeconds(2) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var info = await fetcher.FetchAsync(queue, cts.Token);

        Assert.Equal(torrent.Metainfo.InfoBytes.ToArray(), info);
        var rebuilt = TorrentMetainfo.Parse(TorrentMetainfo.BuildTorrentFile(info, torrent.Metainfo.InfoHash, []));
        Assert.Equal(torrent.Metainfo.PieceCount, rebuilt.PieceCount);
    }
}
