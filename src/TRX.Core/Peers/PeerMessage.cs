namespace TRX.Core.Peers;

/// <summary>Mensagens trocadas depois do handshake (BEP 3).</summary>
public abstract record PeerMessage
{
    public static readonly PeerMessage KeepAlive = new KeepAliveMessage();
    public static readonly PeerMessage Choke = new ChokeMessage();
    public static readonly PeerMessage Unchoke = new UnchokeMessage();
    public static readonly PeerMessage Interested = new InterestedMessage();
    public static readonly PeerMessage NotInterested = new NotInterestedMessage();
}

public enum PeerMessageId : byte
{
    Choke = 0,
    Unchoke = 1,
    Interested = 2,
    NotInterested = 3,
    Have = 4,
    Bitfield = 5,
    Request = 6,
    Piece = 7,
    Cancel = 8,
    Port = 9,
    /// <summary>Mensagens de extensão (BEP 10).</summary>
    Extended = 20,
}

public sealed record KeepAliveMessage : PeerMessage;
public sealed record ChokeMessage : PeerMessage;
public sealed record UnchokeMessage : PeerMessage;
public sealed record InterestedMessage : PeerMessage;
public sealed record NotInterestedMessage : PeerMessage;
public sealed record HaveMessage(int PieceIndex) : PeerMessage;
public sealed record BitfieldMessage(byte[] Bytes) : PeerMessage;
public sealed record RequestMessage(int PieceIndex, int Begin, int Length) : PeerMessage;
public sealed record CancelMessage(int PieceIndex, int Begin, int Length) : PeerMessage;
public sealed record PortMessage(ushort Port) : PeerMessage;

/// <summary>Um bloco de dados. <see cref="Block"/> pode ser um buffer alugado: copie antes de guardar.</summary>
public sealed record PieceMessage(int PieceIndex, int Begin, ReadOnlyMemory<byte> Block) : PeerMessage;

/// <summary>Mensagem de extensão (BEP 10): 0 é o handshake de extensões, os outros ids são combinados nele.</summary>
public sealed record ExtendedMessage(byte ExtendedId, ReadOnlyMemory<byte> Payload) : PeerMessage;

/// <summary>Mensagem de uma extensão que ainda não suportamos. É ignorada.</summary>
public sealed record UnknownMessage(byte Id) : PeerMessage;
