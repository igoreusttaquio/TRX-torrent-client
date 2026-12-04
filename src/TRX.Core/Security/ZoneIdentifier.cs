namespace TRX.Core.Security;

/// <summary>
/// "Marca da internet" (Mark of the Web) do Windows: um fluxo alternativo Zone.Identifier com
/// ZoneId=3. Com ela, o SmartScreen confere um programa antes de rodar e o Office abre
/// documentos em modo protegido. É o que os navegadores fazem com downloads.
/// </summary>
public static class ZoneIdentifier
{
    private const string Content = "[ZoneTransfer]\r\nZoneId=3\r\n";

    /// <summary>Marca o arquivo, se ainda não tem. Sem efeito fora do Windows ou fora de NTFS.</summary>
    public static void Mark(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var stream = path + ":Zone.Identifier";
        try
        {
            if (File.Exists(stream))
                return;
            File.WriteAllText(stream, Content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // FAT32, exFAT, rede: não há onde gravar a marca.
        }
    }

    public static bool IsMarked(string path)
        => OperatingSystem.IsWindows() && File.Exists(path + ":Zone.Identifier");
}
