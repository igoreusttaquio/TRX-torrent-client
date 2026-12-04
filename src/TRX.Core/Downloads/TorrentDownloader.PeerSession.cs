using System.Diagnostics;
using System.Net;
using TRX.Core.Peers;

namespace TRX.Core.Downloads;

public sealed partial class TorrentDownloader
{
    /// <summary>A conversa com um peer, do handshake até a desconexão: baixa e envia blocos.</summary>
    private sealed class PeerSession(TorrentDownloader owner, IPEndPoint endPoint, IncomingPeer? incoming)
    {
        private const int MaxHashFailures = 3;
        private const int MaxRequestLength = 128 * 1024;

        private readonly HashSet<BlockRequest> _pending = [];
        private readonly LinkedList<RequestMessage> _uploads = [];
        private readonly SemaphoreSlim _uploadSignal = new(0);
        private PeerConnection? _connection;
        private Bitfield _peerHas = new(owner._torrent.PieceCount);
        private bool _peerHasRegistered;
        private bool _choked = true;
        private bool _interested;
        private int _hashFailures;
        private long _receivedSinceReview;
        private long _sentSinceReview;
        private long _receivedTotal;
        private byte? _remoteUtMetadata;
        private string? _clientName;
        private long _sentTotal;
        private long _lastSendTicks = Stopwatch.GetTimestamp();
        private CancellationToken _token;

        public IPEndPoint EndPoint { get; } = endPoint;
        public bool IsIncoming => incoming is not null;
        public Task Completion { get; private set; } = Task.CompletedTask;
        public bool IsReady => _connection is not null;
        public byte[]? RemotePeerId => _connection?.RemoteHandshake.PeerId ?? incoming?.RemoteHandshake.PeerId;

        /// <summary>O peer quer nossos dados.</summary>
        public bool PeerInterested { get; private set; }

        /// <summary>Não estamos enviando dados a ele. Alterado só sob o lock do dono.</summary>
        public bool AmChoking { get; set; } = true;

        /// <summary>O peer tem o torrent inteiro.</summary>
        public bool IsSeed => _peerHas.AllSet;

        /// <summary>Foto para a interface, ou null antes do handshake.</summary>
        public PeerInfo? Snapshot()
        {
            if (_connection is not { } connection)
                return null;
            return new PeerInfo(
                EndPoint,
                _clientName ?? PeerClient.Describe(connection.RemoteHandshake.PeerId),
                IsIncoming,
                (double)_peerHas.CountSet / Math.Max(1, _peerHas.Length),
                Interlocked.Read(ref _receivedTotal),
                Interlocked.Read(ref _sentTotal),
                _choked,
                AmChoking,
                PeerInterested);
        }

        public long TakeReceivedSinceReview() => Interlocked.Exchange(ref _receivedSinceReview, 0);
        public long TakeSentSinceReview() => Interlocked.Exchange(ref _sentSinceReview, 0);

        public void Start(CancellationToken token)
        {
            _token = token;
            Completion = Task.Run(RunAsync, CancellationToken.None);
        }

        public void NotifyHave(int piece)
        {
            if (_connection is { } connection)
                _ = SafeSendAsync(connection, new HaveMessage(piece));
        }

        public void SendChokeState(bool unchoke)
        {
            if (_connection is not { } connection)
                return;
            if (!unchoke)
                ClearUploads();
            _ = SafeSendAsync(connection, unchoke ? PeerMessage.Unchoke : PeerMessage.Choke);
        }

        private async Task SendAsync(PeerConnection connection, PeerMessage message)
        {
            await connection.SendAsync(message, _token).ConfigureAwait(false);
            Volatile.Write(ref _lastSendTicks, Stopwatch.GetTimestamp());
        }

        private async Task SafeSendAsync(PeerConnection connection, PeerMessage message)
        {
            try
            {
                await SendAsync(connection, message).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        private async Task RunAsync()
        {
            var retry = true;
            Task uploadLoop = Task.CompletedTask;
            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_token);
            try
            {
                await using var connection = incoming is not null
                    ? await PeerConnection.AcceptAsync(incoming, owner._peerId, _token).ConfigureAwait(false)
                    : await PeerConnection.ConnectAsync(
                        EndPoint, owner._torrent.InfoHash, owner._peerId, owner._options.ConnectTimeout, _token)
                        .ConfigureAwait(false);
                _connection = connection;

                Bitfield have;
                lock (owner._gate)
                    have = owner._picker!.Have.Clone();
                if (have.CountSet > 0)
                    await SendAsync(connection, new BitfieldMessage(have.ToBytes())).ConfigureAwait(false);
                if (connection.RemoteHandshake.SupportsExtensions)
                {
                    var info = owner._torrent.InfoBytes.Length;
                    await SendAsync(connection, ExtensionProtocol.CreateHandshake(
                        info > 0 ? info : null, owner.AnnouncedPort)).ConfigureAwait(false);
                }

                uploadLoop = UploadLoopAsync(connection, sessionCts.Token);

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

                    if (!await HandleAsync(connection, message, first).ConfigureAwait(false))
                    {
                        retry = false;
                        break;
                    }
                    // Extensões e PORT podem vir antes do bitfield sem quebrar a regra do "primeiro".
                    if (message is not (ExtendedMessage or PortMessage or KeepAliveMessage))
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
                await sessionCts.CancelAsync().ConfigureAwait(false);
                await uploadLoop.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
                _connection = null;
                lock (owner._gate)
                {
                    foreach (var request in _pending)
                        owner._picker?.Release(request);
                    _pending.Clear();
                    if (_peerHasRegistered)
                        owner._picker?.RemovePeer(_peerHas);
                }
                incoming?.Client.Dispose();
                owner.OnSessionEnded(this, retry && !_token.IsCancellationRequested);
            }
        }

        /// <summary>Handshake de extensões e pedidos de metadados (BEP 9): entrega o info a quem pede.</summary>
        private async Task HandleExtendedAsync(PeerConnection connection, ExtendedMessage extended)
        {
            if (extended.ExtendedId == ExtensionProtocol.HandshakeId)
            {
                var handshake = ExtensionProtocol.ParseHandshake(extended.Payload);
                _remoteUtMetadata = handshake.UtMetadataId;
                if (handshake.Client is { Length: > 0 } client)
                    _clientName = client;
                return;
            }
            if (extended.ExtendedId != ExtensionProtocol.LocalUtMetadataId || _remoteUtMetadata is not { } remoteId)
                return;

            var request = ExtensionProtocol.ParseMetadata(extended.Payload);
            if (request.Type != MetadataMessageType.Request)
                return;
            var info = owner._torrent.InfoBytes;
            var offset = request.Piece * ExtensionProtocol.MetadataBlockSize;
            if (info.Length == 0 || offset >= info.Length)
            {
                await SendAsync(connection, ExtensionProtocol.CreateMetadataReject(remoteId, request.Piece)).ConfigureAwait(false);
                return;
            }
            var block = info.Span.Slice(offset, Math.Min(ExtensionProtocol.MetadataBlockSize, info.Length - offset));
            await SendAsync(connection, ExtensionProtocol.CreateMetadataData(remoteId, request.Piece, info.Length, block))
                .ConfigureAwait(false);
        }

        /// <summary>Trata uma mensagem. Devolve false quando a conexão não serve mais (dois seeds).</summary>
        private async Task<bool> HandleAsync(PeerConnection connection, PeerMessage message, bool first)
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
                    if (BothSeeds())
                        return false;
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
                    if (BothSeeds())
                        return false;
                    await UpdateInterestAsync(connection).ConfigureAwait(false);
                    break;

                case ExtendedMessage extended:
                    await HandleExtendedAsync(connection, extended).ConfigureAwait(false);
                    break;

                case PortMessage port:
                    owner.OnDhtPort(EndPoint.Address, port.Port);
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

                case InterestedMessage:
                    PeerInterested = true;
                    break;

                case NotInterestedMessage:
                    PeerInterested = false;
                    ClearUploads();
                    break;

                case RequestMessage request:
                    EnqueueUpload(request);
                    break;

                case CancelMessage cancel:
                    lock (_uploads)
                        _uploads.Remove(new RequestMessage(cancel.PieceIndex, cancel.Begin, cancel.Length));
                    break;

                case PieceMessage piece:
                    await HandlePieceAsync(piece).ConfigureAwait(false);
                    // Com limite, espera antes de ler a próxima mensagem: o TCP segura o peer.
                    if (owner._options.Limits?.Download is { IsLimited: true } downLimit)
                        await downLimit.ConsumeAsync(piece.Block.Length, _token).ConfigureAwait(false);
                    break;
            }
            return true;
        }

        private bool BothSeeds()
        {
            lock (owner._gate)
                return owner._picker!.IsComplete && _peerHas.AllSet;
        }

        private void EnqueueUpload(RequestMessage request)
        {
            var torrent = owner._torrent;
            if ((uint)request.PieceIndex >= (uint)torrent.PieceCount || request.Begin < 0
                || request.Length is <= 0 or > MaxRequestLength
                || request.Begin + (long)request.Length > torrent.GetPieceSize(request.PieceIndex))
                throw new PeerProtocolException("Pedido de bloco fora do pedaço.");

            bool allowed;
            lock (owner._gate)
                allowed = !AmChoking && owner._picker!.Have[request.PieceIndex];
            if (!allowed)
                return; // pediu sem unchoke ou algo que não temos: ignora, como o protocolo prevê

            lock (_uploads)
            {
                if (_uploads.Count >= owner._options.MaxQueuedUploads || _uploads.Contains(request))
                    return;
                _uploads.AddLast(request);
            }
            _uploadSignal.Release();
        }

        private void ClearUploads()
        {
            lock (_uploads)
                _uploads.Clear();
        }

        /// <summary>Envia os blocos pedidos, um por vez, e mantém a conexão viva com keep-alive.</summary>
        private async Task UploadLoopAsync(PeerConnection connection, CancellationToken token)
        {
            var keepAlive = owner._options.KeepAliveInterval;
            while (!token.IsCancellationRequested)
            {
                if (!await _uploadSignal.WaitAsync(keepAlive / 3, token).ConfigureAwait(false))
                {
                    var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastSendTicks));
                    if (idle >= keepAlive)
                        await SendAsync(connection, PeerMessage.KeepAlive).ConfigureAwait(false);
                    continue;
                }

                RequestMessage? request;
                lock (_uploads)
                {
                    request = _uploads.First?.Value;
                    if (request is not null)
                        _uploads.RemoveFirst();
                }
                if (request is null || AmChoking)
                    continue; // cancelado ou levou choke enquanto esperava

                if (owner._options.Limits?.Upload is { IsLimited: true } upLimit)
                    await upLimit.ConsumeAsync(request.Length, token).ConfigureAwait(false);
                var block = new byte[request.Length];
                await owner._storage.ReadBlockAsync(request.PieceIndex, request.Begin, block, token).ConfigureAwait(false);
                await SendAsync(connection, new PieceMessage(request.PieceIndex, request.Begin, block)).ConfigureAwait(false);
                Interlocked.Add(ref owner._bytesSent, block.Length);
                Interlocked.Add(ref _sentSinceReview, block.Length);
                Interlocked.Add(ref _sentTotal, block.Length);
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
            Interlocked.Add(ref _receivedSinceReview, piece.Block.Length);
            Interlocked.Add(ref _receivedTotal, piece.Block.Length);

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
            await SendAsync(connection, interesting ? PeerMessage.Interested : PeerMessage.NotInterested)
                .ConfigureAwait(false);
        }

        private int _seenSelection;

        private async Task FillRequestsAsync(PeerConnection connection)
        {
            // A escolha de arquivos mudou: este peer pode ter ficado (des)interessante.
            if (_seenSelection != Volatile.Read(ref owner._selectionVersion) && _peerHasRegistered)
            {
                _seenSelection = Volatile.Read(ref owner._selectionVersion);
                await UpdateInterestAsync(connection).ConfigureAwait(false);
            }
            if (_choked || !_interested)
            {
                if (_interested && _pending.Count == 0)
                    await UpdateInterestAsync(connection).ConfigureAwait(false);
                return;
            }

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
                await SendAsync(connection, new RequestMessage(block.Piece, block.Begin, block.Length)).ConfigureAwait(false);

            if (toSend.Count == 0 && _pending.Count == 0)
                await UpdateInterestAsync(connection).ConfigureAwait(false);
        }
    }
}
