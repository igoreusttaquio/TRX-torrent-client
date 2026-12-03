using System.Net;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// Um download na lista do app. Pausar cancela o <see cref="TorrentDownloader"/>;
/// retomar cria outro, que confere o disco e continua de onde parou.
/// </summary>
public sealed class ManagedDownload
{
    private readonly DownloadOptions _options;
    private readonly HttpClient? _httpClient;
    private readonly List<IPEndPoint> _extraPeers = [];
    private readonly object _gate = new();

    private TorrentDownloader? _downloader;
    private CancellationTokenSource? _cts;
    private Task _run = Task.CompletedTask;
    private DownloadStatus? _lastStatus;

    internal ManagedDownload(TorrentMetainfo torrent, string downloadDirectory, DateTimeOffset addedAt,
        DownloadOptions options, HttpClient? httpClient, long knownVerifiedBytes, bool completed)
    {
        Torrent = torrent;
        DownloadDirectory = downloadDirectory;
        AddedAt = addedAt;
        _options = options;
        _httpClient = httpClient;
        IsCompleted = completed;
        _lastStatus = InitialStatus(completed ? DownloadState.Completed : DownloadState.Paused,
            completed ? torrent.TotalLength : knownVerifiedBytes);
    }

    public TorrentMetainfo Torrent { get; }
    public string DownloadDirectory { get; }
    public DateTimeOffset AddedAt { get; }
    public bool IsCompleted { get; private set; }
    public bool IsRunning { get { lock (_gate) return _cts is not null; } }

    /// <summary>Mensagem do último erro, por exemplo disco cheio. Some ao retomar.</summary>
    public string? Error { get; private set; }

    /// <summary>Avisa que algo mudou de estado (começou, pausou, terminou ou falhou).</summary>
    public event EventHandler? StateChanged;

    /// <summary>Caminho do arquivo (torrent simples) ou da pasta (vários arquivos).</summary>
    public string ContentPath => Path.Combine(DownloadDirectory, Torrent.Name);

    public DownloadStatus GetStatus()
    {
        lock (_gate)
        {
            if (_downloader is null || _cts is null)
                return _lastStatus!;

            var status = _downloader.GetStatus();
            // Enquanto confere o disco, mostra o último progresso conhecido em vez de zero.
            return status.State == DownloadState.Checking
                ? status with { BytesVerified = _lastStatus!.BytesVerified, PiecesHave = _lastStatus.PiecesHave }
                : status;
        }
    }

    /// <summary>Peers conhecidos por fora do tracker (usado nos testes).</summary>
    public void AddPeers(IEnumerable<IPEndPoint> peers)
    {
        lock (_gate)
        {
            _extraPeers.AddRange(peers);
            _downloader?.AddPeers(peers);
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_cts is not null || IsCompleted)
                return;
            Error = null;
            _cts = new CancellationTokenSource();
            _downloader = new TorrentDownloader(Torrent, DownloadDirectory, _options, _httpClient);
            _downloader.AddPeers(_extraPeers);
            var downloader = _downloader;
            var token = _cts.Token;
            _run = Task.Run(() => RunAsync(downloader, token), CancellationToken.None);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task PauseAsync()
    {
        CancellationTokenSource? cts;
        Task run;
        lock (_gate)
        {
            cts = _cts;
            run = _run;
        }
        if (cts is null)
            return;
        await cts.CancelAsync().ConfigureAwait(false);
        await run.ConfigureAwait(false);
    }

    /// <summary>Espera o download terminar (ou parar). Útil em testes.</summary>
    public Task WhenStoppedAsync()
    {
        lock (_gate)
            return _run;
    }

    private async Task RunAsync(TorrentDownloader downloader, CancellationToken token)
    {
        try
        {
            await downloader.RunAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            var status = downloader.GetStatus();
            lock (_gate)
            {
                IsCompleted = status.State == DownloadState.Completed;
                _lastStatus = status with
                {
                    State = IsCompleted ? DownloadState.Completed
                        : Error is not null ? DownloadState.Failed
                        : DownloadState.Paused,
                    ConnectedPeers = 0,
                };
                _cts?.Dispose();
                _cts = null;
                _downloader = null;
            }
            await downloader.DisposeAsync().ConfigureAwait(false);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private DownloadStatus InitialStatus(DownloadState state, long verified) => new(
        state, 0, Torrent.PieceCount, verified, Torrent.TotalLength, 0, 0, 0, null);
}
