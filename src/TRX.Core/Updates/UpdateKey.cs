namespace TRX.Core.Updates;

/// <summary>
/// Chave pública que assina as versões do TRX. A privada fica só no secret
/// UPDATE_SIGNING_KEY do GitHub; sem ela ninguém publica uma atualização que o app aceite.
/// </summary>
public static class UpdateKey
{
    public const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEcViZHX91hwc6ROxLwVlPh7+h/Bq/
        wgANYSPDf3dYG5zsUgwyN7yETZ501jOE3+vOvkQKPvZ2bZFxzP8V4/nAaA==
        -----END PUBLIC KEY-----
        """;
}
