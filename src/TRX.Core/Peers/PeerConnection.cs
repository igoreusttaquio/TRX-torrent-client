using System.Net;
using System.Net.Sockets;
using TRX.Core.Torrents;

namespace TRX.Core.Peers;

/// <summary>
/// Uma conexão com um peer depois do handshake. Leitura em um laço só;
/// envios podem vir de várias tarefas, são serializados por dentro.
/// </summary>
public sealed class PeerConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly IDisposable? _owner;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private PeerConnection(Stream stream, IDisposable? owner, Handshake remote, EndPoint? endPoint)
    {
        _stream = stream;
        _owner = owner;
        RemoteHandshake = remote;
        RemoteEndPoint = endPoint;
    }

    public Handshake RemoteHandshake { get; }
    public EndPoint? RemoteEndPoint { get; }

    /// <summary>Abre TCP com o peer e faz o handshake, desistindo depois de <paramref name="timeout"/>.</summary>
    public static async Task<PeerConnection> ConnectAsync(
        IPEndPoint endPoint, InfoHash infoHash, byte[] peerId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        var client = new TcpClient(endPoint.AddressFamily) { NoDelay = true };
        try
        {
            await client.ConnectAsync(endPoint, timeoutSource.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            var remote = await HandshakeAsync(stream, infoHash, peerId, timeoutSource.Token).ConfigureAwait(false);
            return new PeerConnection(stream, client, remote, endPoint);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Faz o handshake sobre um fluxo já aberto (conexões recebidas e testes).</summary>
    public static async Task<PeerConnection> FromStreamAsync(
        Stream stream, InfoHash infoHash, byte[] peerId, CancellationToken cancellationToken)
    {
        var remote = await HandshakeAsync(stream, infoHash, peerId, cancellationToken).ConfigureAwait(false);
        return new PeerConnection(stream, stream, remote, null);
    }

    /// <summary>
    /// Responde a uma conexão recebida pelo <see cref="PeerListener"/>, que já leu o handshake do outro lado.
    /// </summary>
    public static async Task<PeerConnection> AcceptAsync(IncomingPeer incoming, byte[] peerId, CancellationToken cancellationToken)
    {
        if (incoming.RemoteHandshake.PeerId.AsSpan().SequenceEqual(peerId))
            throw new PeerProtocolException("Conexão consigo mesmo.");

        var stream = incoming.Client.GetStream();
        var ours = new Handshake(incoming.RemoteHandshake.InfoHash, peerId);
        await stream.WriteAsync(ours.ToBytes(), cancellationToken).ConfigureAwait(false);
        return new PeerConnection(stream, incoming.Client, incoming.RemoteHandshake, incoming.RemoteEndPoint);
    }

    private static async Task<Handshake> HandshakeAsync(
        Stream stream, InfoHash infoHash, byte[] peerId, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(new Handshake(infoHash, peerId).ToBytes(), cancellationToken).ConfigureAwait(false);

        var buffer = new byte[Handshake.Length];
        await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        var remote = Handshake.Parse(buffer);

        if (remote.InfoHash != infoHash)
            throw new PeerProtocolException("O peer respondeu com outro info hash.");
        if (remote.PeerId.AsSpan().SequenceEqual(peerId))
            throw new PeerProtocolException("Conexão consigo mesmo.");
        return remote;
    }

    public async Task SendAsync(PeerMessage message, CancellationToken cancellationToken)
    {
        var bytes = PeerMessageCodec.Encode(message);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Próxima mensagem do peer, ou null quando ele fechou a conexão.</summary>
    public Task<PeerMessage?> ReceiveAsync(CancellationToken cancellationToken)
        => PeerMessageCodec.ReadAsync(_stream, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        _owner?.Dispose();
        _sendLock.Dispose();
    }
}
