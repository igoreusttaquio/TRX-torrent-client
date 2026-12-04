using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using TRX.Core.Torrents;

namespace TRX.Core.Peers;

/// <summary>Uma conexão recebida que já mandou o handshake e espera o nosso.</summary>
public sealed record IncomingPeer(TcpClient Client, Handshake RemoteHandshake, IPEndPoint RemoteEndPoint);

/// <summary>
/// Escuta conexões de outros peers numa porta só, para todos os torrents. Lê o
/// handshake de quem chega e entrega a conexão ao torrent com aquele info hash.
/// </summary>
public sealed class PeerListener : IAsyncDisposable
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<InfoHash, Func<IncomingPeer, Task>> _handlers = new();
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Task _acceptLoop = Task.CompletedTask;

    /// <summary>A porta em uso, depois de <see cref="Start"/>.</summary>
    public int Port { get; private set; }

    /// <summary>
    /// A porta que os outros devem usar, se o roteador abriu outra (UPnP). Vai nos anúncios a
    /// trackers e ao DHT; null quando é a mesma de <see cref="Port"/>.
    /// </summary>
    public int? ExternalPort { get; set; }

    /// <summary>
    /// Começa a escutar na primeira porta livre a partir de <paramref name="preferredPort"/>
    /// (tenta 10 portas; depois aceita qualquer uma que o sistema der).
    /// </summary>
    public void Start(int preferredPort = 6881, bool loopbackOnly = false)
    {
        for (var attempt = 0; attempt <= 10; attempt++)
        {
            var port = attempt < 10 ? preferredPort + attempt : 0;
            var listener = loopbackOnly ? new TcpListener(IPAddress.Loopback, port) : TcpListener.Create(port);
            try
            {
                listener.Start();
            }
            catch (SocketException) when (attempt < 10)
            {
                continue; // porta ocupada
            }
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync(listener, _cts.Token);
            return;
        }
    }

    public void Register(InfoHash infoHash, Func<IncomingPeer, Task> handler) => _handlers[infoHash] = handler;

    public void Unregister(InfoHash infoHash) => _handlers.TryRemove(infoHash, out _);

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = HandleAsync(client, token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        var handedOver = false;
        try
        {
            client.NoDelay = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(HandshakeTimeout);

            var buffer = new byte[Handshake.Length];
            await client.GetStream().ReadExactlyAsync(buffer, timeout.Token).ConfigureAwait(false);
            var remote = Handshake.Parse(buffer);

            if (!_handlers.TryGetValue(remote.InfoHash, out var handler))
                return; // torrent que não temos
            handedOver = true;
            await handler(new IncomingPeer(client, remote, (IPEndPoint)client.Client.RemoteEndPoint!)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or PeerProtocolException
                                      or SocketException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!handedOver)
                client.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        await _acceptLoop.ConfigureAwait(false);
        _cts.Dispose();
    }
}
