namespace TRX.Core.Bencode;

/// <summary>Dados bencode malformados. <see cref="Position"/> é o byte onde o erro foi achado.</summary>
public sealed class BencodeException(string message, int position)
    : FormatException($"{message} (byte {position})")
{
    public int Position { get; } = position;
}
