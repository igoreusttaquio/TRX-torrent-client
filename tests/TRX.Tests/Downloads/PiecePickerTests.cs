using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

public class PiecePickerTests
{
    private const int Block = PiecePicker.BlockSize;
    private static readonly HashSet<BlockRequest> None = [];

    // 3 pedaços de 2 blocos; o último tem 1 bloco de 100 bytes.
    private static TestTorrent Torrent() => TestTorrent.Create(2 * Block, ("f.bin", 4 * Block + 100));

    private static Bitfield Peer(int length, params int[] pieces)
    {
        var bitfield = new Bitfield(length);
        foreach (var p in pieces)
            bitfield[p] = true;
        return bitfield;
    }

    [Fact]
    public void Pede_blocos_de_16_KiB_e_o_ultimo_menor()
    {
        var torrent = Torrent();
        var picker = new PiecePicker(torrent.Metainfo, new Bitfield(3));
        var peer = Peer(3, 2);
        picker.AddPeer(peer);

        Assert.Equal(new BlockRequest(2, 0, 100), picker.Pick(peer, None));
    }

    [Fact]
    public void Termina_o_pedaco_comecado_antes_de_abrir_outro()
    {
        var picker = new PiecePicker(Torrent().Metainfo, new Bitfield(3));
        var peer = Peer(3, 0, 1, 2);
        picker.AddPeer(peer);

        var first = picker.Pick(peer, None)!.Value;
        var second = picker.Pick(peer, None)!.Value;

        Assert.Equal(first.Piece, second.Piece);
        Assert.Equal(Block, second.Begin);
        Assert.Equal(1, picker.ActivePieces);
    }

    [Fact]
    public void Prefere_o_pedaco_mais_raro()
    {
        var picker = new PiecePicker(Torrent().Metainfo, new Bitfield(3));
        var me = Peer(3, 0, 1, 2);
        picker.AddPeer(me);
        picker.AddPeer(Peer(3, 0, 2));
        picker.AddPeer(Peer(3, 0, 2));

        Assert.Equal(1, picker.Pick(me, None)!.Value.Piece);
    }

    [Fact]
    public void Nao_pede_o_que_ja_tem_nem_o_que_o_peer_nao_tem()
    {
        var have = Peer(3, 0);
        var picker = new PiecePicker(Torrent().Metainfo, have);
        var peer = Peer(3, 0, 2);
        picker.AddPeer(peer);

        Assert.True(picker.IsInteresting(peer));
        Assert.Equal(2, picker.Pick(peer, None)!.Value.Piece);
        Assert.Null(picker.Pick(Peer(3, 0), None));
        Assert.False(picker.IsInteresting(Peer(3, 0)));
    }

    [Fact]
    public void Monta_o_pedaco_e_avisa_quando_completa()
    {
        var torrent = Torrent();
        var picker = new PiecePicker(torrent.Metainfo, new Bitfield(3));
        var peer = Peer(3, 0);
        var piece = torrent.Piece(0);

        picker.Pick(peer, None);
        picker.Pick(peer, None);

        Assert.Equal(BlockResult.Accepted, picker.ReceiveBlock(0, Block, piece.AsSpan(Block)));
        Assert.Equal(BlockResult.Ignored, picker.ReceiveBlock(0, Block, piece.AsSpan(Block))); // repetido
        Assert.Equal(BlockResult.Ignored, picker.ReceiveBlock(0, 0, piece.AsSpan(0, 10))); // tamanho errado
        Assert.Equal(BlockResult.PieceComplete, picker.ReceiveBlock(0, 0, piece.AsSpan(0, Block)));
        Assert.Equal(piece, picker.GetPieceData(0).ToArray());

        picker.MarkVerified(0);
        Assert.True(picker.Have[0]);
        Assert.Equal(BlockResult.Ignored, picker.ReceiveBlock(0, 0, piece.AsSpan(0, Block)));
    }

    [Fact]
    public void Pedido_liberado_vai_para_outro_peer()
    {
        // Dois pedaços e os peers só têm o primeiro: o modo final nunca entra.
        var picker = new PiecePicker(TestTorrent.Create(Block, ("f.bin", 2 * Block)).Metainfo, new Bitfield(2));
        var a = Peer(2, 0);
        var b = Peer(2, 0);

        var request = picker.Pick(a, None)!.Value;
        Assert.Null(picker.Pick(b, None));

        picker.Release(request);
        Assert.Equal(request, picker.Pick(b, None));
    }

    [Fact]
    public void Modo_final_repete_o_pedido_para_outro_peer_mas_nao_para_o_mesmo()
    {
        var picker = new PiecePicker(TestTorrent.Create(Block, ("f.bin", Block)).Metainfo, new Bitfield(1));
        var a = Peer(1, 0);
        var b = Peer(1, 0);

        var request = picker.Pick(a, None)!.Value;
        Assert.Null(picker.Pick(a, new HashSet<BlockRequest> { request }));
        Assert.Equal(request, picker.Pick(b, None));
    }

    [Fact]
    public void Pedaco_com_hash_errado_volta_a_ser_pedido()
    {
        var picker = new PiecePicker(TestTorrent.Create(Block, ("f.bin", Block)).Metainfo, new Bitfield(1));
        var peer = Peer(1, 0);
        picker.Pick(peer, None);
        Assert.Equal(BlockResult.PieceComplete, picker.ReceiveBlock(0, 0, new byte[Block]));

        picker.MarkFailed(0);
        Assert.Equal(new BlockRequest(0, 0, Block), picker.Pick(peer, None));
    }
}
