using System.Text;
using TRX.Core.Bencode;

namespace TRX.Tests.Bencode;

public class BencodeDecoderTests
{
    private static BValue Decode(string text) => BencodeDecoder.Decode(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("i0e", 0)]
    [InlineData("i42e", 42)]
    [InlineData("i-42e", -42)]
    [InlineData("i9223372036854775807e", long.MaxValue)]
    [InlineData("i-9223372036854775808e", long.MinValue)]
    public void Le_inteiros(string text, long expected)
        => Assert.Equal(expected, Assert.IsType<BInteger>(Decode(text)).Value);

    [Theory]
    [InlineData("0:", "")]
    [InlineData("4:spam", "spam")]
    [InlineData("6:ação", "ação")] // 6 bytes em UTF-8
    public void Le_strings(string text, string expected)
        => Assert.Equal(expected, Assert.IsType<BString>(Decode(text)).Text);

    [Fact]
    public void Le_string_binaria_sem_alterar_bytes()
    {
        byte[] data = [(byte)'3', (byte)':', 0x00, 0xFF, 0x80];
        var str = Assert.IsType<BString>(BencodeDecoder.Decode(data));
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x80 }, str.Span.ToArray());
    }

    [Fact]
    public void Le_listas_aninhadas()
    {
        var list = Assert.IsType<BList>(Decode("l4:spami7el1:aee"));
        Assert.Equal(3, list.Count);
        Assert.Equal("spam", ((BString)list[0]).Text);
        Assert.Equal(7, ((BInteger)list[1]).Value);
        Assert.Equal("a", ((BString)((BList)list[2])[0]).Text);
    }

    [Fact]
    public void Le_dicionarios()
    {
        var dict = Assert.IsType<BDictionary>(Decode("d3:bar4:spam3:fooi42ee"));
        Assert.Equal("spam", dict.Get<BString>("bar")!.Text);
        Assert.Equal(42, dict.Get<BInteger>("foo")!.Value);
        Assert.Null(dict.Get<BString>("foo")); // tipo errado
        Assert.Null(dict.Get<BString>("nada"));
    }

    [Fact]
    public void Le_vazios()
    {
        Assert.Empty(Assert.IsType<BList>(Decode("le")));
        Assert.Empty(Assert.IsType<BDictionary>(Decode("de")));
    }

    [Fact]
    public void Raw_guarda_os_bytes_originais_de_cada_valor()
    {
        var dict = (BDictionary)Decode("d1:ad1:xi1eee");
        Assert.Equal("d1:xi1ee", Encoding.ASCII.GetString(dict["a"].Raw.Span));
        Assert.Equal("d1:ad1:xi1eee", Encoding.ASCII.GetString(dict.Raw.Span));
    }

    [Theory]
    [InlineData("", "vazio")]
    [InlineData("i", "inteiro sem fim")]
    [InlineData("ie", "inteiro vazio")]
    [InlineData("i-e", "só o sinal")]
    [InlineData("i-0e", "zero negativo")]
    [InlineData("i03e", "zero à esquerda")]
    [InlineData("i+3e", "sinal de mais")]
    [InlineData("i1.5e", "decimal")]
    [InlineData("i9223372036854775808e", "passa de 64 bits")]
    [InlineData("5:abc", "string curta demais")]
    [InlineData("03:abc", "tamanho com zero à esquerda")]
    [InlineData("-1:a", "tamanho negativo")]
    [InlineData("4spam", "sem dois-pontos")]
    [InlineData("l", "lista sem fim")]
    [InlineData("d", "dicionário sem fim")]
    [InlineData("d3:foo", "valor faltando")]
    [InlineData("di1ei2ee", "chave não é string")]
    [InlineData("d3:fooi1e3:bari2ee", "chaves fora de ordem")]
    [InlineData("d3:fooi1e3:fooi2ee", "chave repetida")]
    [InlineData("i1ei2e", "dados extras")]
    [InlineData("x", "byte desconhecido")]
    public void Recusa_dados_malformados(string text, string motivo)
    {
        _ = motivo;
        Assert.Throws<BencodeException>(() => Decode(text));
    }

    [Fact]
    public void Recusa_aninhamento_profundo_demais()
    {
        var depth = BencodeDecoder.MaxDepth + 2;
        var text = new string('l', depth) + new string('e', depth);
        Assert.Throws<BencodeException>(() => Decode(text));
    }

    [Fact]
    public void Erro_informa_a_posicao()
    {
        var error = Assert.Throws<BencodeException>(() => Decode("l4:spamxe"));
        Assert.Equal(7, error.Position);
    }
}
