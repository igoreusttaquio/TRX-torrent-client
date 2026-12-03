using System.Diagnostics;
using TRX.Core.Downloads;
using TRX.Core.Torrents;

// Ferramenta de desenvolvimento: baixa um .torrent pelo terminal.
// Uso: trx-cli <arquivo.torrent> [pasta de destino]

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Uso: trx-cli <arquivo.torrent> [pasta de destino]");
    return 2;
}

var torrent = await TorrentMetainfo.LoadAsync(args[0]);
var directory = args.Length > 1 ? args[1] : Environment.CurrentDirectory;

Console.WriteLine($"{torrent.Name}");
Console.WriteLine($"  {FormatBytes(torrent.TotalLength)} em {torrent.PieceCount} pedaços de {FormatBytes(torrent.PieceLength)}");
Console.WriteLine($"  info hash {torrent.InfoHash}");
Console.WriteLine($"  destino {Path.GetFullPath(directory)}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
await using var downloader = new TorrentDownloader(torrent, directory, httpClient: http);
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
