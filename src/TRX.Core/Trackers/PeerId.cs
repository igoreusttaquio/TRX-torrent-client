using System.Security.Cryptography;
using System.Text;

namespace TRX.Core.Trackers;

/// <summary>
/// Identificador de 20 bytes deste cliente, no estilo Azureus:
/// <c>-TX0001-</c> seguido de 12 caracteres aleatórios.
/// </summary>
public static class PeerId
{
    public const int Length = 20;
    public const string ClientPrefix = "-TX0001-";

    private const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

    public static byte[] Generate()
    {
        var id = new byte[Length];
        Encoding.ASCII.GetBytes(ClientPrefix, id);
        for (var i = ClientPrefix.Length; i < Length; i++)
            id[i] = (byte)Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return id;
    }
}
