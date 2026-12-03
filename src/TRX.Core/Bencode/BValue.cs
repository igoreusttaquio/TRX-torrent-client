using System.Text;

namespace TRX.Core.Bencode;

/// <summary>Um valor bencode: inteiro, string de bytes, lista ou dicionário.</summary>
public abstract class BValue
{
    /// <summary>
    /// Os bytes exatos deste valor no documento de origem, quando ele veio do
    /// <see cref="BencodeDecoder"/>. Vazio para valores criados em código.
    /// O info hash é o SHA-1 do <c>Raw</c> do dicionário <c>info</c>.
    /// </summary>
    public ReadOnlyMemory<byte> Raw { get; internal set; }
}

public sealed class BInteger(long value) : BValue, IEquatable<BInteger>
{
    public long Value { get; } = value;

    public bool Equals(BInteger? other) => other is not null && other.Value == Value;
    public override bool Equals(object? obj) => Equals(obj as BInteger);
    public override int GetHashCode() => Value.GetHashCode();
    public override string ToString() => Value.ToString();

    public static implicit operator BInteger(long value) => new(value);
}

/// <summary>String de bytes. Pode ser texto UTF-8 ou binário (como <c>pieces</c>).</summary>
public sealed class BString : BValue, IEquatable<BString>
{
    private readonly byte[] _bytes;

    public BString(ReadOnlySpan<byte> bytes) => _bytes = bytes.ToArray();
    public BString(string text) => _bytes = Encoding.UTF8.GetBytes(text);

    public ReadOnlySpan<byte> Span => _bytes;
    public ReadOnlyMemory<byte> Memory => _bytes;
    public int Length => _bytes.Length;

    /// <summary>O conteúdo lido como UTF-8.</summary>
    public string Text => Encoding.UTF8.GetString(_bytes);

    public bool Equals(BString? other) => other is not null && Span.SequenceEqual(other.Span);
    public override bool Equals(object? obj) => Equals(obj as BString);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(_bytes);
        return hash.ToHashCode();
    }

    public override string ToString() => Text;

    public static implicit operator BString(string text) => new(text);
}

public sealed class BList : BValue, IReadOnlyList<BValue>
{
    private readonly List<BValue> _items;

    public BList() => _items = [];
    public BList(IEnumerable<BValue> items) => _items = [.. items];

    public BValue this[int index] => _items[index];
    public int Count => _items.Count;

    public void Add(BValue item) => _items.Add(item);

    public IEnumerator<BValue> GetEnumerator() => _items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Dicionário com chaves de texto. Na serialização as chaves saem ordenadas
/// pelos bytes UTF-8, como o BEP 3 exige.
/// </summary>
public sealed class BDictionary : BValue, IReadOnlyDictionary<string, BValue>
{
    private readonly Dictionary<string, BValue> _items = new(StringComparer.Ordinal);

    public BValue this[string key]
    {
        get => _items[key];
        set => _items[key] = value;
    }

    public int Count => _items.Count;
    public IEnumerable<string> Keys => _items.Keys;
    public IEnumerable<BValue> Values => _items.Values;

    public void Add(string key, BValue value) => _items.Add(key, value);
    public bool TryAdd(string key, BValue value) => _items.TryAdd(key, value);
    public bool ContainsKey(string key) => _items.ContainsKey(key);
    public bool Remove(string key) => _items.Remove(key);

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out BValue value)
        => _items.TryGetValue(key, out value);

    /// <summary>Devolve o valor da chave se ele for do tipo pedido, senão null.</summary>
    public T? Get<T>(string key) where T : BValue
        => _items.TryGetValue(key, out var value) ? value as T : null;

    public IEnumerator<KeyValuePair<string, BValue>> GetEnumerator() => _items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
