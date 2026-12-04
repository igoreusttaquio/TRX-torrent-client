using System.Security.Cryptography;
using System.Text;

namespace TRX.Core.Updates;

/// <summary>
/// O <c>SHA256SUMS.txt</c> da versão, assinado pela CI com a chave privada do projeto (ECDSA P-256).
/// O app só confia num instalador se a assinatura bater com a chave pública embutida nele
/// e o SHA-256 do arquivo baixado estiver na lista.
/// </summary>
public static class SignedChecksums
{
    public const string SumsFile = "SHA256SUMS.txt";
    public const string SignatureFile = "SHA256SUMS.txt.sig";

    /// <summary>Confere a assinatura (DER, como o <c>openssl dgst -sha256 -sign</c> gera).</summary>
    public static bool VerifySignature(ReadOnlySpan<byte> sums, ReadOnlySpan<byte> signature, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem) || signature.IsEmpty)
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(sums, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Lê linhas "hash  nome" (formato do sha256sum). O nome pode vir com '*' de modo binário.</summary>
    public static IReadOnlyDictionary<string, string> Parse(ReadOnlySpan<byte> sums)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in Encoding.UTF8.GetString(sums).Split('\n'))
        {
            var line = raw.Trim();
            var space = line.IndexOf(' ');
            if (space != 64)
                continue;
            var hash = line[..64];
            if (!hash.All(Uri.IsHexDigit))
                continue;
            var name = line[64..].Trim().TrimStart('*');
            if (name.Length > 0)
                result[name] = hash.ToLowerInvariant();
        }
        return result;
    }
}
