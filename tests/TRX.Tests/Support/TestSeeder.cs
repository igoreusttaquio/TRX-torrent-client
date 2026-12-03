using System.Net;
using System.Net.Sockets;
using TRX.Core.Peers;
using TRX.Core.Trackers;

namespace TRX.Tests.Support;

/// <summary>Um seed mínimo em loopback, que serve os blocos de um <see cref="TestTorrent"/>.</summary>
public sealed class TestSeeder : IAsyncDisposable
{
    private readonly TestTorrent _torrent;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private int _outstanding;
    private int _maxOutstanding;
    private int _requests;

    public TestSeeder(TestTorrent torrent, bool corrupt = false, TimeSpan? delay = null)
    {
        _torrent = torrent;
        Corrupt = corrupt;
        Delay = delay ?? TimeSpan.Zero;
        _listener.Start();
        _acceptLoop = AcceptLoopAsync();
    }

    public System.Collections.Concurrent.ConcurrentQueue<RequestMessage> Log { get; } = new();

    public bool Corrupt { get; }
    public TimeSpan Delay { get; }
    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

    /// <summary>Total de pedidos de bloco recebidos.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>Maior número de pedidos em aberto ao mesmo tempo, em uma conexão.</summary>
    public int MaxOutstanding => Volatile.Read(ref _maxOutstanding);

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = ServeAsync(client);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var token = _cts.Token;
        try
        {
            await using var connection = await PeerConnection.FromStreamAsync(
                client.GetStream(), _torrent.Metainfo.InfoHash, PeerId.Generate(), token);
            var all = new Bitfield(_torrent.Metainfo.PieceCount);
            all.SetAll();
            await connection.SendAsync(new BitfieldMessage(all.ToBytes()), token);

            var queue = System.Threading.Channels.Channel.CreateUnbounded<RequestMessage>();
            var sender = Task.Run(async () =>
            {
                await foreach (var request in queue.Reader.ReadAllAsync(token))
                {
                    if (Delay > TimeSpan.Zero)
                        await Task.Delay(Delay, token);
                    var block = _torrent.Content.AsSpan(
                        (int)(request.PieceIndex * _torrent.Metainfo.PieceLength) + request.Begin, request.Length).ToArray();
                    if (Corrupt)
                        block[0] ^= 0xFF;
                    Interlocked.Decrement(ref _outstanding);
                    await connection.SendAsync(new PieceMessage(request.PieceIndex, request.Begin, block), token);
                }
            }, token);

            while (await connection.ReceiveAsync(token) is { } message)
            {
                switch (message)
                {
                    case InterestedMessage:
                        await connection.SendAsync(PeerMessage.Unchoke, token);
                        break;
                    case RequestMessage request:
                        Interlocked.Increment(ref _requests);
                        Log.Enqueue(request);
                        var now = Interlocked.Increment(ref _outstanding);
                        InterlockedMax(ref _maxOutstanding, now);
                        await queue.Writer.WriteAsync(request, token);
                        break;
                }
            }
            queue.Writer.TryComplete();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException
                                      or PeerProtocolException or SocketException)
        {
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        await _acceptLoop;
        _cts.Dispose();
    }
}
