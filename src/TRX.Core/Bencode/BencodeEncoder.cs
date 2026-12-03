using System.Buffers;
using System.Globalization;
using System.Text;

namespace TRX.Core.Bencode;

/// <summary>Serializa valores em bencode canônico (chaves de dicionário ordenadas).</summary>
public static class BencodeEncoder
{
    public static byte[] Encode(BValue value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Write(buffer, value);
        return buffer.WrittenSpan.ToArray();
    }

    public static void Write(IBufferWriter<byte> output, BValue value)
    {
        switch (value)
        {
            case BInteger integer:
                WriteAscii(output, "i");
                WriteAscii(output, integer.Value.ToString(CultureInfo.InvariantCulture));
                WriteAscii(output, "e");
                break;

            case BString str:
                WriteBytes(output, str.Span);
                break;

            case BList list:
                WriteAscii(output, "l");
                foreach (var item in list)
                    Write(output, item);
                WriteAscii(output, "e");
                break;

            case BDictionary dictionary:
                WriteAscii(output, "d");
                var entries = dictionary
                    .Select(pair => (Key: Encoding.UTF8.GetBytes(pair.Key), pair.Value))
                    .OrderBy(entry => entry.Key, ByteComparer.Instance);
                foreach (var (key, item) in entries)
                {
                    WriteBytes(output, key);
                    Write(output, item);
                }
                WriteAscii(output, "e");
                break;

            default:
                throw new ArgumentException($"Tipo bencode desconhecido: {value.GetType().Name}", nameof(value));
        }
    }

    private static void WriteBytes(IBufferWriter<byte> output, ReadOnlySpan<byte> bytes)
    {
        WriteAscii(output, bytes.Length.ToString(CultureInfo.InvariantCulture));
        WriteAscii(output, ":");
        output.Write(bytes);
    }

    private static void WriteAscii(IBufferWriter<byte> output, string text)
    {
        var span = output.GetSpan(text.Length);
        var written = Encoding.ASCII.GetBytes(text, span);
        output.Advance(written);
    }

    private sealed class ByteComparer : IComparer<byte[]>
    {
        public static readonly ByteComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
