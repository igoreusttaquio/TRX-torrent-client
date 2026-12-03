using System.Security.Cryptography;

namespace TRX.Core.Torrents;

/// <summary>SHA-1 de 20 bytes do dicionário <c>info</c>, que identifica o torrent.</summary>
public readonly struct InfoHash : IEquatable<InfoHash>
{
    public const int Length = 20;

    private readonly byte[]? _bytes;

    public InfoHash(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length)
            throw new ArgumentException($"O info hash tem {Length} bytes, não {bytes.Length}.", nameof(bytes));
        _bytes = bytes.ToArray();
    }

    public ReadOnlySpan<byte> Span => _bytes ?? new byte[Length];

    /// <summary>Calcula o info hash a partir dos bytes originais do dicionário <c>info</c>.</summary>
    public static InfoHash Compute(ReadOnlySpan<byte> infoDictionary) => new(SHA1.HashData(infoDictionary));

    public static InfoHash FromHex(string hex) => new(Convert.FromHexString(hex));

    public string ToHex() => Convert.ToHexStringLower(Span);

    public bool Equals(InfoHash other) => Span.SequenceEqual(other.Span);
    public override bool Equals(object? obj) => obj is InfoHash other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Span);
        return hash.ToHashCode();
    }

    public override string ToString() => ToHex();

    public static bool operator ==(InfoHash left, InfoHash right) => left.Equals(right);
    public static bool operator !=(InfoHash left, InfoHash right) => !left.Equals(right);
}
