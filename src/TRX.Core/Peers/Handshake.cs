using System.Text;
using TRX.Core.Torrents;

namespace TRX.Core.Peers;

/// <summary>O handshake de 68 bytes do BEP 3.</summary>
public sealed record Handshake(InfoHash InfoHash, byte[] PeerId, byte[] Reserved)
{
    public const int Length = 68;
    private static readonly byte[] Protocol = Encoding.ASCII.GetBytes("BitTorrent protocol");

    /// <summary>Handshake do TRX: anuncia o protocolo de extensões (BEP 10) e o DHT (BEP 5).</summary>
    public Handshake(InfoHash infoHash, byte[] peerId) : this(infoHash, peerId, DefaultReserved()) { }

    /// <summary>O peer fala o protocolo de extensões (BEP 10): bit 0x10 do sexto byte reservado.</summary>
    public bool SupportsExtensions => (Reserved[5] & 0x10) != 0;

    /// <summary>O peer tem um nó DHT (BEP 5): último bit reservado.</summary>
    public bool SupportsDht => (Reserved[7] & 0x01) != 0;

    private static byte[] DefaultReserved()
    {
        var reserved = new byte[8];
        reserved[5] = 0x10;
        reserved[7] = 0x01;
        return reserved;
    }

    public byte[] ToBytes()
    {
        var bytes = new byte[Length];
        bytes[0] = (byte)Protocol.Length;
        Protocol.CopyTo(bytes, 1);
        Reserved.CopyTo(bytes, 20);
        InfoHash.Span.CopyTo(bytes.AsSpan(28));
        PeerId.CopyTo(bytes, 48);
        return bytes;
    }

    public static Handshake Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length || bytes[0] != Protocol.Length || !bytes.Slice(1, 19).SequenceEqual(Protocol))
            throw new PeerProtocolException("Handshake inválido: o peer não fala o protocolo BitTorrent.");

        return new Handshake(
            new InfoHash(bytes.Slice(28, 20)),
            bytes.Slice(48, 20).ToArray(),
            bytes.Slice(20, 8).ToArray());
    }
}
