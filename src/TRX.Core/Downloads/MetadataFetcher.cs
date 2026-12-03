using System.Net;
using System.Security.Cryptography;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// Busca o dicionário <c>info</c> de um torrent direto dos peers (BEP 9), para links magnet.
/// Tenta vários peers ao mesmo tempo; o primeiro que entregar metadados certos vence.
/// </summary>
public sealed class MetadataFetcher(InfoHash infoHash, byte[] peerId)
{
    /// <summary>Peers tentados ao mesmo tempo.</summary>
    public int Parallelism { get; init; } = 8;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PeerTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Quantos peers já foram tentados (para mostrar progresso).</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    private int _attempts;

    /// <summary>
    /// Consome endereços de <paramref name="peers"/> (que pode crescer enquanto roda: trackers e DHT
    /// vão adicionando) até algum peer entregar os metadados.
    /// </summary>
    public async Task<byte[]> FetchAsync(PeerQueue peers, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var winner = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = Enumerable.Range(0, Parallelism).Select(_ => WorkerAsync(peers, winner, cts.Token)).ToList();
        try
        {
            return await winner.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
    }

    private async Task WorkerAsync(PeerQueue peers, TaskCompletionSource<byte[]> winner, CancellationToken token)
    {
        while (!token.IsCancellationRequested && !winner.Task.IsCompleted)
        {
            IPEndPoint peer;
            try
            {
                peer = await peers.TakeAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            Interlocked.Increment(ref _attempts);
            try
            {
                var metadata = await FetchFromPeerAsync(peer, token).ConfigureAwait(false);
                winner.TrySetResult(metadata);
                return;
            }
            catch (Exception e) when (e is PeerProtocolException or IOException or System.Net.Sockets.SocketException
                                          or OperationCanceledException or TimeoutException)
            {
                // Esse peer não serviu: tenta o próximo.
            }
        }
    }

    /// <summary>Pede os metadados a um peer só.</summary>
    public async Task<byte[]> FetchFromPeerAsync(IPEndPoint endPoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PeerTimeout);
        var token = timeout.Token;

        await using var connection = await PeerConnection.ConnectAsync(endPoint, infoHash, peerId, ConnectTimeout, token)
            .ConfigureAwait(false);
        if (!connection.RemoteHandshake.SupportsExtensions)
            throw new PeerProtocolException("O peer não fala o protocolo de extensões.");
        await connection.SendAsync(ExtensionProtocol.CreateHandshake(null, null), token).ConfigureAwait(false);

        byte[]? buffer = null;
        bool[]? received = null;
        var missing = 0;
        while (true)
        {
            var message = await connection.ReceiveAsync(token).ConfigureAwait(false)
                          ?? throw new IOException("O peer fechou a conexão.");
            if (message is not ExtendedMessage extended)
                continue;

            if (extended.ExtendedId == ExtensionProtocol.HandshakeId)
            {
                if (buffer is not null)
                    continue;
                var handshake = ExtensionProtocol.ParseHandshake(extended.Payload);
                if (handshake.UtMetadataId is not { } remoteId || handshake.MetadataSize is not { } size)
                    throw new PeerProtocolException("O peer não oferece os metadados.");
                buffer = new byte[size];
                var blocks = ExtensionProtocol.BlockCount(size);
                received = new bool[blocks];
                missing = blocks;
                for (var piece = 0; piece < blocks; piece++)
                    await connection.SendAsync(ExtensionProtocol.CreateMetadataRequest(remoteId, piece), token).ConfigureAwait(false);
                continue;
            }

            if (extended.ExtendedId != ExtensionProtocol.LocalUtMetadataId || buffer is null || received is null)
                continue;

            var metadata = ExtensionProtocol.ParseMetadata(extended.Payload);
            if (metadata.Type == MetadataMessageType.Reject)
                throw new PeerProtocolException("O peer recusou enviar os metadados.");
            if (metadata.Type != MetadataMessageType.Data || metadata.Piece >= received.Length || received[metadata.Piece])
                continue;

            var offset = metadata.Piece * ExtensionProtocol.MetadataBlockSize;
            var expected = Math.Min(ExtensionProtocol.MetadataBlockSize, buffer.Length - offset);
            if (metadata.Data.Length != expected)
                throw new PeerProtocolException("Bloco de metadados com tamanho errado.");
            metadata.Data.Span.CopyTo(buffer.AsSpan(offset));
            received[metadata.Piece] = true;
            if (--missing > 0)
                continue;

            if (!SHA1.HashData(buffer).AsSpan().SequenceEqual(infoHash.Span))
                throw new PeerProtocolException("Os metadados do peer não batem com o info hash.");
            return buffer;
        }
    }
}

/// <summary>Fila de endereços sem repetição, alimentada por trackers, DHT e o próprio link.</summary>
public sealed class PeerQueue
{
    private readonly HashSet<IPEndPoint> _seen = [];
    private readonly Queue<IPEndPoint> _queue = new();
    private readonly SemaphoreSlim _available = new(0);
    private readonly object _gate = new();

    public int Count { get { lock (_gate) return _seen.Count; } }

    /// <summary>Todos os endereços que já passaram pela fila.</summary>
    public List<IPEndPoint> Snapshot() { lock (_gate) return [.. _seen]; }

    public void Add(IEnumerable<IPEndPoint> peers)
    {
        foreach (var peer in peers)
        {
            var normalized = peer.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(peer.Address.MapToIPv4(), peer.Port) : peer;
            lock (_gate)
            {
                if (!_seen.Add(normalized))
                    continue;
                _queue.Enqueue(normalized);
            }
            _available.Release();
        }
    }

    public async Task<IPEndPoint> TakeAsync(CancellationToken cancellationToken)
    {
        await _available.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
            return _queue.Dequeue();
    }
}
