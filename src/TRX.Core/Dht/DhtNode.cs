using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TRX.Core.Bencode;
using TRX.Core.Torrents;

namespace TRX.Core.Dht;

/// <summary>
/// Um nó do DHT do BitTorrent (BEP 5, IPv4): acha peers de um torrent sem tracker e
/// responde às consultas dos outros nós (ping, find_node, get_peers, announce_peer).
/// </summary>
public sealed class DhtNode : IAsyncDisposable
{
    /// <summary>Nós públicos conhecidos para entrar na rede.</summary>
    public static readonly IReadOnlyList<DnsEndPoint> DefaultBootstrap =
    [
        new("router.bittorrent.com", 6881),
        new("dht.transmissionbt.com", 6881),
        new("router.utorrent.com", 6881),
        new("dht.libtorrent.org", 25401),
    ];

    private const int Alpha = 8;
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PeerLifetime = TimeSpan.FromMinutes(30);
    private static readonly byte[] Version = "TX01"u8.ToArray();

    private readonly Socket _socket;
    private readonly RoutingTable _table;
    private readonly ConcurrentDictionary<ushort, Pending> _pending = new();
    private readonly ConcurrentDictionary<InfoHash, ConcurrentDictionary<IPEndPoint, DateTimeOffset>> _peers = new();
    private readonly IReadOnlyList<EndPoint> _bootstrap;
    private readonly string? _stateFile;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _secretGate = new();
    private byte[] _secret = RandomNumberGenerator.GetBytes(16);
    private byte[] _previousSecret = RandomNumberGenerator.GetBytes(16);
    private DateTimeOffset _secretRotated = DateTimeOffset.UtcNow;
    private int _transaction = Random.Shared.Next(ushort.MaxValue);
    private Task _receive = Task.CompletedTask;
    private Task _maintenance = Task.CompletedTask;

    private sealed record Pending(TaskCompletionSource<BDictionary?> Completion, IPEndPoint EndPoint);

    /// <param name="port">Porta UDP (a mesma do TCP, por convenção). Se ocupada, usa uma livre.</param>
    /// <param name="bootstrap">Nós para entrar na rede; null usa <see cref="DefaultBootstrap"/>.</param>
    /// <param name="stateFile">Onde guardar o id e os nós conhecidos entre uma execução e outra.</param>
    public DhtNode(int port = 6881, IEnumerable<EndPoint>? bootstrap = null, string? stateFile = null, bool loopbackOnly = false)
    {
        _stateFile = stateFile;
        _bootstrap = bootstrap?.ToList() ?? [.. DefaultBootstrap];
        var (id, saved) = LoadState(stateFile);
        _table = new RoutingTable(id);
        _savedNodes = saved;

        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (OperatingSystem.IsWindows())
        {
            // No Windows, um ICMP "porta fechada" faz o próximo ReceiveFrom falhar; desliga isso.
            const int SioUdpConnReset = unchecked((int)0x9800000C);
            _socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        }
        var address = loopbackOnly ? IPAddress.Loopback : IPAddress.Any;
        try
        {
            _socket.Bind(new IPEndPoint(address, port));
        }
        catch (SocketException)
        {
            _socket.Bind(new IPEndPoint(address, 0));
        }
        Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
    }

    private readonly List<(NodeId Id, IPEndPoint EndPoint)> _savedNodes;

    public NodeId Id => _table.Self;
    public int Port { get; }

    /// <summary>Nós na tabela de roteamento (para a barra de status).</summary>
    public int NodeCount => _table.Count;

    public void Start()
    {
        _receive = Task.Run(ReceiveLoopAsync);
        _maintenance = Task.Run(MaintenanceLoopAsync);
    }

    /// <summary>Um peer avisou que tem um nó DHT neste endereço: pergunta quem ele é.</summary>
    public void AddNode(IPEndPoint endPoint)
    {
        if (endPoint.Port == 0 || _cts.IsCancellationRequested)
            return;
        _ = QueryAsync(endPoint, "ping", new BDictionary(), _cts.Token);
    }

    /// <summary>
    /// Procura peers do torrent na rede. Com <paramref name="announcePort"/>, também avisa os nós
    /// mais próximos de que este computador tem o torrent nessa porta.
    /// </summary>
    public async Task<IReadOnlyList<IPEndPoint>> FindPeersAsync(InfoHash infoHash, int? announcePort, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(30));
        var token = linked.Token;
        var target = new NodeId(infoHash.Span);
        var found = new HashSet<IPEndPoint>();
        var tokens = new ConcurrentDictionary<IPEndPoint, (NodeId Id, byte[] Token)>();

        if (_table.Count < RoutingTable.BucketSize)
            await BootstrapAsync(token).ConfigureAwait(false);

        await LookupAsync(target, "get_peers", new BDictionary { ["info_hash"] = new BString(infoHash.Span) },
            (from, response) =>
            {
                if (response.Get<BString>("token") is { } t && response.Get<BString>("id") is { Length: NodeId.Length } id)
                    tokens[from] = (new NodeId(id.Span), t.Span.ToArray());
                if (response.Get<BList>("values") is { } values)
                    lock (found)
                        foreach (var value in values.OfType<BString>().Where(v => v.Length == Compact.PeerLength))
                            found.Add(Compact.DecodePeer(value.Span));
            }, token).ConfigureAwait(false);

        if (announcePort is { } port && !token.IsCancellationRequested)
        {
            var closest = tokens.OrderBy(t => t.Value.Id, Comparer<NodeId>.Create((a, b) => NodeId.CompareDistance(a, b, target)))
                .Take(RoutingTable.BucketSize);
            await Task.WhenAll(closest.Select(entry => QueryAsync(entry.Key, "announce_peer", new BDictionary
            {
                ["info_hash"] = new BString(infoHash.Span),
                ["port"] = new BInteger(port),
                ["token"] = new BString(entry.Value.Token),
                ["implied_port"] = new BInteger(0),
            }, token))).ConfigureAwait(false);
        }

        lock (found)
            return [.. found];
    }

    /// <summary>
    /// Busca iterativa (Kademlia): pergunta aos nós mais próximos do alvo, que respondem com nós
    /// ainda mais próximos, até não aparecer ninguém mais perto.
    /// </summary>
    private async Task LookupAsync(NodeId target, string method, BDictionary arguments,
        Action<IPEndPoint, BDictionary>? onResponse, CancellationToken token)
    {
        var candidates = new List<(NodeId Id, IPEndPoint EndPoint)>(_table.Closest(target, 16).Select(c => (c.Id, c.EndPoint)));
        var queried = new HashSet<IPEndPoint>();
        var silent = new HashSet<IPEndPoint>();
        var comparer = Comparer<(NodeId Id, IPEndPoint EndPoint)>.Create((a, b) => NodeId.CompareDistance(a.Id, b.Id, target));
        var total = 0;

        while (!token.IsCancellationRequested && total < 300)
        {
            candidates.Sort(comparer);
            // Para quando os K mais próximos que responderam já foram todos consultados.
            // Quem não respondeu sai da janela, senão nós mortos encerram a busca cedo.
            var batch = candidates.Where(c => !silent.Contains(c.EndPoint)).Take(RoutingTable.BucketSize * 2)
                .Where(c => !queried.Contains(c.EndPoint)).Take(Alpha).ToList();
            if (batch.Count == 0)
                break;

            foreach (var node in batch)
                queried.Add(node.EndPoint);
            total += batch.Count;

            var answers = await Task.WhenAll(batch.Select(async node =>
                (node.EndPoint, Response: await QueryAsync(node.EndPoint, method, CloneWith(arguments, target, method), token)
                    .ConfigureAwait(false)))).ConfigureAwait(false);

            foreach (var (from, response) in answers)
            {
                if (response is null)
                {
                    silent.Add(from);
                    continue;
                }
                onResponse?.Invoke(from, response);
                if (response.Get<BString>("nodes") is { } nodes)
                    foreach (var node in Compact.DecodeNodes(nodes.Span))
                        if (!queried.Contains(node.EndPoint) && !candidates.Any(c => c.EndPoint.Equals(node.EndPoint)))
                            candidates.Add(node);
            }
        }
    }

    private static BDictionary CloneWith(BDictionary arguments, NodeId target, string method)
    {
        var copy = new BDictionary();
        foreach (var (key, value) in arguments)
            copy[key] = value;
        if (method == "find_node")
            copy["target"] = new BString(target.Span);
        return copy;
    }

    private async Task BootstrapAsync(CancellationToken token)
    {
        var endPoints = new List<IPEndPoint>();
        endPoints.AddRange(_savedNodes.Select(n => n.EndPoint));
        foreach (var entry in _bootstrap)
        {
            switch (entry)
            {
                case IPEndPoint ip:
                    endPoints.Add(ip);
                    break;
                case DnsEndPoint dns:
                    try
                    {
                        var addresses = await Dns.GetHostAddressesAsync(dns.Host, AddressFamily.InterNetwork, token).ConfigureAwait(false);
                        endPoints.AddRange(addresses.Select(a => new IPEndPoint(a, dns.Port)));
                    }
                    catch (SocketException)
                    {
                    }
                    break;
            }
        }

        // find_node do próprio id: os vizinhos respondem e enchem a tabela.
        await Task.WhenAll(endPoints.Distinct().Select(e => QueryAsync(e, "find_node",
            new BDictionary { ["target"] = new BString(Id.Span) }, token))).ConfigureAwait(false);
        await LookupAsync(Id, "find_node", new BDictionary(), null, token).ConfigureAwait(false);
    }

    private async Task MaintenanceLoopAsync()
    {
        var token = _cts.Token;
        try
        {
            await BootstrapAsync(token).ConfigureAwait(false);
            SaveState();
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(_table.Count < 20 ? 1 : 10), token).ConfigureAwait(false);
                if (_table.Count < 20)
                    await BootstrapAsync(token).ConfigureAwait(false);
                // Enche buckets vazios perto de nós, que são os que respondem pelo nosso pedaço da rede.
                foreach (var bucket in _table.SparseBuckets(24).Take(3))
                    await LookupAsync(Id.RandomInBucket(bucket), "find_node", new BDictionary(), null, token).ConfigureAwait(false);
                // Confere quem está quieto há tempo.
                await Task.WhenAll(_table.All().Where(c => !c.IsGood).Take(16)
                    .Select(c => QueryAsync(c.EndPoint, "ping", new BDictionary(), token))).ConfigureAwait(false);
                ExpirePeers();
                SaveState();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---------- KRPC ----------

    /// <summary>Manda uma consulta e espera a resposta ("r"), ou null se der erro ou tempo esgotado.</summary>
    private async Task<BDictionary?> QueryAsync(IPEndPoint endPoint, string method, BDictionary arguments, CancellationToken token)
    {
        var id = (ushort)Interlocked.Increment(ref _transaction);
        var pending = new Pending(new TaskCompletionSource<BDictionary?>(TaskCreationOptions.RunContinuationsAsynchronously), endPoint);
        _pending[id] = pending;
        arguments["id"] = new BString(Id.Span);
        var message = new BDictionary
        {
            ["t"] = new BString(TransactionBytes(id)),
            ["y"] = new BString("q"),
            ["q"] = new BString(method),
            ["a"] = arguments,
            ["v"] = new BString(Version),
        };
        try
        {
            await SendAsync(endPoint, message, token).ConfigureAwait(false);
            var response = await pending.Completion.Task.WaitAsync(QueryTimeout, token).ConfigureAwait(false);
            if (response is null)
                _table.Failed(endPoint);
            return response;
        }
        catch (Exception e) when (e is TimeoutException or SocketException or ObjectDisposedException)
        {
            _table.Failed(endPoint);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(IPEndPoint endPoint, BDictionary message, CancellationToken token)
    {
        var bytes = BencodeEncoder.Encode(message);
        await _socket.SendToAsync(bytes, SocketFlags.None, endPoint, token).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[2048];
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            var from = (IPEndPoint)result.RemoteEndPoint;
            try
            {
                if (BencodeDecoder.DecodeLenient(buffer.AsMemory(0, result.ReceivedBytes).ToArray(), out _) is BDictionary message)
                    await HandleAsync(from, message, token).ConfigureAwait(false);
            }
            catch (BencodeException)
            {
                // Lixo na porta: ignora.
            }
            catch (Exception e) when (e is SocketException or ArgumentException or InvalidCastException)
            {
            }
        }
    }

    private async Task HandleAsync(IPEndPoint from, BDictionary message, CancellationToken token)
    {
        var type = message.Get<BString>("y")?.Text;
        var transaction = message.Get<BString>("t");
        if (transaction is null)
            return;

        if (type is "r" or "e")
        {
            if (transaction.Length != 2)
                return;
            var id = BinaryPrimitives.ReadUInt16BigEndian(transaction.Span);
            if (!_pending.TryGetValue(id, out var pending) || !pending.EndPoint.Address.Equals(from.Address))
                return;
            var response = type == "r" ? message.Get<BDictionary>("r") : null;
            if (response?.Get<BString>("id") is { Length: NodeId.Length } nodeId)
                _table.Seen(new NodeId(nodeId.Span), from);
            pending.Completion.TrySetResult(response);
            return;
        }

        if (type != "q" || message.Get<BString>("q")?.Text is not { } method || message.Get<BDictionary>("a") is not { } args)
            return;
        if (args.Get<BString>("id") is not { Length: NodeId.Length } sender)
            return;
        _table.Seen(new NodeId(sender.Span), from);

        var reply = new BDictionary { ["id"] = new BString(Id.Span) };
        switch (method)
        {
            case "ping":
                break;
            case "find_node" when args.Get<BString>("target") is { Length: NodeId.Length } target:
                reply["nodes"] = new BString(Compact.EncodeNodes(_table.Closest(new NodeId(target.Span))));
                break;
            case "get_peers" when args.Get<BString>("info_hash") is { Length: InfoHash.Length } hash:
            {
                reply["token"] = new BString(CreateToken(from.Address));
                var infoHash = new InfoHash(hash.Span);
                var known = _peers.TryGetValue(infoHash, out var peers)
                    ? peers.Where(p => DateTimeOffset.UtcNow - p.Value < PeerLifetime).Select(p => p.Key).Take(50).ToList()
                    : [];
                if (known.Count > 0)
                    reply["values"] = new BList(known.Select(p => (BValue)new BString(Compact.EncodePeer(p))));
                else
                    reply["nodes"] = new BString(Compact.EncodeNodes(_table.Closest(new NodeId(hash.Span))));
                break;
            }
            case "announce_peer" when args.Get<BString>("info_hash") is { Length: InfoHash.Length } hash
                                      && args.Get<BString>("token") is { } peerToken:
            {
                if (!ValidToken(peerToken.Span, from.Address))
                {
                    await SendErrorAsync(from, transaction, 203, "Token inválido", token).ConfigureAwait(false);
                    return;
                }
                var implied = args.Get<BInteger>("implied_port")?.Value == 1;
                var port = implied ? from.Port : (int)(args.Get<BInteger>("port")?.Value ?? 0);
                if (port is <= 0 or > 65535)
                {
                    await SendErrorAsync(from, transaction, 203, "Porta inválida", token).ConfigureAwait(false);
                    return;
                }
                var list = _peers.GetOrAdd(new InfoHash(hash.Span), _ => new());
                if (list.Count < 500)
                    list[new IPEndPoint(from.Address, port)] = DateTimeOffset.UtcNow;
                break;
            }
            default:
                await SendErrorAsync(from, transaction, 204, "Método desconhecido", token).ConfigureAwait(false);
                return;
        }

        await SendAsync(from, new BDictionary
        {
            ["t"] = transaction,
            ["y"] = new BString("r"),
            ["r"] = reply,
            ["v"] = new BString(Version),
        }, token).ConfigureAwait(false);
    }

    private Task SendErrorAsync(IPEndPoint to, BString transaction, int code, string text, CancellationToken token)
        => SendAsync(to, new BDictionary
        {
            ["t"] = transaction,
            ["y"] = new BString("e"),
            ["e"] = new BList([new BInteger(code), new BString(text)]),
        }, token);

    private static byte[] TransactionBytes(ushort id)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, id);
        return bytes;
    }

    // ---------- Tokens de announce_peer ----------

    private byte[] CreateToken(IPAddress address)
    {
        lock (_secretGate)
        {
            RotateSecret();
            return Token(_secret, address);
        }
    }

    private bool ValidToken(ReadOnlySpan<byte> token, IPAddress address)
    {
        lock (_secretGate)
        {
            RotateSecret();
            return token.SequenceEqual(Token(_secret, address)) || token.SequenceEqual(Token(_previousSecret, address));
        }
    }

    private void RotateSecret()
    {
        if (DateTimeOffset.UtcNow - _secretRotated < TokenLifetime)
            return;
        _previousSecret = _secret;
        _secret = RandomNumberGenerator.GetBytes(16);
        _secretRotated = DateTimeOffset.UtcNow;
    }

    private static byte[] Token(byte[] secret, IPAddress address)
        => SHA1.HashData([.. secret, .. address.GetAddressBytes()])[..8];

    private void ExpirePeers()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (hash, peers) in _peers)
        {
            foreach (var (peer, seen) in peers)
                if (now - seen > PeerLifetime)
                    peers.TryRemove(peer, out _);
            if (peers.IsEmpty)
                _peers.TryRemove(hash, out _);
        }
    }

    // ---------- Estado em disco ----------

    private static (NodeId Id, List<(NodeId, IPEndPoint)> Nodes) LoadState(string? file)
    {
        try
        {
            if (file is not null && File.Exists(file)
                && BencodeDecoder.DecodeLenient(File.ReadAllBytes(file), out _) is BDictionary state
                && state.Get<BString>("id") is { Length: NodeId.Length } id)
            {
                var nodes = state.Get<BString>("nodes") is { } compact ? Compact.DecodeNodes(compact.Span) : [];
                return (new NodeId(id.Span), nodes);
            }
        }
        catch (Exception e) when (e is IOException or BencodeException or UnauthorizedAccessException)
        {
        }
        return (NodeId.Random(), []);
    }

    /// <summary>Grava o id e os nós bons, para a próxima abertura entrar na rede mais rápido.</summary>
    public void SaveState()
    {
        if (_stateFile is null)
            return;
        try
        {
            var good = _table.All().Where(c => c.IsGood).Take(300);
            var bytes = BencodeEncoder.Encode(new BDictionary
            {
                ["id"] = new BString(Id.Span),
                ["nodes"] = new BString(Compact.EncodeNodes(good)),
            });
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
            File.WriteAllBytes(_stateFile + ".tmp", bytes);
            File.Move(_stateFile + ".tmp", _stateFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts.IsCancellationRequested)
            return;
        SaveState();
        await _cts.CancelAsync().ConfigureAwait(false);
        _socket.Dispose();
        foreach (var pending in _pending.Values)
            pending.Completion.TrySetResult(null);
        await Task.WhenAll(_receive, _maintenance).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        _cts.Dispose();
    }
}
