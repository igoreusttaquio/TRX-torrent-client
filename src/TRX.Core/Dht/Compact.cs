using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace TRX.Core.Dht;

/// <summary>Formatos compactos do BitTorrent: 6 bytes por peer IPv4 e 26 bytes por nó do DHT.</summary>
public static class Compact
{
    public const int PeerLength = 6;
    public const int NodeLength = NodeId.Length + PeerLength;

    public static byte[] EncodePeer(IPEndPoint endPoint)
    {
        var bytes = new byte[PeerLength];
        endPoint.Address.MapToIPv4().TryWriteBytes(bytes, out _);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)endPoint.Port);
        return bytes;
    }

    public static IPEndPoint DecodePeer(ReadOnlySpan<byte> bytes)
        => new(new IPAddress(bytes[..4]), BinaryPrimitives.ReadUInt16BigEndian(bytes[4..6]));

    public static byte[] EncodeNodes(IEnumerable<DhtContact> contacts)
    {
        var list = contacts.Where(c => c.EndPoint.AddressFamily == AddressFamily.InterNetwork).ToList();
        var bytes = new byte[list.Count * NodeLength];
        for (var i = 0; i < list.Count; i++)
        {
            list[i].Id.Span.CopyTo(bytes.AsSpan(i * NodeLength));
            EncodePeer(list[i].EndPoint).CopyTo(bytes, i * NodeLength + NodeId.Length);
        }
        return bytes;
    }

    public static List<(NodeId Id, IPEndPoint EndPoint)> DecodeNodes(ReadOnlySpan<byte> bytes)
    {
        var nodes = new List<(NodeId, IPEndPoint)>(bytes.Length / NodeLength);
        for (var offset = 0; offset + NodeLength <= bytes.Length; offset += NodeLength)
        {
            var endPoint = DecodePeer(bytes.Slice(offset + NodeId.Length, PeerLength));
            if (endPoint.Port == 0)
                continue;
            nodes.Add((new NodeId(bytes.Slice(offset, NodeId.Length)), endPoint));
        }
        return nodes;
    }
}
