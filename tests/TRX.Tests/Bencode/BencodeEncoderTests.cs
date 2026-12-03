using System.Text;
using TRX.Core.Bencode;

namespace TRX.Tests.Bencode;

public class BencodeEncoderTests
{
    private static string Encode(BValue value) => Encoding.UTF8.GetString(BencodeEncoder.Encode(value));

    [Fact]
    public void Escreve_inteiros_e_strings()
    {
        Assert.Equal("i0e", Encode(new BInteger(0)));
        Assert.Equal("i-7e", Encode(new BInteger(-7)));
        Assert.Equal("4:spam", Encode(new BString("spam")));
        Assert.Equal("0:", Encode(new BString("")));
    }

    [Fact]
    public void Escreve_tamanho_da_string_em_bytes()
        => Assert.Equal("6:ação", Encode(new BString("ação")));

    [Fact]
    public void Escreve_listas()
        => Assert.Equal("l4:spami1ee", Encode(new BList([new BString("spam"), new BInteger(1)])));

    [Fact]
    public void Ordena_as_chaves_do_dicionario()
    {
        var dict = new BDictionary
        {
            ["zeta"] = new BInteger(1),
            ["alfa"] = new BInteger(2),
            ["Beta"] = new BInteger(3), // maiúsculas vêm antes em ordem de bytes
        };
        Assert.Equal("d4:Betai3e4:alfai2e4:zetai1ee", Encode(dict));
    }

    [Theory]
    [InlineData("i-12345e")]
    [InlineData("l4:spaml1:ai0eee")]
    [InlineData("d1:ad1:bl1:cee1:xi9ee")]
    [InlineData("d8:announce3:url4:infod6:lengthi10e4:name1:fee")]
    public void Ida_e_volta_preserva_os_bytes(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(bytes, BencodeEncoder.Encode(BencodeDecoder.Decode(bytes)));
    }
}
