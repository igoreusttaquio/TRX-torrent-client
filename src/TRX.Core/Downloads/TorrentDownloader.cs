using System.Net;
using TRX.Core.Peers;
using TRX.Core.Storage;
using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Core.Downloads;

/// <summary>
/// Baixa um torrent: pede peers aos trackers, conecta, pede blocos, confere o
/// SHA-1 de cada pedaço e grava no disco. Por enquanto só baixa; o upload entra na fase 4.
/// </summary>
public sealed class TorrentDownloader : IAsyncDisposable
{
    private static readonly TimeSpan ConnectLoopInterval = TimeSpan.FromMilliseconds(500);

    private readonly TorrentMetainfo _torrent;
    private readonly DownloadOptions _options;
    private readonly HttpTrackerClient? _tracker;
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
    private int _piecesChecked;
    private string? _lastTrackerError;

    public TorrentDownloader(TorrentMetainfo torrent, string downloadDirectory, DownloadOptions? options = null,
        HttpClient? httpClient = null)
    {
        _torrent = torrent;
        _options = options ?? new DownloadOptions();
        _storage = new TorrentStorage(torrent, downloadDirectory);
        if (_options.UseTrackers)
            _tracker = new HttpTrackerClient(httpClient ?? throw new ArgumentNullException(nameof(httpClient),
                "Com trackers ligados é preciso um HttpClient."));
    }

    public TorrentMetainfo Torrent => _torrent;
    public string DownloadDirectory => _storage.DownloadDirectory;

    /// <summary>Peers conhecidos por outro meio (testes, DHT no futuro).</summary>
    public void AddPeers(IEnumerable<IPEndPoint> peers)
    {
        lock (_gate)
        {
            foreach (var peer in peers)
                _candidates.TryAdd(Normalize(peer), DateTimeOffset.MinValue);
        }
    }

    public DownloadStatus GetStatus()
    {
        lock (_gate)
        {
            var have = _picker?.Have;
            long verified = 0;
            if (have is not null)
                for (var i = 0; i < have.Length; i++)
                    if (have[i])
                        verified += _torrent.GetPieceSize(i);

            return new DownloadStatus(
                _state,
                have?.CountSet ?? 0,
                _torrent.PieceCount,
                verified,
                _torrent.TotalLength,
                Interlocked.Read(ref _bytesReceived),
                _sessions.Count(s => s.IsReady),
                _candidates.Count + _active.Count,
                _lastTrackerError,
                (double)Volatile.Read(ref _piecesChecked) / Math.Max(1, _torrent.PieceCount));
        }
    }

    /// <summary>IProgress síncrono: o Progress&lt;T&gt; do .NET posta no contexto e chegaria atrasado.</summary>
    private sealed class Progress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    /// <summary>Roda até o download terminar ou o token ser cancelado.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = runCts.Token;
        var background = new List<Task>();
        try
        {
            _storage.CreateFiles();
            var checkProgress = new Progress(count => Volatile.Write(ref _piecesChecked, count));
            var have = await _storage.CheckExistingAsync(checkProgress, token).ConfigureAwait(false);
            lock (_gate)
            {
                _picker = new PiecePicker(_torrent, have);
                _state = have.AllSet ? DownloadState.Completed : DownloadState.Downloading;
            }
            if (have.AllSet)
                return;

            if (_tracker is not null)
                background.Add(TrackerLoopAsync(token));
            background.Add(ConnectLoopAsync(token));

            await _completed.Task.WaitAsync(token).ConfigureAwait(false);
            lock (_gate)
                _state = DownloadState.Completed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
                _state = DownloadState.Stopped;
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

    private async Task TrackerLoopAsync(CancellationToken token)
    {
        var urls = _torrent.Trackers.SelectMany(tier => tier)
            .Where(u => u.Scheme is "http" or "https")
            .ToList();
        if (urls.Count == 0)
        {
            lock (_gate)
                _lastTrackerError = "O torrent não tem tracker HTTP (UDP e DHT entram depois).";
            return;
        }

        var trackerEvent = TrackerEvent.Started;
        var attempt = 0;
        while (!token.IsCancellationRequested)
        {
            var url = urls[attempt++ % urls.Count];
            TimeSpan wait;
            try
            {
                var response = await _tracker!.AnnounceAsync(url, CreateRequest(trackerEvent), token).ConfigureAwait(false);
                trackerEvent = TrackerEvent.None;
                AddPeers(response.Peers);
                lock (_gate)
                    _lastTrackerError = null;

                // Com poucos peers, pergunta de novo mais cedo (respeitando o mínimo do tracker)
                // e passa para o próximo tracker da lista. Senão fica no que funcionou.
                var few = GetStatus().KnownPeers < 5;
                wait = few ? response.MinInterval ?? TimeSpan.FromMinutes(1) : response.Interval;
                if (!few)
                    attempt--;
            }
            catch (TrackerException e)
            {
                lock (_gate)
                    _lastTrackerError = e.Message;
                wait = TimeSpan.FromSeconds(attempt % urls.Count == 0 ? 30 : 2);
            }
            await Task.Delay(wait, token).ConfigureAwait(false);
        }
    }

    private TrackerAnnounceRequest CreateRequest(TrackerEvent trackerEvent)
    {
        var status = GetStatus();
        return new TrackerAnnounceRequest(
            _torrent.InfoHash, _peerId, _options.Port,
            Uploaded: 0,
            Downloaded: status.BytesVerified,
            Left: status.TotalBytes - status.BytesVerified,
            trackerEvent,
            NumWant: 80);
    }

    private async Task AnnounceFinalAsync()
    {
        if (_tracker is null || _state is DownloadState.Checking)
            return;
        var url = _torrent.Trackers.SelectMany(t => t).FirstOrDefault(u => u.Scheme is "http" or "https");
        if (url is null)
            return;
        var trackerEvent = _state == DownloadState.Completed ? TrackerEvent.Completed : TrackerEvent.Stopped;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _tracker.AnnounceAsync(url, CreateRequest(trackerEvent), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TrackerException or OperationCanceledException)
        {
            // Melhor esforço: o tracker esquece o peer sozinho.
        }
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow;
                var free = _options.MaxPeers - _active.Count;
                var ready = _candidates.Where(c => c.Value <= now).Select(c => c.Key).Take(Math.Max(0, free)).ToList();
                foreach (var endPoint in ready)
                {
                    _candidates.Remove(endPoint);
                    _active.Add(endPoint);
                    var session = new PeerSession(this, endPoint);
                    _sessions.Add(session);
                    session.Start(token);
                }
            }
            await Task.Delay(ConnectLoopInterval, token).ConfigureAwait(false);
        }
    }

    private void OnSessionEnded(PeerSession session, bool retry)
    {
        lock (_gate)
        {
            _sessions.Remove(session);
            _active.Remove(session.EndPoint);
            if (retry)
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
        lock (_gate)
        {
            _picker!.MarkVerified(piece);
            sessions = [.. _sessions];
            if (_picker.IsComplete)
                _completed.TrySetResult();
        }

        foreach (var session in sessions)
            session.NotifyHave(piece);
        return true;
    }

    private static IPEndPoint Normalize(IPEndPoint endPoint)
        => endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;

    public async ValueTask DisposeAsync()
    {
        _storage.Dispose();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>A conversa com um peer, do handshake até a desconexão.</summary>
    private sealed class PeerSession(TorrentDownloader owner, IPEndPoint endPoint)
    {
        private const int MaxHashFailures = 3;

        private readonly HashSet<BlockRequest> _pending = [];
        private PeerConnection? _connection;
        private Bitfield _peerHas = new(owner._torrent.PieceCount);
        private bool _peerHasRegistered;
        private bool _choked = true;
        private bool _interested;
        private int _hashFailures;
        private CancellationToken _token;

        public IPEndPoint EndPoint { get; } = endPoint;
        public Task Completion { get; private set; } = Task.CompletedTask;
        public bool IsReady => _connection is not null;

        public void Start(CancellationToken token)
        {
            _token = token;
            Completion = Task.Run(RunAsync, CancellationToken.None);
        }

        public void NotifyHave(int piece)
        {
            var connection = _connection;
            if (connection is null)
                return;
            _ = SafeSendAsync(connection, new HaveMessage(piece));
        }

        private async Task SafeSendAsync(PeerConnection connection, PeerMessage message)
        {
            try
            {
                await connection.SendAsync(message, _token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        private async Task RunAsync()
        {
            var retry = true;
            try
            {
                await using var connection = await PeerConnection.ConnectAsync(
                    EndPoint, owner._torrent.InfoHash, owner._peerId, owner._options.ConnectTimeout, _token)
                    .ConfigureAwait(false);
                _connection = connection;

                Bitfield have;
                lock (owner._gate)
                    have = owner._picker!.Have;
                if (have.CountSet > 0)
                    await connection.SendAsync(new BitfieldMessage(have.ToBytes()), _token).ConfigureAwait(false);

                var first = true;
                while (!_token.IsCancellationRequested)
                {
                    var timeout = _pending.Count > 0 ? owner._options.SnubTimeout : owner._options.IdleTimeout;
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(_token);
                    readCts.CancelAfter(timeout);

                    PeerMessage? message;
                    try
                    {
                        message = await connection.ReceiveAsync(readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!_token.IsCancellationRequested)
                    {
                        break; // peer parado: libera os pedidos para outros
                    }
                    if (message is null)
                        break;

                    await HandleAsync(connection, message, first).ConfigureAwait(false);
                    first = false;
                    if (_hashFailures >= MaxHashFailures)
                    {
                        retry = false;
                        break;
                    }
                    await FillRequestsAsync(connection).ConfigureAwait(false);
                }
            }
            catch (PeerProtocolException)
            {
                retry = false;
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException
                                          or OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                _connection = null;
                lock (owner._gate)
                {
                    foreach (var request in _pending)
                        owner._picker?.Release(request);
                    _pending.Clear();
                    if (_peerHasRegistered)
                        owner._picker?.RemovePeer(_peerHas);
                }
                owner.OnSessionEnded(this, retry && !_token.IsCancellationRequested);
            }
        }

        private async Task HandleAsync(PeerConnection connection, PeerMessage message, bool first)
        {
            switch (message)
            {
                case BitfieldMessage bitfield:
                    if (!first)
                        throw new PeerProtocolException("Bitfield fora da primeira mensagem.");
                    _peerHas = Bitfield.FromBytes(bitfield.Bytes, owner._torrent.PieceCount);
                    lock (owner._gate)
                    {
                        owner._picker!.AddPeer(_peerHas);
                        _peerHasRegistered = true;
                    }
                    await UpdateInterestAsync(connection).ConfigureAwait(false);
                    break;

                case HaveMessage have:
                    if ((uint)have.PieceIndex >= (uint)owner._torrent.PieceCount)
                        throw new PeerProtocolException("Have com pedaço inexistente.");
                    if (!_peerHas[have.PieceIndex])
                    {
                        lock (owner._gate)
                        {
                            _peerHas[have.PieceIndex] = true;
                            if (_peerHasRegistered)
                                owner._picker!.AddHave(have.PieceIndex);
                            else
                            {
                                owner._picker!.AddPeer(_peerHas);
                                _peerHasRegistered = true;
                            }
                        }
                    }
                    await UpdateInterestAsync(connection).ConfigureAwait(false);
                    break;

                case ChokeMessage:
                    _choked = true;
                    lock (owner._gate)
                    {
                        foreach (var request in _pending)
                            owner._picker!.Release(request);
                    }
                    _pending.Clear();
                    break;

                case UnchokeMessage:
                    _choked = false;
                    break;

                case PieceMessage piece:
                    await HandlePieceAsync(piece).ConfigureAwait(false);
                    break;

                // Request, Interested e afins: o upload entra na fase 4.
            }
        }

        private async Task HandlePieceAsync(PieceMessage piece)
        {
            var request = new BlockRequest(piece.PieceIndex, piece.Begin, piece.Block.Length);
            BlockResult result;
            lock (owner._gate)
            {
                if (!_pending.Remove(request))
                    return; // bloco que não pedimos (ou cancelado)
                owner._picker!.Release(request);
                result = owner._picker.ReceiveBlock(piece.PieceIndex, piece.Begin, piece.Block.Span);
            }

            if (result == BlockResult.Ignored)
                return;
            Interlocked.Add(ref owner._bytesReceived, piece.Block.Length);

            if (result == BlockResult.PieceComplete
                && !await owner.CompletePieceAsync(piece.PieceIndex, _token).ConfigureAwait(false))
                _hashFailures++;
        }

        private async Task UpdateInterestAsync(PeerConnection connection)
        {
            bool interesting;
            lock (owner._gate)
                interesting = owner._picker!.IsInteresting(_peerHas);
            if (interesting == _interested)
                return;
            _interested = interesting;
            await connection.SendAsync(interesting ? PeerMessage.Interested : PeerMessage.NotInterested, _token)
                .ConfigureAwait(false);
        }

        private async Task FillRequestsAsync(PeerConnection connection)
        {
            if (_choked || !_interested)
                return;

            var toSend = new List<BlockRequest>();
            lock (owner._gate)
            {
                while (_pending.Count < owner._options.MaxPendingRequests
                       && owner._picker!.Pick(_peerHas, _pending) is { } block)
                {
                    _pending.Add(block);
                    toSend.Add(block);
                }
            }

            foreach (var block in toSend)
                await connection.SendAsync(new RequestMessage(block.Piece, block.Begin, block.Length), _token)
                    .ConfigureAwait(false);

            if (toSend.Count == 0 && _pending.Count == 0)
                await UpdateInterestAsync(connection).ConfigureAwait(false);
        }
    }
}
