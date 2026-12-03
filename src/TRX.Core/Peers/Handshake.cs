using System.Text;
using TRX.Core.Torrents;

namespace TRX.Core.Peers;

/// <summary>O handshake de 68 bytes do BEP 3.</summary>
public sealed record Handshake(InfoHash InfoHash, byte[] PeerId, byte[] Reserved)
{
    public const int Length = 68;
    private static readonly byte[] Protocol = Encoding.ASCII.GetBytes("BitTorrent protocol");

    public Handshake(InfoHash infoHash, byte[] peerId) : this(infoHash, peerId, new byte[8]) { }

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
