namespace TRX.Core.Peers;

/// <summary>
/// Quais pedaços alguém tem. No fio (BEP 3) o bit mais alto do primeiro byte é o pedaço 0
/// e os bits de sobra no fim são zero.
/// </summary>
public sealed class Bitfield
{
    private readonly bool[] _bits;

    public Bitfield(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        _bits = new bool[length];
    }

    public int Length => _bits.Length;
    public int CountSet { get; private set; }
    public bool AllSet => CountSet == Length;
    public static int ByteLength(int pieces) => (pieces + 7) / 8;

    public bool this[int index]
    {
        get => _bits[index];
        set
        {
            if (_bits[index] == value)
                return;
            _bits[index] = value;
            CountSet += value ? 1 : -1;
        }
    }

    public Bitfield Clone()
    {
        var copy = new Bitfield(Length);
        Array.Copy(_bits, copy._bits, Length);
        copy.CountSet = CountSet;
        return copy;
    }

    public void SetAll()
    {
        Array.Fill(_bits, true);
        CountSet = Length;
    }

    public byte[] ToBytes()
    {
        var bytes = new byte[ByteLength(Length)];
        for (var i = 0; i < Length; i++)
            if (_bits[i])
                bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
        return bytes;
    }

    /// <summary>Lê o bitfield recebido de um peer. Recusa tamanho errado ou bits de sobra ligados.</summary>
    public static Bitfield FromBytes(ReadOnlySpan<byte> bytes, int length)
    {
        if (bytes.Length != ByteLength(length))
            throw new PeerProtocolException($"Bitfield com {bytes.Length} bytes; esperado {ByteLength(length)}.");

        var bitfield = new Bitfield(length);
        for (var i = 0; i < bytes.Length * 8; i++)
        {
            var set = (bytes[i >> 3] & (0x80 >> (i & 7))) != 0;
            if (i >= length)
            {
                if (set)
                    throw new PeerProtocolException("Bitfield com bits ligados depois do último pedaço.");
            }
            else if (set)
            {
                bitfield[i] = true;
            }
        }
        return bitfield;
    }
}
