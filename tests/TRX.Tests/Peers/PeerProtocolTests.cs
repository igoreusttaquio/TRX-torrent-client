using System.Net;
using System.Net.Sockets;
using TRX.Core.Peers;
using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Tests.Peers;

public class PeerProtocolTests
{
    private static readonly InfoHash Hash = InfoHash.FromHex("a3b4136a174e30b121a6bb6ab75b577ea7eda5f3");

    [Fact]
    public void Handshake_tem_68_bytes_e_volta_igual()
    {
        var id = PeerId.Generate();
        var bytes = new Handshake(Hash, id).ToBytes();

        Assert.Equal(68, bytes.Length);
        Assert.Equal(19, bytes[0]);
        Assert.Equal("BitTorrent protocol", System.Text.Encoding.ASCII.GetString(bytes, 1, 19));

        var parsed = Handshake.Parse(bytes);
        Assert.Equal(Hash, parsed.InfoHash);
        Assert.Equal(id, parsed.PeerId);
    }

    [Fact]
    public void Handshake_de_outro_protocolo_e_recusado()
    {
        var bytes = new Handshake(Hash, PeerId.Generate()).ToBytes();
        bytes[5] ^= 0xFF;
        Assert.Throws<PeerProtocolException>(() => Handshake.Parse(bytes));
    }

    public static TheoryData<PeerMessage> Mensagens => new()
    {
        PeerMessage.Choke,
        PeerMessage.Unchoke,
        PeerMessage.Interested,
        PeerMessage.NotInterested,
        new HaveMessage(12_601),
        new BitfieldMessage([0b1010_0000, 0xFF]),
        new RequestMessage(3, 16_384, 16_384),
        new CancelMessage(3, 0, 16_384),
        new PortMessage(6881),
    };

    [Theory]
    [MemberData(nameof(Mensagens))]
    public void Mensagens_voltam_iguais(PeerMessage message)
    {
        var encoded = PeerMessageCodec.Encode(message);
        var decoded = PeerMessageCodec.Decode(encoded[4..]);
        if (message is BitfieldMessage bitfield)
            Assert.Equal(bitfield.Bytes, Assert.IsType<BitfieldMessage>(decoded).Bytes);
        else
            Assert.Equal(message, decoded);
    }

    [Fact]
    public void Mensagem_piece_carrega_o_bloco()
    {
        byte[] block = [1, 2, 3, 4, 5];
        var encoded = PeerMessageCodec.Encode(new PieceMessage(7, 32_768, block));
        Assert.Equal(new byte[] { 0, 0, 0, 14, 7 }, encoded[..5]);

        var piece = Assert.IsType<PieceMessage>(PeerMessageCodec.Decode(encoded[4..]));
        Assert.Equal(7, piece.PieceIndex);
        Assert.Equal(32_768, piece.Begin);
        Assert.Equal(block, piece.Block.ToArray());
    }

    [Fact]
    public async Task Le_keep_alive_e_fim_da_conexao()
    {
        using var stream = new MemoryStream([0, 0, 0, 0]);
        Assert.IsType<KeepAliveMessage>(await PeerMessageCodec.ReadAsync(stream, CancellationToken.None));
        Assert.Null(await PeerMessageCodec.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task Recusa_mensagem_gigante()
    {
        using var stream = new MemoryStream([0x7F, 0xFF, 0xFF, 0xFF, 1]);
        await Assert.ThrowsAsync<PeerProtocolException>(() => PeerMessageCodec.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public void Id_desconhecido_vira_UnknownMessage()
        => Assert.Equal(new UnknownMessage(21), PeerMessageCodec.Decode([21, 0, 1]));

    [Theory]
    [InlineData(new byte[] { 4, 0, 0 })] // have curto
    [InlineData(new byte[] { 6, 0, 0, 0, 1 })] // request curto
    [InlineData(new byte[] { 1, 9 })] // unchoke com dados
    public void Recusa_mensagens_com_tamanho_errado(byte[] body)
        => Assert.Throws<PeerProtocolException>(() => PeerMessageCodec.Decode(body));

    [Fact]
    public void Bitfield_segue_a_ordem_de_bits_do_protocolo()
    {
        var bitfield = new Bitfield(10);
        bitfield[0] = true;
        bitfield[9] = true;
        Assert.Equal(new byte[] { 0b1000_0000, 0b0100_0000 }, bitfield.ToBytes());

        var parsed = Bitfield.FromBytes(bitfield.ToBytes(), 10);
        Assert.True(parsed[0]);
        Assert.True(parsed[9]);
        Assert.Equal(2, parsed.CountSet);
    }

    [Fact]
    public void Bitfield_recusa_tamanho_errado_e_bits_de_sobra()
    {
        Assert.Throws<PeerProtocolException>(() => Bitfield.FromBytes([0xFF], 10));
        Assert.Throws<PeerProtocolException>(() => Bitfield.FromBytes([0xFF, 0b0010_0000], 10));
    }

    [Fact]
    public async Task Dois_peers_fazem_handshake_e_trocam_mensagens_por_tcp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endPoint = (IPEndPoint)listener.LocalEndpoint;

        var serverTask = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var server = await PeerConnection.FromStreamAsync(
                socket.GetStream(), Hash, PeerId.Generate(), CancellationToken.None);
            var received = await server.ReceiveAsync(CancellationToken.None);
            await server.SendAsync(PeerMessage.Unchoke, CancellationToken.None);
            return received;
        });

        await using var client = await PeerConnection.ConnectAsync(
            endPoint, Hash, PeerId.Generate(), TimeSpan.FromSeconds(5), CancellationToken.None);
        await client.SendAsync(PeerMessage.Interested, CancellationToken.None);

        Assert.IsType<UnchokeMessage>(await client.ReceiveAsync(CancellationToken.None));
        Assert.IsType<InterestedMessage>(await serverTask);
    }

    [Fact]
    public async Task Handshake_com_outro_info_hash_e_recusado()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var other = InfoHash.FromHex("a1dfefec1a9dd7fa8a041ebeeea271db55126d2f");

        var serverTask = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            var stream = socket.GetStream();
            await stream.WriteAsync(new Handshake(other, PeerId.Generate()).ToBytes());
            await stream.ReadExactlyAsync(new byte[Handshake.Length]);
        });

        await Assert.ThrowsAsync<PeerProtocolException>(() => PeerConnection.ConnectAsync(
            (IPEndPoint)listener.LocalEndpoint, Hash, PeerId.Generate(), TimeSpan.FromSeconds(5), CancellationToken.None));
        await serverTask;
    }
}
