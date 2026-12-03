namespace TRX.Core.Downloads;

public enum DownloadState
{
    Checking,
    Downloading,
    Paused,
    Completed,
    /// <summary>Completo e enviando dados a quem pede.</summary>
    Seeding,
    Stopped,
    Failed,
}

/// <summary>
/// Uma foto do download para a interface. A velocidade é calculada por quem lê.
/// <see cref="CheckProgress"/> vai de 0 a 1 enquanto o estado é <see cref="DownloadState.Checking"/>.
/// </summary>
public sealed record DownloadStatus(
    DownloadState State,
    int PiecesHave,
    int PiecesTotal,
    long BytesVerified,
    long TotalBytes,
    long BytesReceived,
    int ConnectedPeers,
    int KnownPeers,
    string? LastTrackerError,
    double CheckProgress = 0,
    long BytesSent = 0)
{
    public double Progress => TotalBytes == 0 ? 1 : (double)BytesVerified / TotalBytes;
}
