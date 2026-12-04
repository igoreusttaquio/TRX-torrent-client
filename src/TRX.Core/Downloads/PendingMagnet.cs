using System.Net;
using TRX.Core.Dht;
using TRX.Core.Peers;
using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Core.Downloads;

/// <summary>
/// Um link magnet esperando os metadados: procura peers no link, nos trackers e no DHT,
/// e pede o dicionário info a eles. Quando chega, vira um download normal.
/// </summary>
public sealed class PendingMagnet
{
    private readonly PeerQueue _peers = new();
    private readonly CancellationTokenSource _cts = new();
    private MetadataFetcher? _fetcher;
    private volatile string _status = "Procurando peers";

    internal PendingMagnet(MagnetLink link, string text, string downloadDirectory, DateTimeOffset addedAt)
    {
        Link = link;
        Text = text;
        DownloadDirectory = downloadDirectory;
        AddedAt = addedAt;
    }

    public MagnetLink Link { get; }

    /// <summary>O link como foi colado (é o que se salva para retomar).</summary>
    public string Text { get; }

    public string DownloadDirectory { get; }
    public DateTimeOffset AddedAt { get; }

    /// <summary>O que está acontecendo agora, para mostrar no cartão.</summary>
    public string Status => _status;

    /// <summary>Peers encontrados até agora (link, trackers e DHT).</summary>
    public int PeersFound => _peers.Count;

    /// <summary>Peers já consultados.</summary>
    public int PeersTried => _fetcher?.Attempts ?? 0;

    public bool IsCancelled => _cts.IsCancellationRequested;

    /// <summary>Os peers achados, para o download começar sem esperar trackers e DHT de novo.</summary>
    internal IReadOnlyList<IPEndPoint> KnownPeers => _peers.Snapshot();

    internal void Cancel() => _cts.Cancel();

    internal async Task<byte[]> FetchAsync(HttpClient? http, bool useTrackers, DhtNode? dht, int port, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        var token = linked.Token;
        var peerId = PeerId.Generate();
        _peers.Add(Link.Peers);
        _fetcher = new MetadataFetcher(Link.InfoHash, peerId);

        var sources = new List<Task>();
        if (useTrackers)
        {
            var client = new TrackerClient(http);
            foreach (var tracker in Link.Trackers.Where(t => t.Scheme == "udp" || (t.Scheme is "http" or "https" && http is not null)).Take(12))
                sources.Add(TrackerLoopAsync(client, tracker, peerId, port, token));
        }
        if (dht is not null)
            sources.Add(DhtLoopAsync(dht, token));
        if (sources.Count == 0 && Link.Peers.Count == 0)
            throw new TorrentFormatException("O link não tem trackers nem peers e o DHT está desligado.");

        try
        {
            var fetch = _fetcher.FetchAsync(_peers, token);
            var progress = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    _status = PeersFound == 0
                        ? "Procurando peers"
                        : $"Pedindo os metadados a {PeersFound} {(PeersFound == 1 ? "peer" : "peers")}";
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
            }, token);
            var info = await fetch.ConfigureAwait(false);
            _status = "Metadados recebidos";
            return info;
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(sources).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        }
    }

    private async Task TrackerLoopAsync(TrackerClient client, Uri url, byte[] peerId, int port, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var wait = TimeSpan.FromMinutes(2);
            try
            {
                var request = new TrackerAnnounceRequest(Link.InfoHash, peerId, port, 0, 0,
                    Left: Link.Size ?? 1, TrackerEvent.Started, NumWant: 80);
                var response = await client.AnnounceAsync(url, request, token).ConfigureAwait(false);
                _peers.Add(response.Peers);
                wait = response.MinInterval ?? TimeSpan.FromMinutes(1);
            }
            catch (TrackerException)
            {
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await Task.Delay(wait, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task DhtLoopAsync(DhtNode dht, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                _peers.Add(await dht.FindPeersAsync(Link.InfoHash, announcePort: null, token).ConfigureAwait(false));
                await Task.Delay(TimeSpan.FromSeconds(PeersFound < 5 ? 10 : 60), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                return;
            }
        }
    }
}
