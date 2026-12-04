using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using TRX.Core.Downloads;
using TRX.Core.Torrents;
using TRX.Core.Trackers;
using TRX.Tests.Support;
using static TRX.Tests.Downloads.UploadTests;

namespace TRX.Tests.Trackers;

/// <summary>Trackers udp:// (BEP 15) contra um tracker falso no loopback.</summary>
public class UdpTrackerClientTests
{
    private static readonly InfoHash Hash = InfoHash.FromHex("a1dfefec1a9dd7fa8a041ebeeea271db55126d2f");
    private static readonly byte[] TestPeerId = "-TX0100-abcdefghijkl"u8.ToArray();

    private static TrackerAnnounceRequest Request(TrackerEvent trackerEvent = TrackerEvent.Started) => new(
        Hash, TestPeerId, Port: 6881, Uploaded: 5, Downloaded: 10, Left: 990, trackerEvent, NumWant: 50);

    private static readonly UdpTrackerClient Fast = new()
    {
        Timeouts = [TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)],
    };

    [Fact]
    public async Task Anuncia_e_recebe_peers_seeders_e_leechers()
    {
        await using var tracker = new FakeUdpTracker { Peers = [new IPEndPoint(IPAddress.Parse("10.1.2.3"), 51413)] };
        var response = await Fast.AnnounceAsync(tracker.Url, Request());

        var peer = Assert.Single(response.Peers);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.1.2.3"), 51413), peer);
        Assert.Equal(7, response.Seeders);
        Assert.Equal(3, response.Leechers);
        Assert.Equal(TimeSpan.FromMinutes(30), response.Interval);

        // O pacote leva o que o tracker precisa, nas posições da BEP 15.
        var announce = tracker.LastAnnounce!;
        Assert.Equal(Hash.Span.ToArray(), announce[16..36]);
        Assert.Equal(TestPeerId, announce[36..56]);
        Assert.Equal(10, BinaryPrimitives.ReadInt64BigEndian(announce.AsSpan(56)));
        Assert.Equal(990, BinaryPrimitives.ReadInt64BigEndian(announce.AsSpan(64)));
        Assert.Equal(5, BinaryPrimitives.ReadInt64BigEndian(announce.AsSpan(72)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(announce.AsSpan(80))); // started
        Assert.Equal(50, BinaryPrimitives.ReadInt32BigEndian(announce.AsSpan(92)));
        Assert.Equal(6881, BinaryPrimitives.ReadUInt16BigEndian(announce.AsSpan(96)));
    }

    [Fact]
    public async Task Manda_de_novo_quando_o_pacote_se_perde()
    {
        await using var tracker = new FakeUdpTracker { DropFirst = 2 };
        var response = await Fast.AnnounceAsync(tracker.Url, Request());
        Assert.Empty(response.Peers);
        Assert.True(tracker.Received >= 4);
    }

    [Fact]
    public async Task Reaproveita_o_connection_id_por_um_minuto()
    {
        await using var tracker = new FakeUdpTracker();
        var client = new UdpTrackerClient();
        await client.AnnounceAsync(tracker.Url, Request());
        await client.AnnounceAsync(tracker.Url, Request(TrackerEvent.None));
        Assert.Equal(1, tracker.Connects);
        Assert.Equal(2, tracker.Announces);
    }

    [Fact]
    public async Task Erro_do_tracker_vira_TrackerException_com_o_motivo()
    {
        await using var tracker = new FakeUdpTracker { Error = "torrent não registrado" };
        var e = await Assert.ThrowsAsync<TrackerException>(() => Fast.AnnounceAsync(tracker.Url, Request()));
        Assert.Contains("torrent não registrado", e.Message);
    }

    [Fact]
    public async Task Tracker_mudo_falha_rapido()
    {
        await using var tracker = new FakeUdpTracker { DropFirst = int.MaxValue };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TrackerException>(() => Fast.AnnounceAsync(tracker.Url, Request()));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Fact]
    public void Resposta_curta_ou_de_outra_acao_e_recusada()
    {
        Assert.Throws<TrackerException>(() => UdpTrackerClient.ParseAnnounce(new byte[12], ipv6: false));
        var connect = new byte[20]; // ação 0, não 1
        Assert.Throws<TrackerException>(() => UdpTrackerClient.ParseAnnounce(connect, ipv6: false));
    }

    [Fact]
    public async Task Baixa_um_torrent_que_so_tem_tracker_UDP()
    {
        await using var tracker = new FakeUdpTracker();
        var torrent = TestTorrent.CreateWithTracker(tracker.Url.ToString(), 32 * 1024, ("filme.mkv", 150_000), ("legenda.srt", 2_000));
        using var seedDir = new TempDirectory();
        using var leechDir = new TempDirectory();
        await using var seed = new SeedingTrx(torrent, seedDir);
        await WaitAsync(() => seed.Downloader.GetStatus().State == DownloadState.Seeding);
        tracker.Peers = [seed.EndPoint];

        // Sem HttpClient: o tracker UDP não precisa dele.
        await using var leecher = new TorrentDownloader(torrent.Metainfo, leechDir.Path,
            new DownloadOptions { SeedAfterCompletion = false, PeerRetryDelay = TimeSpan.FromMilliseconds(200) });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await leecher.RunAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            var trackers = string.Join("; ", leecher.GetDetails().Trackers.Select(t => $"{t.Url} {t.State} {t.Message} {t.PeersReceived}"));
            Assert.Fail($"Não terminou. Trackers: {trackers}. Tracker falso recebeu {tracker.Received}, anúncios {tracker.Announces}.");
        }

        Assert.Equal(torrent.Files[0].Data, await File.ReadAllBytesAsync(Path.Combine(leechDir.Path, "teste", "filme.mkv")));
        var info = Assert.Single(leecher.GetDetails().Trackers, t => t.Url.StartsWith("udp://"));
        Assert.Equal(TrackerState.Working, info.State);
    }

    /// <summary>Tracker UDP mínimo: responde connect e announce como a BEP 15 manda.</summary>
    private sealed class FakeUdpTracker : IAsyncDisposable
    {
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _run;
        private readonly long _connectionId = 0x1234_5678_9ABC;

        public FakeUdpTracker() => _run = Task.Run(RunAsync);

        public Uri Url => new($"udp://127.0.0.1:{((IPEndPoint)_udp.Client.LocalEndPoint!).Port}/announce");
        public IReadOnlyList<IPEndPoint> Peers { get; set; } = [];
        public int DropFirst { get; init; }
        public string? Error { get; init; }
        public int Received, Connects, Announces;
        public byte[]? LastAnnounce;

        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult packet;
                try
                {
                    packet = await _udp.ReceiveAsync(_stop.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    if (_stop.IsCancellationRequested)
                        return;
                    continue;
                }
                var data = packet.Buffer;
                if (Interlocked.Increment(ref Received) <= DropFirst || data.Length < 16)
                    continue;
                var action = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(8));
                var transaction = data.AsSpan(12, 4).ToArray();
                byte[] reply;
                if (Error is not null)
                {
                    var text = System.Text.Encoding.UTF8.GetBytes(Error);
                    reply = new byte[8 + text.Length];
                    BinaryPrimitives.WriteInt32BigEndian(reply, 3);
                    transaction.CopyTo(reply, 4);
                    text.CopyTo(reply, 8);
                }
                else if (action == 0 && BinaryPrimitives.ReadInt64BigEndian(data) == 0x41727101980)
                {
                    Interlocked.Increment(ref Connects);
                    reply = new byte[16];
                    transaction.CopyTo(reply, 4);
                    BinaryPrimitives.WriteInt64BigEndian(reply.AsSpan(8), _connectionId);
                }
                else if (action == 1 && data.Length >= 98 && BinaryPrimitives.ReadInt64BigEndian(data) == _connectionId)
                {
                    Interlocked.Increment(ref Announces);
                    LastAnnounce = data;
                    var peers = Peers;
                    reply = new byte[20 + 6 * peers.Count];
                    BinaryPrimitives.WriteInt32BigEndian(reply, 1);
                    transaction.CopyTo(reply, 4);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(8), 1800);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(12), 3);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(16), 7);
                    for (var i = 0; i < peers.Count; i++)
                    {
                        peers[i].Address.GetAddressBytes().CopyTo(reply, 20 + 6 * i);
                        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(24 + 6 * i), (ushort)peers[i].Port);
                    }
                }
                else
                    continue;
                await _udp.SendAsync(reply, packet.RemoteEndPoint);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _udp.Dispose();
            try { await _run; } catch (OperationCanceledException) { }
        }
    }
}
