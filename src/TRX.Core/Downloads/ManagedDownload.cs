using System.Net;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// Um download na lista do app. Pausar cancela o <see cref="TorrentDownloader"/>;
/// retomar cria outro, que continua de onde parou. Depois de completo, rodar é semear.
/// </summary>
public sealed class ManagedDownload
{
    private readonly DownloadOptions _options;
    private readonly HttpClient? _httpClient;
    private readonly PeerListener? _listener;
    private readonly Dht.DhtNode? _dht;
    private readonly List<IPEndPoint> _extraPeers = [];
    private readonly object _gate = new();

    private TorrentDownloader? _downloader;
    private CancellationTokenSource? _cts;
    private Task _run = Task.CompletedTask;
    private DownloadStatus _lastStatus;
    private Bitfield? _have;
    private bool _completed;
    private (long Offset, long? Limit)? _streamingPosition;
    private long _uploadedBefore;
    private long _downloadedBefore;
    private FileSelection _selection;

    internal ManagedDownload(TorrentMetainfo torrent, string downloadDirectory, DateTimeOffset addedAt,
        DownloadOptions options, HttpClient? httpClient, PeerListener? listener, Bitfield? have,
        long knownVerifiedBytes, bool completed, long uploaded = 0, long downloaded = 0, Dht.DhtNode? dht = null,
        FileSelection? selection = null)
    {
        _dht = dht;
        _selection = selection ?? FileSelection.All(torrent);
        _uploadedBefore = uploaded;
        _downloadedBefore = downloaded;
        Torrent = torrent;
        DownloadDirectory = downloadDirectory;
        AddedAt = addedAt;
        _options = options;
        _httpClient = httpClient;
        _listener = listener;
        _have = have;
        _completed = have is not null ? _selection.IsComplete(have) : completed;
        if (_completed && _have is null && _selection.IsAll)
        {
            _have = new Bitfield(torrent.PieceCount);
            _have.SetAll();
        }

        var verified = _have is not null ? _selection.VerifiedBytes(_have) : knownVerifiedBytes;
        _lastStatus = new DownloadStatus(
            _completed ? DownloadState.Completed : DownloadState.Paused,
            _have?.CountSet ?? 0, torrent.PieceCount, verified, _selection.WantedBytes, 0, 0, 0, null);
    }

    /// <summary>Os arquivos escolhidos para baixar.</summary>
    public FileSelection Selection { get { lock (_gate) return _selection; } }

    /// <summary>A escolha de arquivos mudou (para salvar e atualizar a tela).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Marca ou desmarca um arquivo para baixar.</summary>
    public Task SetFileWantedAsync(int fileIndex, bool wanted) => SetSelectionAsync(Selection.With(fileIndex, wanted));

    /// <summary>
    /// Troca os arquivos escolhidos. Rodando, vale na hora; se o download já tinha terminado
    /// e agora falta algo, ele recomeça sozinho.
    /// </summary>
    public async Task SetSelectionAsync(FileSelection selection)
    {
        if (selection.Torrent.InfoHash != Torrent.InfoHash)
            throw new ArgumentException("A seleção é de outro torrent.", nameof(selection));
        TorrentDownloader? downloader;
        lock (_gate)
        {
            if (ReferenceEquals(_selection, selection))
                return;
            _selection = selection;
            downloader = _cts is not null ? _downloader : null;
            if (downloader is null)
            {
                _completed = _have is not null && selection.IsComplete(_have);
                _lastStatus = _lastStatus with
                {
                    TotalBytes = selection.WantedBytes,
                    BytesVerified = _have is not null ? selection.VerifiedBytes(_have) : _lastStatus.BytesVerified,
                    State = _completed ? DownloadState.Completed
                        : _lastStatus.State == DownloadState.Completed ? DownloadState.Paused : _lastStatus.State,
                };
            }
        }

        if (downloader is not null && !downloader.SetSelection(selection))
        {
            // Já semeava e agora falta arquivo: recomeça para voltar a baixar.
            await PauseAsync().ConfigureAwait(false);
            Start();
        }
        else if (downloader is null)
        {
            // Parado: grava já o que tiver ficado guardado à parte.
            try
            {
                using var storage = new Storage.TorrentStorage(Torrent, DownloadDirectory);
                storage.SetSelection(selection);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error = e.Message;
            }
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public TorrentMetainfo Torrent { get; }
    public string DownloadDirectory { get; }
    public DateTimeOffset AddedAt { get; }
    public bool IsRunning { get { lock (_gate) return _cts is not null; } }

    /// <summary>Tem todos os pedaços (concluído parado ou semeando).</summary>
    public bool IsCompleted
    {
        get
        {
            lock (_gate)
            {
                if (_downloader is not null && _cts is not null)
                    return _downloader.GetStatus().State is DownloadState.Completed or DownloadState.Seeding;
                return _completed;
            }
        }
    }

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
                return _lastStatus;

            var status = _downloader.GetStatus();
            // Enquanto confere o disco, mostra o último progresso conhecido em vez de zero.
            return status.State == DownloadState.Checking
                ? status with { BytesVerified = _lastStatus.BytesVerified, PiecesHave = _lastStatus.PiecesHave }
                : status;
        }
    }

    /// <summary>Tudo que já enviamos deste torrent, somando as vezes que ele rodou.</summary>
    public long TotalUploaded
    {
        get
        {
            lock (_gate)
                return _uploadedBefore + (_cts is not null ? _downloader?.GetStatus().BytesSent ?? 0 : 0);
        }
    }

    /// <summary>Tudo que já recebemos de peers, somando as vezes que ele rodou.</summary>
    public long TotalDownloaded
    {
        get
        {
            lock (_gate)
                return _downloadedBefore + (_cts is not null ? _downloader?.GetStatus().BytesReceived ?? 0 : 0);
        }
    }

    /// <summary>Enviado dividido pelo que o torrent tem (ou pelo recebido, se for maior).</summary>
    public double Ratio
    {
        get
        {
            var basis = Math.Max(TotalDownloaded, GetStatus().BytesVerified);
            return basis == 0 ? 0 : (double)TotalUploaded / basis;
        }
    }

    /// <summary>Peers, trackers e mapa de pedaços. Parado, mostra só os pedaços salvos.</summary>
    public TorrentDetails GetDetails()
    {
        lock (_gate)
        {
            if (_downloader is not null && _cts is not null)
                return _downloader.GetDetails();

            var pieces = new PieceState[Torrent.PieceCount];
            if (_have is not null)
                for (var i = 0; i < pieces.Length; i++)
                    pieces[i] = _have[i] ? PieceState.Have : PieceState.Missing;
            var trackers = Torrent.Trackers.SelectMany(t => t).Distinct()
                .Select(u => new TrackerInfo(u.ToString(), TrackerState.Stopped, null, null, null, 0, null))
                .ToList();
            return new TorrentDetails([], trackers, pieces, [], 0, 0, TimeSpan.Zero);
        }
    }

    /// <summary>Os pedaços que já temos, para salvar e retomar sem conferir o disco.</summary>
    public Bitfield? GetHave()
    {
        lock (_gate)
            return (_cts is not null ? _downloader?.GetHave() : null) ?? _have?.Clone();
    }

    /// <summary>Peers conhecidos por fora do tracker (usado nos testes).</summary>
    public void AddPeers(IEnumerable<IPEndPoint> peers)
    {
        var list = peers.ToList();
        lock (_gate)
        {
            _extraPeers.AddRange(list);
            _downloader?.AddPeers(list);
        }
    }

    /// <summary>Começa (ou retoma) o download; se já está completo, começa a semear.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_cts is not null)
                return;
            Error = null;
            _cts = new CancellationTokenSource();
            _downloader = new TorrentDownloader(Torrent, DownloadDirectory, _options, _httpClient, _listener, _dht, _selection);
            _downloader.AddPeers(_extraPeers);
            if (_streamingPosition is { } position)
                _downloader.SetStreamingPosition(position.Offset, position.Limit);
            var downloader = _downloader;
            var token = _cts.Token;
            var have = _have?.Clone();
            _run = Task.Run(() => RunAsync(downloader, have, token), CancellationToken.None);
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

    /// <summary>Espera o download parar. Útil em testes.</summary>
    public Task WhenStoppedAsync()
    {
        lock (_gate)
            return _run;
    }

    /// <summary>
    /// Abre um arquivo do torrent para tocar enquanto baixa. Se o download estiver
    /// pausado, ele é retomado; a posição de leitura passa a ser a prioridade.
    /// </summary>
    public TorrentFileStream OpenFileStream(int fileIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(fileIndex, Torrent.Files.Count);
        // Tocar um arquivo deixado de fora passa a baixá-lo.
        if (!Selection.IsWanted(fileIndex))
            SetSelectionAsync(Selection.With(fileIndex, true)).GetAwaiter().GetResult();
        var stream = new TorrentFileStream(this, Torrent.Files[fileIndex]);
        Start();
        return stream;
    }

    internal void SetStreamingPosition(long torrentOffset, long limitOffset)
    {
        lock (_gate)
        {
            _streamingPosition = (torrentOffset, limitOffset);
            _downloader?.SetStreamingPosition(torrentOffset, limitOffset);
        }
    }

    internal void ClearStreaming()
    {
        lock (_gate)
        {
            _streamingPosition = null;
            _downloader?.ClearStreaming();
        }
    }

    /// <summary>
    /// Espera o pedaço ficar disponível no disco. Se o download for pausado no meio,
    /// retoma e continua esperando no downloader novo.
    /// </summary>
    internal async Task WaitForPieceAsync(int piece, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TorrentDownloader? downloader;
            lock (_gate)
            {
                if (_have?[piece] == true && _cts is null)
                    return; // parado, mas o pedaço já estava no disco
                downloader = _cts is not null ? _downloader : null;
            }

            if (downloader is null)
            {
                Start();
                continue;
            }

            try
            {
                await downloader.WaitForPieceAsync(piece, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // O download parou (pausa ou erro). Espera ele terminar de parar e tenta de novo.
                await WhenStoppedAsync().ConfigureAwait(false);
                if (Error is { } error)
                    throw new IOException("O download falhou: " + error);
            }
        }
    }

    private async Task RunAsync(TorrentDownloader downloader, Bitfield? have, CancellationToken token)
    {
        try
        {
            await downloader.RunAsync(token, have).ConfigureAwait(false);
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
                _uploadedBefore += status.BytesSent;
                _downloadedBefore += status.BytesReceived;
                _have = downloader.GetHave() ?? _have;
                _completed = _have is not null && _selection.IsComplete(_have);
                _lastStatus = status with
                {
                    State = _completed ? DownloadState.Completed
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
}
