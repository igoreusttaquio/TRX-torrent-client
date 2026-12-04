using System.Net;
using TRX.Core.Peers;
using TRX.Core.Storage;
using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Core.Downloads;

/// <summary>
/// Baixa e semeia um torrent: pede peers aos trackers, conecta e aceita conexões,
/// pede blocos, confere o SHA-1 de cada pedaço, grava no disco e envia blocos a quem pede.
/// </summary>
public sealed partial class TorrentDownloader : IAsyncDisposable
{
    private static readonly TimeSpan LoopInterval = TimeSpan.FromMilliseconds(500);

    private readonly TorrentMetainfo _torrent;
    private readonly DownloadOptions _options;
    private readonly TrackerClient? _tracker;
    private readonly PeerListener? _listener;
    private readonly Dht.DhtNode? _dht;
    private readonly TorrentStorage _storage;
    private readonly byte[] _peerId = PeerId.Generate();
    private readonly object _gate = new();

    private readonly Dictionary<IPEndPoint, DateTimeOffset> _candidates = [];
    private readonly HashSet<IPEndPoint> _active = [];
    private readonly List<PeerSession> _sessions = [];
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private PiecePicker? _picker;
    private DownloadState _state = DownloadState.Checking;
    private long _bytesReceived;
    private long _bytesSent;
    private int _piecesChecked;
    private string? _lastTrackerError;
    private bool _completedAnnounced;
    private DateTimeOffset _nextChoke;
    private DateTimeOffset _nextOptimistic;
    private PeerSession? _optimistic;
    private CancellationToken _runToken;
    private long _wastedBytes;
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Dictionary<string, TrackerInfo> _trackers = [];
    private FileSelection _selection;
    private int _selectionVersion;

    public TorrentDownloader(TorrentMetainfo torrent, string downloadDirectory, DownloadOptions? options = null,
        HttpClient? httpClient = null, PeerListener? listener = null, Dht.DhtNode? dht = null,
        FileSelection? selection = null)
    {
        _torrent = torrent;
        _selection = selection ?? FileSelection.All(torrent);
        _options = options ?? new DownloadOptions();
        _listener = listener;
        // Torrents privados (BEP 27) só usam o tracker.
        _dht = torrent.IsPrivate ? null : dht;
        if (_dht is not null)
            _trackers[DhtName] = new TrackerInfo(DhtName, TrackerState.Waiting, null, null, null, 0, null);
        _storage = new TorrentStorage(torrent, downloadDirectory);
        _storage.SetSelection(_selection);
        foreach (var url in torrent.Trackers.SelectMany(tier => tier).Distinct())
        {
            var supported = url.Scheme == "udp" || (url.Scheme is "http" or "https" && httpClient is not null);
            _trackers.TryAdd(url.ToString(), new TrackerInfo(url.ToString(),
                !_options.UseTrackers ? TrackerState.Stopped : supported ? TrackerState.Waiting : TrackerState.Unsupported,
                supported ? null : $"Tipo de tracker não suportado ({url.Scheme})", null, null, 0, null));
        }
        if (_options.UseTrackers)
            _tracker = new TrackerClient(httpClient);
    }

    public TorrentMetainfo Torrent => _torrent;
    public string DownloadDirectory => _storage.DownloadDirectory;

    public FileSelection Selection { get { lock (_gate) return _selection; } }

    /// <summary>
    /// Troca os arquivos escolhidos sem parar. Devolve false se o download já tinha terminado e
    /// agora falta coisa: aí quem chamou precisa parar e começar de novo.
    /// </summary>
    public bool SetSelection(FileSelection selection)
    {
        _storage.SetSelection(selection);
        lock (_gate)
        {
            _selection = selection;
            _selectionVersion++;
            if (_picker is null)
                return true;
            var wasComplete = _completed.Task.IsCompleted;
            _picker.Wanted = selection.Pieces;
            if (_picker.IsComplete && !wasComplete)
            {
                _state = _options.SeedAfterCompletion ? DownloadState.Seeding : DownloadState.Completed;
                _completed.TrySetResult();
            }
            return !wasComplete || _picker.IsComplete;
        }
    }
    private int AnnouncedPort => _listener?.ExternalPort ?? (_listener?.Port is > 0 and var port ? port : _options.Port);

    /// <summary>Peers conhecidos por outro meio (testes, DHT no futuro).</summary>
    public void AddPeers(IEnumerable<IPEndPoint> peers)
    {
        lock (_gate)
        {
            foreach (var peer in peers)
                _candidates.TryAdd(Normalize(peer), DateTimeOffset.MinValue);
        }
    }

    /// <summary>Cópia dos pedaços que já temos, ou null antes da conferência do disco.</summary>
    public Bitfield? GetHave()
    {
        lock (_gate)
            return _picker?.Have.Clone();
    }

    public DownloadStatus GetStatus()
    {
        lock (_gate)
        {
            var have = _picker?.Have;
            var verified = have is null ? 0 : _selection.VerifiedBytes(have);

            return new DownloadStatus(
                _state,
                have?.CountSet ?? 0,
                _torrent.PieceCount,
                verified,
                _selection.WantedBytes,
                Interlocked.Read(ref _bytesReceived),
                _sessions.Count(s => s.IsReady),
                _candidates.Count + _active.Count,
                _lastTrackerError,
                (double)Volatile.Read(ref _piecesChecked) / Math.Max(1, _torrent.PieceCount),
                Interlocked.Read(ref _bytesSent));
        }
    }

    /// <summary>Peers, trackers, mapa de pedaços e disponibilidade, para o painel de detalhes.</summary>
    public TorrentDetails GetDetails()
    {
        lock (_gate)
        {
            var peers = _sessions.Select(s => s.Snapshot()).OfType<PeerInfo>().ToList();
            PieceState[] pieces;
            int[] availability;
            if (_picker is null)
            {
                pieces = new PieceState[_torrent.PieceCount];
                availability = [];
            }
            else
            {
                pieces = _picker.GetPieceStates();
                availability = _picker.GetAvailability();
            }
            return new TorrentDetails(
                peers,
                [.. _trackers.Values],
                pieces,
                availability,
                _sessions.Count(s => s.IsReady && s.IsSeed),
                Interlocked.Read(ref _wastedBytes),
                DateTimeOffset.UtcNow - _startedAt,
                _picker?.PriorityStart ?? -1);
        }
    }

    private void SetTracker(Uri url, Func<TrackerInfo, TrackerInfo> update) => SetTracker(url.ToString(), update);

    private void SetTracker(string key, Func<TrackerInfo, TrackerInfo> update)
    {
        lock (_gate)
            if (_trackers.TryGetValue(key, out var info))
                _trackers[key] = update(info);
    }

    /// <summary>
    /// Roda até ser cancelado, ou até completar se <see cref="DownloadOptions.SeedAfterCompletion"/>
    /// estiver desligado. Com <paramref name="trustedHave"/> (salvo na última vez), pula a
    /// conferência do disco se os arquivos tiverem o tamanho esperado.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken, Bitfield? trustedHave = null)
    {
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = runCts.Token;
        var background = new List<Task>();
        try
        {
            _storage.CreateFiles();
            Bitfield have;
            if (trustedHave is not null && trustedHave.Length == _torrent.PieceCount && _storage.FilesCover(trustedHave))
            {
                have = trustedHave.Clone();
                Volatile.Write(ref _piecesChecked, _torrent.PieceCount);
            }
            else
            {
                var checkProgress = new Progress(count => Volatile.Write(ref _piecesChecked, count));
                have = await _storage.CheckExistingAsync(checkProgress, token).ConfigureAwait(false);
            }

            bool complete;
            lock (_gate)
            {
                _picker = new PiecePicker(_torrent, have) { Wanted = _selection.Pieces };
                complete = _picker.IsComplete;
                _state = complete ? DownloadState.Completed : DownloadState.Downloading;
                _completedAnnounced = complete; // já estava completo: o tracker não precisa do evento
            }
            ApplyStreamingPosition();
            if (complete)
            {
                _completed.TrySetResult();
                if (!_options.SeedAfterCompletion)
                    return;
            }

            _runToken = token;
            _listener?.Register(_torrent.InfoHash, OnIncomingAsync);
            if (_tracker is not null)
                background.Add(TrackerLoopAsync(token));
            background.Add(PeerLoopAsync(token));
            if (_dht is not null)
                background.Add(DhtLoopAsync(token));

            await _completed.Task.WaitAsync(token).ConfigureAwait(false);
            lock (_gate)
                _state = _options.SeedAfterCompletion ? DownloadState.Seeding : DownloadState.Completed;
            if (_options.SeedAfterCompletion)
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
                _state = _picker?.IsComplete == true ? DownloadState.Completed : DownloadState.Stopped;
            throw;
        }
        catch
        {
            lock (_gate)
                _state = DownloadState.Failed;
            throw;
        }
        finally
        {
            CancelPieceWaiters();
            _listener?.Unregister(_torrent.InfoHash);
            await runCts.CancelAsync().ConfigureAwait(false);
            PeerSession[] sessions;
            lock (_gate)
                sessions = [.. _sessions];
            await Task.WhenAll(background.Concat(sessions.Select(s => s.Completion)))
                .ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)
                .ConfigureAwait(false);
            _storage.CloseFiles();
            await AnnounceFinalAsync().ConfigureAwait(false);
        }
    }

    /// <summary>No máximo quantos trackers anunciar ao mesmo tempo (alguns torrents trazem dezenas).</summary>
    private const int MaxTrackers = 12;

    private List<Uri> AnnounceUrls()
    {
        lock (_gate)
            return [.. _torrent.Trackers.SelectMany(tier => tier)
                .Where(u => _trackers.TryGetValue(u.ToString(), out var t) && t.State != TrackerState.Unsupported)
                .Distinct()
                .Take(MaxTrackers)];
    }

    /// <summary>Anuncia a todos os trackers em paralelo, cada um no seu ritmo.</summary>
    private async Task TrackerLoopAsync(CancellationToken token)
    {
        var urls = AnnounceUrls();
        if (urls.Count == 0)
        {
            lock (_gate)
                _lastTrackerError = _torrent.Trackers.Count == 0 ? null : "Nenhum tracker deste torrent é suportado.";
            return;
        }
        await Task.WhenAll(urls.Select(url => OneTrackerLoopAsync(url, token))).ConfigureAwait(false);
    }

    private async Task OneTrackerLoopAsync(Uri url, CancellationToken token)
    {
        var trackerEvent = TrackerEvent.Started;
        var failures = 0;
        var nextAnnounce = DateTimeOffset.MinValue;
        var completedSent = false;
        while (!token.IsCancellationRequested)
        {
            // Ao completar, avisa o tracker na hora, sem esperar o intervalo.
            bool complete;
            lock (_gate)
                complete = _picker!.IsComplete;
            if (complete && !completedSent && trackerEvent == TrackerEvent.None && failures == 0)
            {
                trackerEvent = TrackerEvent.Completed;
                nextAnnounce = DateTimeOffset.MinValue;
            }

            if (DateTimeOffset.UtcNow < nextAnnounce)
            {
                try
                {
                    await Task.Delay(LoopInterval * 2, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            try
            {
                SetTracker(url, t => t with { State = t.State == TrackerState.Working ? t.State : TrackerState.Updating, NextAnnounce = null });
                var response = await _tracker!.AnnounceAsync(url, CreateRequest(trackerEvent), token).ConfigureAwait(false);
                failures = 0;
                SetTracker(url, t => t with
                {
                    State = TrackerState.Working,
                    Message = response.WarningMessage,
                    Seeders = response.Seeders,
                    Leechers = response.Leechers,
                    PeersReceived = response.Peers.Count,
                });
                if (trackerEvent == TrackerEvent.Completed)
                {
                    completedSent = true;
                    lock (_gate)
                        _completedAnnounced = true;
                }
                trackerEvent = TrackerEvent.None;
                AddPeers(response.Peers);
                lock (_gate)
                    _lastTrackerError = null;

                // Com poucos peers, pergunta de novo mais cedo (respeitando o mínimo do tracker).
                var few = GetStatus().KnownPeers < 5;
                var wait = few ? response.MinInterval ?? TimeSpan.FromMinutes(2) : response.Interval;
                nextAnnounce = DateTimeOffset.UtcNow + (wait < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait);
                var next = nextAnnounce;
                SetTracker(url, t => t with { NextAnnounce = next });
            }
            catch (TrackerException e)
            {
                failures++;
                lock (_gate)
                    if (!_trackers.Values.Any(t => t.State == TrackerState.Working))
                        _lastTrackerError = e.Message;
                // Tracker fora do ar: espera cada vez mais (30 s, 1 min, 2 min... até 30 min).
                var wait = TimeSpan.FromSeconds(Math.Min(1800, 30 * Math.Pow(2, Math.Min(failures - 1, 6))));
                nextAnnounce = DateTimeOffset.UtcNow + wait;
                var next = nextAnnounce;
                SetTracker(url, t => t with { State = TrackerState.Error, Message = e.Message, NextAnnounce = next });
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Nome da linha do DHT na lista de trackers.</summary>
    public const string DhtName = "DHT";

    /// <summary>Procura peers no DHT e se anuncia lá; com poucos peers, procura mais vezes.</summary>
    private async Task DhtLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var peers = await _dht!.FindPeersAsync(_torrent.InfoHash, AnnouncedPort, token).ConfigureAwait(false);
                    AddPeers(peers);
                    var nodes = _dht.NodeCount;
                    SetTracker(DhtName, t => t with
                    {
                        State = nodes > 0 ? TrackerState.Working : TrackerState.Error,
                        Message = nodes > 0 ? $"{nodes} nós na tabela" : "Sem resposta da rede DHT",
                        PeersReceived = peers.Count,
                    });
                }
                catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
                {
                }
                var few = GetStatus().KnownPeers < 10;
                var wait = few ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(15);
                SetTracker(DhtName, t => t with { NextAnnounce = DateTimeOffset.UtcNow + wait });
                await Task.Delay(few ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(15), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private TrackerAnnounceRequest CreateRequest(TrackerEvent trackerEvent)
    {
        var status = GetStatus();
        return new TrackerAnnounceRequest(
            _torrent.InfoHash, _peerId, AnnouncedPort,
            Uploaded: status.BytesSent,
            Downloaded: status.BytesReceived,
            Left: status.TotalBytes - status.BytesVerified,
            trackerEvent,
            NumWant: 80);
    }

    private async Task AnnounceFinalAsync()
    {
        if (_tracker is null || _picker is null)
            return;
        // Só os que responderam: avisa que saímos, todos ao mesmo tempo e sem passar de 5 s.
        List<Uri> working;
        var urls = AnnounceUrls();
        lock (_gate)
            working = [.. urls.Where(u => _trackers[u.ToString()].State == TrackerState.Working)];
        if (working.Count == 0)
            return;
        var trackerEvent = _picker.IsComplete && !_completedAnnounced ? TrackerEvent.Completed : TrackerEvent.Stopped;
        var request = CreateRequest(trackerEvent);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(working.Select(async url =>
        {
            try
            {
                await _tracker.AnnounceAsync(url, request, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is TrackerException or OperationCanceledException)
            {
                // Melhor esforço: o tracker esquece o peer sozinho.
            }
        })).ConfigureAwait(false);
    }

    /// <summary>Abre conexões com candidatos e revê quem recebe dados.</summary>
    private async Task PeerLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            lock (_gate)
            {
                // Completo, só vale conectar para semear; candidatos que forem seeds são descartados no bitfield.
                var now = DateTimeOffset.UtcNow;
                var free = _options.MaxPeers - _sessions.Count;
                var ready = _candidates.Where(c => c.Value <= now).Select(c => c.Key).Take(Math.Max(0, free)).ToList();
                foreach (var endPoint in ready)
                {
                    _candidates.Remove(endPoint);
                    _active.Add(endPoint);
                    StartSession(new PeerSession(this, endPoint, incoming: null), token);
                }
            }
            UpdateChoking();
            await Task.Delay(LoopInterval, token).ConfigureAwait(false);
        }
    }

    private Task OnIncomingAsync(IncomingPeer incoming)
    {
        lock (_gate)
        {
            if (_picker is null || _sessions.Count >= _options.MaxPeers
                || _sessions.Any(s => s.RemotePeerId?.AsSpan().SequenceEqual(incoming.RemoteHandshake.PeerId) == true))
            {
                incoming.Client.Dispose();
                return Task.CompletedTask;
            }
            StartSession(new PeerSession(this, incoming.RemoteEndPoint, incoming), _runToken);
        }
        return Task.CompletedTask;
    }

    private void StartSession(PeerSession session, CancellationToken token)
    {
        _sessions.Add(session);
        session.Start(token);
    }

    /// <summary>
    /// Escolhe quem recebe dados (BEP 3, "choking"): os que mais nos deram (ou, semeando,
    /// os que mais recebem) ficam com as vagas, e uma vaga roda entre os outros (otimista).
    /// Vagas livres são preenchidas na hora, para quem pede não esperar a próxima revisão.
    /// </summary>
    private void UpdateChoking()
    {
        List<(PeerSession Session, bool Unchoke)> changes = [];
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var interested = _sessions.Where(s => s.IsReady && s.PeerInterested).ToList();
            var unchoked = _sessions.Where(s => s.IsReady && !s.AmChoking).ToList();

            if (now >= _nextChoke)
            {
                _nextChoke = now + _options.ChokeInterval;
                var seeding = _picker?.IsComplete == true;
                if (now >= _nextOptimistic || _optimistic is null || !interested.Contains(_optimistic))
                {
                    _nextOptimistic = now + _options.OptimisticInterval;
                    var others = interested.Where(s => s != _optimistic).ToList();
                    _optimistic = others.Count > 0 ? others[Random.Shared.Next(others.Count)] : _optimistic;
                }

                var regular = interested
                    .Where(s => s != _optimistic)
                    .OrderByDescending(s => seeding ? s.TakeSentSinceReview() : s.TakeReceivedSinceReview())
                    .Take(Math.Max(0, _options.UploadSlots - 1))
                    .ToHashSet();
                if (_optimistic is not null && interested.Contains(_optimistic))
                    regular.Add(_optimistic);

                foreach (var session in _sessions.Where(s => s.IsReady))
                {
                    var shouldUnchoke = regular.Contains(session);
                    if (shouldUnchoke == session.AmChoking)
                        changes.Add((session, shouldUnchoke));
                }
            }
            else
            {
                var free = _options.UploadSlots - unchoked.Count(s => s.PeerInterested);
                foreach (var session in interested.Where(s => s.AmChoking).Take(Math.Max(0, free)))
                    changes.Add((session, true));
            }

            foreach (var (session, unchoke) in changes)
                session.AmChoking = !unchoke; // marca já, para a próxima volta não repetir
        }

        foreach (var (session, unchoke) in changes)
            session.SendChokeState(unchoke);
    }

    private void OnSessionEnded(PeerSession session, bool retry)
    {
        lock (_gate)
        {
            _sessions.Remove(session);
            _active.Remove(session.EndPoint);
            if (session == _optimistic)
                _optimistic = null;
            if (retry && !session.IsIncoming)
                _candidates.TryAdd(session.EndPoint, DateTimeOffset.UtcNow + _options.PeerRetryDelay);
        }
    }

    /// <summary>Confere e grava um pedaço completo. Chamado fora do lock.</summary>
    private async Task<bool> CompletePieceAsync(int piece, CancellationToken token)
    {
        ReadOnlyMemory<byte> data;
        lock (_gate)
            data = _picker!.GetPieceData(piece);

        if (!_storage.VerifyPiece(piece, data.Span))
        {
            Interlocked.Add(ref _wastedBytes, data.Length);
            lock (_gate)
                _picker!.MarkFailed(piece);
            return false;
        }

        try
        {
            await _storage.WritePieceAsync(piece, data, token).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            // Disco cheio ou sem permissão: não adianta continuar.
            _completed.TrySetException(e);
            throw;
        }

        PeerSession[] sessions;
        bool complete;
        lock (_gate)
        {
            _picker!.MarkVerified(piece);
            sessions = [.. _sessions];
            complete = _picker.IsComplete;
        }
        if (complete)
        {
            // Fecha os arquivos abertos para escrita; o upload reabre só para leitura.
            _storage.CloseFiles();
            _completed.TrySetResult();
        }

        foreach (var session in sessions)
            session.NotifyHave(piece);
        OnPieceVerified(piece);
        return true;
    }

    /// <summary>Um peer avisou a porta do nó DHT dele (mensagem PORT).</summary>
    private void OnDhtPort(IPAddress address, ushort port) => _dht?.AddNode(new IPEndPoint(address, port));

    /// <summary>Gancho para quem espera pedaços (streaming).</summary>
    partial void OnPieceVerified(int piece);

    private static IPEndPoint Normalize(IPEndPoint endPoint)
        => endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;

    public ValueTask DisposeAsync()
    {
        _storage.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>IProgress síncrono: o Progress&lt;T&gt; do .NET posta no contexto e chegaria atrasado.</summary>
    private sealed class Progress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
