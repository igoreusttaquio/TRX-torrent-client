using System.Net;
using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Trackers;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

/// <summary>O TRX enviando dados: conexões de entrada, choke/unchoke e blocos servidos do disco.</summary>
public class UploadTests
{
    private static readonly DownloadOptions Seeder = new()
    {
        UseTrackers = false,
        ChokeInterval = TimeSpan.FromMilliseconds(300),
        OptimisticInterval = TimeSpan.FromMilliseconds(600),
    };

    private static readonly DownloadOptions Leecher = new()
    {
        UseTrackers = false,
        SeedAfterCompletion = false,
        PeerRetryDelay = TimeSpan.FromMilliseconds(200),
    };

    internal static TestTorrent Torrent() => TestTorrent.Create(32 * 1024,
        ("video.mkv", 300_000), ("extras/leia.txt", 1_234));

    /// <summary>Um TRX completo semeando, escutando em loopback.</summary>
    internal sealed class SeedingTrx : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _run;

        public SeedingTrx(TestTorrent torrent, TempDirectory dir, DownloadOptions? options = null)
        {
            foreach (var (path, data) in torrent.Files)
            {
                var full = Path.Combine(dir.Path, "teste", path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, data);
            }
            Listener.Start(preferredPort: 0, loopbackOnly: true);
            Downloader = new TorrentDownloader(torrent.Metainfo, dir.Path, options ?? Seeder, listener: Listener);
            _run = Downloader.RunAsync(_cts.Token);
        }

        public PeerListener Listener { get; } = new();
        public TorrentDownloader Downloader { get; }
        public IPEndPoint EndPoint => new(IPAddress.Loopback, Listener.Port);

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            try { await _run; } catch (OperationCanceledException) { }
            await Downloader.DisposeAsync();
            await Listener.DisposeAsync();
        }
    }

    internal static async Task WaitAsync(Func<bool> condition, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Tempo esgotado esperando a condição.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Outro_TRX_baixa_tudo_do_nosso_upload()
    {
        var torrent = Torrent();
        using var seedDir = new TempDirectory();
        using var leechDir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, seedDir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        await using var leecher = new TorrentDownloader(torrent.Metainfo, leechDir.Path, Leecher);
        leecher.AddPeers([seed.EndPoint]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await leecher.RunAsync(timeout.Token);

        foreach (var (path, data) in torrent.Files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(leechDir.Path, "teste", path)));
        Assert.Equal(torrent.Metainfo.TotalLength, seed.Downloader.GetStatus().BytesSent);
    }

    [Fact]
    public async Task So_envia_depois_de_interested_e_unchoke()
    {
        var torrent = Torrent();
        using var dir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, dir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        await using var client = await PeerConnection.ConnectAsync(
            seed.EndPoint, torrent.Metainfo.InfoHash, PeerId.Generate(), TimeSpan.FromSeconds(5), CancellationToken.None);
        var bitfield = Assert.IsType<BitfieldMessage>(await client.ReceiveAsync(CancellationToken.None));
        Assert.True(Bitfield.FromBytes(bitfield.Bytes, torrent.Metainfo.PieceCount).AllSet);
        // O nosso handshake anuncia extensões, então o TRX responde com o dele (BEP 10).
        Assert.IsType<ExtendedMessage>(await client.ReceiveAsync(CancellationToken.None));

        // Sem interested, o pedido é ignorado.
        await client.SendAsync(new RequestMessage(0, 0, 16_384), CancellationToken.None);
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(800)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReceiveAsync(quiet.Token));

        await client.SendAsync(PeerMessage.Interested, CancellationToken.None);
        Assert.IsType<UnchokeMessage>(await client.ReceiveAsync(CancellationToken.None));

        await client.SendAsync(new RequestMessage(1, 16_384, 16_384), CancellationToken.None);
        var piece = Assert.IsType<PieceMessage>(await client.ReceiveAsync(CancellationToken.None));
        Assert.Equal(torrent.Piece(1)[16_384..32_768], piece.Block.ToArray());
    }

    [Fact]
    public async Task Pedido_fora_do_pedaco_derruba_a_conexao()
    {
        var torrent = Torrent();
        using var dir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, dir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        await using var client = await PeerConnection.ConnectAsync(
            seed.EndPoint, torrent.Metainfo.InfoHash, PeerId.Generate(), TimeSpan.FromSeconds(5), CancellationToken.None);
        await client.ReceiveAsync(CancellationToken.None); // bitfield
        await client.SendAsync(PeerMessage.Interested, CancellationToken.None);
        await client.ReceiveAsync(CancellationToken.None); // unchoke
        await client.SendAsync(new RequestMessage(0, 30_000, 16_384), CancellationToken.None); // passa de 32 KiB

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        PeerMessage? message;
        try
        {
            do
                message = await client.ReceiveAsync(timeout.Token);
            while (message is KeepAliveMessage);
        }
        catch (IOException)
        {
            message = null; // conexão resetada também conta
        }
        Assert.Null(message);
    }

    [Fact]
    public async Task Respeita_as_vagas_de_upload_mas_todos_terminam_pelo_otimista()
    {
        var torrent = Torrent();
        using var seedDir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, seedDir, Seeder with { UploadSlots = 1 });
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);

        var dirs = Enumerable.Range(0, 3).Select(_ => new TempDirectory()).ToList();
        try
        {
            var runs = dirs.Select(async d =>
            {
                await using var leecher = new TorrentDownloader(torrent.Metainfo, d.Path, Leecher with { IdleTimeout = TimeSpan.FromSeconds(30) });
                leecher.AddPeers([seed.EndPoint]);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await leecher.RunAsync(timeout.Token);
            });
            await Task.WhenAll(runs);
        }
        finally
        {
            dirs.ForEach(d => d.Dispose());
        }
        Assert.Equal(3 * torrent.Metainfo.TotalLength, seed.Downloader.GetStatus().BytesSent);
    }

    [Fact]
    public async Task Dois_seeds_nao_ficam_conectados()
    {
        var torrent = Torrent();
        using var dirA = new TempDirectory();
        using var dirB = new TempDirectory();
        await using var a = new SeedingTrx(torrent, dirA);
        await using var b = new SeedingTrx(torrent, dirB);
        await WaitAsync(() => a.Downloader.GetStatus().State == DownloadState.Seeding
                              && b.Downloader.GetStatus().State == DownloadState.Seeding);

        b.Downloader.AddPeers([a.EndPoint]);
        await Task.Delay(1500);
        Assert.Equal(0, a.Downloader.GetStatus().ConnectedPeers);
        Assert.Equal(0, b.Downloader.GetStatus().ConnectedPeers);
    }
}
