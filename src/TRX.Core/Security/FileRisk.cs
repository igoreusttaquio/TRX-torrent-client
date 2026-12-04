using TRX.Core.Torrents;

namespace TRX.Core.Security;

public enum RiskKind
{
    /// <summary>Programa que roda direto (.exe, .msi, .apk, .dmg…).</summary>
    Program,
    /// <summary>Script ou arquivo que executa comandos (.bat, .ps1, .vbs, .reg…).</summary>
    Script,
    /// <summary>Atalho que pode apontar para qualquer comando (.lnk, .url, .desktop).</summary>
    Shortcut,
    /// <summary>Documento com macros (.docm, .xlsm…).</summary>
    Macro,
    /// <summary>Extensão disfarçada: "filme.mp4.exe", espaços antes da extensão ou texto invertido.</summary>
    Disguised,
}

public sealed record RiskyFile(int Index, string Name, RiskKind Kind, string Reason);

/// <summary>
/// Confere os nomes dos arquivos de um torrent antes de baixar. Torrents de filme ou música
/// que trazem um programa junto são o jeito mais comum de espalhar vírus por BitTorrent.
/// </summary>
public static class FileRisk
{
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".com", ".scr", ".pif",
        ".cpl", ".dll", ".sys", ".jar", ".apk", ".xapk", ".dmg", ".pkg", ".app", ".deb", ".rpm", ".appimage", ".run",
    };

    private static readonly HashSet<string> Scripts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".sh",
        ".command", ".reg", ".scf", ".inf", ".msc", ".gadget",
    };

    private static readonly HashSet<string> Shortcuts = new(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".desktop", ".webloc" };

    private static readonly HashSet<string> Macros = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".pptm", ".potm", ".ppam", ".sldm",
    };

    /// <summary>Extensões que um golpe imita antes da extensão real.</summary>
    private static readonly HashSet<string> Decoys = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".mpg", ".mpeg", ".mp3", ".flac", ".m4a", ".wav",
        ".jpg", ".jpeg", ".png", ".gif", ".pdf", ".doc", ".docx", ".txt", ".srt", ".epub", ".zip", ".rar", ".iso",
    };

    /// <summary>Caracteres que invertem ou escondem texto: "filmexe.mp4" pode ser "filme‮mp4.exe".</summary>
    private static readonly char[] Hidden = ['‮', '‭', '‎', '‏', '⁦', '⁧', '⁨', '⁩'];

    /// <summary>O risco de um nome de arquivo, ou null se for um tipo comum de mídia, documento ou pacote.</summary>
    public static (RiskKind Kind, string Reason)? Assess(string fileName)
    {
        if (fileName.IndexOfAny(Hidden) >= 0)
            return (RiskKind.Disguised, "O nome tem caracteres invisíveis que podem esconder a extensão real.");

        var extension = Path.GetExtension(fileName);
        var kind = Programs.Contains(extension) ? RiskKind.Program
            : Scripts.Contains(extension) ? RiskKind.Script
            : Shortcuts.Contains(extension) ? RiskKind.Shortcut
            : Macros.Contains(extension) ? RiskKind.Macro
            : (RiskKind?)null;
        if (kind is null)
            return null;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (Decoys.Contains(Path.GetExtension(stem.TrimEnd())) || stem.EndsWith("  ", StringComparison.Ordinal))
            return (RiskKind.Disguised, $"Parece {Path.GetExtension(stem.TrimEnd()).TrimStart('.').ToUpperInvariant() switch { "" => "outro tipo", var x => x }}, mas é {extension.ToLowerInvariant()}: um programa disfarçado.");

        return kind switch
        {
            RiskKind.Program => (RiskKind.Program, $"Programa ({extension.ToLowerInvariant()}): só abra se confiar em quem publicou."),
            RiskKind.Script => (RiskKind.Script, $"Script ({extension.ToLowerInvariant()}): executa comandos no computador."),
            RiskKind.Shortcut => (RiskKind.Shortcut, $"Atalho ({extension.ToLowerInvariant()}): pode abrir qualquer programa ou site."),
            _ => (RiskKind.Macro, $"Documento com macros ({extension.ToLowerInvariant()}): pode rodar código ao abrir."),
        };
    }

    public static IReadOnlyList<RiskyFile> Assess(TorrentMetainfo torrent)
    {
        var risky = new List<RiskyFile>();
        for (var i = 0; i < torrent.Files.Count; i++)
        {
            var name = torrent.Files[i].Path[^1];
            if (Assess(name) is { } risk)
                risky.Add(new RiskyFile(i, name, risk.Kind, risk.Reason));
        }
        return risky;
    }

    /// <summary>
    /// Um programa no meio de filmes, músicas ou fotos: quase sempre é golpe (o "codec" ou
    /// "player" que vem junto). Um torrent de software com um instalador é normal.
    /// </summary>
    public static bool IsSuspicious(TorrentMetainfo torrent, IReadOnlyList<RiskyFile> risky)
    {
        if (risky.Any(r => r.Kind == RiskKind.Disguised))
            return true;
        if (!risky.Any(r => r.Kind is RiskKind.Program or RiskKind.Script or RiskKind.Shortcut))
            return false;
        var media = torrent.Files.Count(f => Decoys.Contains(Path.GetExtension(f.Path[^1]))
                                             && !Path.GetExtension(f.Path[^1]).Equals(".zip", StringComparison.OrdinalIgnoreCase)
                                             && !Path.GetExtension(f.Path[^1]).Equals(".rar", StringComparison.OrdinalIgnoreCase)
                                             && !Path.GetExtension(f.Path[^1]).Equals(".iso", StringComparison.OrdinalIgnoreCase));
        var mediaBytes = torrent.Files.Where(f => Decoys.Contains(Path.GetExtension(f.Path[^1]))).Sum(f => f.Length);
        return media > 0 && mediaBytes > torrent.TotalLength / 2;
    }
}
