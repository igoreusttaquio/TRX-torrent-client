using System.Numerics;
using System.Security.Cryptography;

namespace TRX.Core.Dht;

/// <summary>Identificador de 160 bits de um nó (ou de um info hash) no DHT. A distância é o XOR.</summary>
public readonly struct NodeId : IEquatable<NodeId>
{
    public const int Length = 20;
    private readonly byte[]? _bytes;

    public NodeId(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length)
            throw new ArgumentException($"O id de nó tem {Length} bytes.", nameof(bytes));
        _bytes = bytes.ToArray();
    }

    public ReadOnlySpan<byte> Span => _bytes ?? new byte[Length];

    public static NodeId Random() => new(RandomNumberGenerator.GetBytes(Length));

    /// <summary>Quantos bits iniciais os dois ids têm em comum (0 a 160). Define o bucket.</summary>
    public int CommonPrefix(NodeId other)
    {
        var a = Span;
        var b = other.Span;
        for (var i = 0; i < Length; i++)
        {
            var x = (byte)(a[i] ^ b[i]);
            if (x != 0)
                return i * 8 + BitOperations.LeadingZeroCount((uint)x) - 24;
        }
        return Length * 8;
    }

    /// <summary>Compara quem está mais perto de <paramref name="target"/> (distância XOR).</summary>
    public static int CompareDistance(NodeId a, NodeId b, NodeId target)
    {
        var x = a.Span;
        var y = b.Span;
        var t = target.Span;
        for (var i = 0; i < Length; i++)
        {
            var da = x[i] ^ t[i];
            var db = y[i] ^ t[i];
            if (da != db)
                return da.CompareTo(db);
        }
        return 0;
    }

    /// <summary>Um id aleatório que cai no bucket <paramref name="prefix"/> em relação a este.</summary>
    public NodeId RandomInBucket(int prefix)
    {
        var bytes = RandomNumberGenerator.GetBytes(Length);
        var own = Span;
        for (var bit = 0; bit <= Math.Min(prefix, Length * 8 - 1); bit++)
        {
            var mask = (byte)(0x80 >> (bit % 8));
            var ownBit = (own[bit / 8] & mask) != 0;
            // Os primeiros "prefix" bits iguais ao nosso; o seguinte, diferente.
            var set = bit < prefix ? ownBit : !ownBit;
            bytes[bit / 8] = set ? (byte)(bytes[bit / 8] | mask) : (byte)(bytes[bit / 8] & ~mask);
        }
        return new NodeId(bytes);
    }

    public bool Equals(NodeId other) => Span.SequenceEqual(other.Span);
    public override bool Equals(object? obj) => obj is NodeId other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Span);
        return hash.ToHashCode();
    }
    public override string ToString() => Convert.ToHexStringLower(Span);
}
