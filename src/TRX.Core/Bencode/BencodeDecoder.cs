using System.Text;

namespace TRX.Core.Bencode;

/// <summary>
/// Leitor estrito de bencode (BEP 3). Recusa zeros à esquerda, <c>-0</c>,
/// chaves fora de ordem ou repetidas e bytes sobrando no fim.
/// </summary>
public static class BencodeDecoder
{
    /// <summary>Profundidade máxima de listas e dicionários aninhados.</summary>
    public const int MaxDepth = 256;

    public static BValue Decode(byte[] data) => Decode(new ReadOnlyMemory<byte>(data));

    public static BValue Decode(ReadOnlyMemory<byte> data)
    {
        var position = 0;
        var value = ReadValue(data, ref position, depth: 0, strict: true);
        if (position != data.Length)
            throw new BencodeException("Dados extras depois do valor", position);
        return value;
    }

    /// <summary>Lê um dicionário. Atalho para arquivos .torrent e respostas de tracker.</summary>
    public static BDictionary DecodeDictionary(ReadOnlyMemory<byte> data)
        => Decode(data) as BDictionary
           ?? throw new BencodeException("Era esperado um dicionário", 0);

    /// <summary>
    /// Leitura tolerante para mensagens da rede (DHT, extensões): aceita chaves fora de ordem
    /// (a primeira repetida vale) e dados depois do valor, cujo início fica em <paramref name="consumed"/>.
    /// </summary>
    public static BValue DecodeLenient(ReadOnlyMemory<byte> data, out int consumed)
    {
        var position = 0;
        var value = ReadValue(data, ref position, depth: 0, strict: false);
        consumed = position;
        return value;
    }

    private static BValue ReadValue(ReadOnlyMemory<byte> data, ref int position, int depth, bool strict)
    {
        if (depth > MaxDepth)
            throw new BencodeException("Aninhamento profundo demais", position);

        var span = data.Span;
        if (position >= span.Length)
            throw new BencodeException("Fim inesperado dos dados", position);

        var start = position;
        BValue value = span[position] switch
        {
            (byte)'i' => ReadInteger(span, ref position),
            (byte)'l' => ReadList(data, ref position, depth, strict),
            (byte)'d' => ReadDictionary(data, ref position, depth, strict),
            >= (byte)'0' and <= (byte)'9' => ReadString(span, ref position),
            var b => throw new BencodeException($"Byte inesperado 0x{b:X2}", position),
        };
        value.Raw = data[start..position];
        return value;
    }

    private static BInteger ReadInteger(ReadOnlySpan<byte> span, ref int position)
    {
        position++; // 'i'
        var end = span[position..].IndexOf((byte)'e');
        if (end < 0)
            throw new BencodeException("Inteiro sem 'e' no fim", position);

        var digits = span.Slice(position, end);
        ValidateNumber(digits, position, allowNegative: true);

        if (!long.TryParse(digits, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
            throw new BencodeException("Inteiro fora do intervalo de 64 bits", position);

        position += end + 1;
        return new BInteger(value);
    }

    private static BString ReadString(ReadOnlySpan<byte> span, ref int position)
    {
        var colon = span[position..].IndexOf((byte)':');
        if (colon < 0)
            throw new BencodeException("String sem ':' depois do tamanho", position);

        var digits = span.Slice(position, colon);
        ValidateNumber(digits, position, allowNegative: false);

        if (!int.TryParse(digits, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var length))
            throw new BencodeException("Tamanho de string grande demais", position);

        var dataStart = position + colon + 1;
        if (length > span.Length - dataStart)
            throw new BencodeException("String passa do fim dos dados", position);

        position = dataStart + length;
        return new BString(span.Slice(dataStart, length));
    }

    private static BList ReadList(ReadOnlyMemory<byte> data, ref int position, int depth, bool strict)
    {
        position++; // 'l'
        var list = new BList();
        while (true)
        {
            if (position >= data.Length)
                throw new BencodeException("Lista sem 'e' no fim", position);
            if (data.Span[position] == (byte)'e')
                break;
            list.Add(ReadValue(data, ref position, depth + 1, strict));
        }
        position++; // 'e'
        return list;
    }

    private static BDictionary ReadDictionary(ReadOnlyMemory<byte> data, ref int position, int depth, bool strict)
    {
        position++; // 'd'
        var dictionary = new BDictionary();
        ReadOnlyMemory<byte> previousKey = default;
        var first = true;

        while (true)
        {
            if (position >= data.Length)
                throw new BencodeException("Dicionário sem 'e' no fim", position);
            if (data.Span[position] == (byte)'e')
                break;

            var keyPosition = position;
            if (data.Span[position] is < (byte)'0' or > (byte)'9')
                throw new BencodeException("Chave de dicionário precisa ser string", position);

            var key = ReadString(data.Span, ref position);
            if (strict && !first && previousKey.Span.SequenceCompareTo(key.Span) >= 0)
                throw new BencodeException("Chaves fora de ordem ou repetidas", keyPosition);

            var value = ReadValue(data, ref position, depth + 1, strict);
            // Chaves com UTF-8 inválido podem virar o mesmo texto depois de lidas.
            if (!dictionary.TryAdd(Encoding.UTF8.GetString(key.Span), value) && strict)
                throw new BencodeException("Chave repetida depois de ler como UTF-8", keyPosition);

            previousKey = key.Memory;
            first = false;
        }
        position++; // 'e'
        return dictionary;
    }

    private static void ValidateNumber(ReadOnlySpan<byte> digits, int position, bool allowNegative)
    {
        var body = digits;
        if (allowNegative && body.Length > 0 && body[0] == (byte)'-')
        {
            body = body[1..];
            if (body.Length > 0 && body[0] == (byte)'0')
                throw new BencodeException("Zero negativo ou com zero à esquerda", position);
        }

        if (body.Length == 0)
            throw new BencodeException("Número vazio", position);
        foreach (var b in body)
            if (b is < (byte)'0' or > (byte)'9')
                throw new BencodeException("Número com caractere inválido", position);
        if (body.Length > 1 && body[0] == (byte)'0')
            throw new BencodeException("Número com zero à esquerda", position);
    }
}
