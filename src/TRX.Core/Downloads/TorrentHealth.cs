namespace TRX.Core.Downloads;

public enum HealthLevel
{
    /// <summary>Ainda não dá para dizer (parado, conferindo ou sem peers ainda).</summary>
    Unknown,
    Fast,
    Good,
    Slow,
    /// <summary>Há pedaços que nenhum peer conectado tem.</summary>
    AtRisk,
}

/// <summary>A nota de saúde: um resumo de seeds e disponibilidade para quem não entende de torrent.</summary>
public sealed record TorrentHealth(HealthLevel Level, string Label, string Explanation)
{
    public static TorrentHealth Evaluate(DownloadStatus status, TorrentDetails details)
    {
        if (status.State is DownloadState.Completed or DownloadState.Seeding)
            return new(HealthLevel.Fast, "Completo", "Todos os pedaços estão com você.");
        if (status.State != DownloadState.Downloading)
            return new(HealthLevel.Unknown, "—", "A nota aparece enquanto o download está rodando.");
        if (details.Peers.Count == 0 || details.Availability.Length == 0)
            return new(HealthLevel.Unknown, "Procurando", "Procurando peers para avaliar.");

        var missing = 0;
        var orphans = 0;
        var minCopies = int.MaxValue;
        for (var i = 0; i < details.Pieces.Length; i++)
        {
            if (details.Pieces[i] == PieceState.Have)
                continue;
            missing++;
            var copies = details.Availability[i];
            if (copies == 0)
                orphans++;
            minCopies = Math.Min(minCopies, copies);
        }
        if (missing == 0)
            return new(HealthLevel.Fast, "Completo", "Todos os pedaços estão com você.");

        var seeds = details.ConnectedSeeds;
        var seedsText = seeds == 1 ? "1 seed conectado" : $"{seeds} seeds conectados";
        if (orphans > 0)
            return new(HealthLevel.AtRisk, "Pode não terminar",
                $"{orphans} {(orphans == 1 ? "pedaço não tem" : "pedaços não têm")} cópia em nenhum peer conectado. " +
                "Ele só termina se aparecer alguém com essa parte.");
        if (seeds >= 3 && minCopies >= 3)
            return new(HealthLevel.Fast, "Rápido",
                $"{seedsText} e cada pedaço que falta tem pelo menos {minCopies} cópias.");
        if (seeds >= 1 || minCopies >= 2)
            return new(HealthLevel.Good, "Bom",
                $"{seedsText}; cada pedaço que falta tem pelo menos {minCopies} {(minCopies == 1 ? "cópia" : "cópias")}.");
        return new(HealthLevel.Slow, "Lento",
            $"Nenhum seed conectado e alguns pedaços têm só {minCopies} cópia. Deve terminar, mas devagar.");
    }
}
