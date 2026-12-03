using System.Diagnostics;
using TRX.Core.Downloads;
using TRX.Core.Torrents;

// Ferramenta de desenvolvimento: baixa um .torrent pelo terminal.
// Uso: trx-cli <arquivo.torrent | link magnet> [pasta de destino] [--peer host:porta]... [--no-trackers] [--no-dht]

Console.OutputEncoding = System.Text.Encoding.UTF8;

var peers = new List<System.Net.IPEndPoint>();
var useTrackers = true;
var useDht = true;
var positional = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--peer" && i + 1 < args.Length && System.Net.IPEndPoint.TryParse(args[++i], out var peer))
        peers.Add(peer);
    else if (args[i] == "--no-trackers")
        useTrackers = false;
    else if (args[i] == "--no-dht")
        useDht = false;
    else
        positional.Add(args[i]);
}

if (positional.Count is < 1 or > 2 || (!useTrackers && !useDht && peers.Count == 0))
{
    Console.Error.WriteLine("Uso: trx-cli <arquivo.torrent | link magnet> [pasta de destino] [--peer host:porta]... [--no-trackers] [--no-dht]");
    return 2;
}
args = [.. positional];

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var dht = useDht ? new TRX.Core.Dht.DhtNode(6882) : null;
dht?.Start();

TorrentMetainfo torrent;
if (MagnetLink.LooksLikeMagnet(args[0]))
{
    var link = MagnetLink.Parse(args[0]);
    Console.WriteLine($"Magnet {link.Title}: buscando os metadados com os peers" + (dht is null ? "" : " (DHT)"));
    var queue = new PeerQueue();
    queue.Add(link.Peers.Concat(peers));
    var fetcher = new MetadataFetcher(link.InfoHash, TRX.Core.Trackers.PeerId.Generate());
    using var found = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
    var search = Task.Run(async () =>
    {
        while (dht is not null && !found.IsCancellationRequested)
        {
            var list = await dht.FindPeersAsync(link.InfoHash, null, found.Token);
            queue.Add(list);
            Console.WriteLine($"  DHT: {dht.NodeCount} nós, {queue.Count} peers achados, {fetcher.Attempts} consultados");
            await Task.Delay(5000, found.Token).ContinueWith(_ => { });
        }
    });
    var clockMeta = Stopwatch.StartNew();
    var info = await fetcher.FetchAsync(queue, cts.Token);
    await found.CancelAsync();
    Console.WriteLine($"  metadados recebidos em {clockMeta.Elapsed.TotalSeconds:0.0} s ({FormatBytes(info.Length)})");
    torrent = TorrentMetainfo.Parse(TorrentMetainfo.BuildTorrentFile(info, link.InfoHash, link.Trackers));
    peers.AddRange(queue.Snapshot());
}
else
    torrent = await TorrentMetainfo.LoadAsync(args[0]);
var directory = args.Length > 1 ? args[1] : Environment.CurrentDirectory;

Console.WriteLine($"{torrent.Name}");
Console.WriteLine($"  {FormatBytes(torrent.TotalLength)} em {torrent.PieceCount} pedaços de {FormatBytes(torrent.PieceLength)}");
Console.WriteLine($"  info hash {torrent.InfoHash}");
Console.WriteLine($"  destino {Path.GetFullPath(directory)}");

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
var options = new DownloadOptions { UseTrackers = useTrackers, SeedAfterCompletion = false };
await using var downloader = new TorrentDownloader(torrent, directory, options, http, dht: dht);
downloader.AddPeers(peers);
var run = downloader.RunAsync(cts.Token);

var clock = Stopwatch.StartNew();
var lastBytes = 0L;
var lastTime = TimeSpan.Zero;
while (!run.IsCompleted)
{
    await Task.WhenAny(run, Task.Delay(1000));
    var status = downloader.GetStatus();
    var now = clock.Elapsed;
    var speed = (status.BytesReceived - lastBytes) / Math.Max(0.001, (now - lastTime).TotalSeconds);
    lastBytes = status.BytesReceived;
    lastTime = now;

    var line = $"{status.State,-11} {status.Progress,7:P1}  {status.PiecesHave}/{status.PiecesTotal} pedaços  " +
               $"{FormatBytes((long)speed)}/s  peers {status.ConnectedPeers}/{status.KnownPeers}";
    if (status.LastTrackerError is { } error)
        line += $"  tracker: {error}";
    Console.WriteLine(line);
}

try
{
    await run;
    Console.WriteLine($"Concluído em {clock.Elapsed.ToString(@"hh\:mm\:ss")}.");
    return 0;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Parado. Rode de novo para retomar.");
    return 1;
}

static string FormatBytes(long bytes)
{
    string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
    double value = bytes;
    var unit = 0;
    while (value >= 1024 && unit < units.Length - 1)
    {
        value /= 1024;
        unit++;
    }
    return $"{value:0.#} {units[unit]}";
}
