namespace TRX.Core.Downloads;

public enum DownloadState
{
    Checking,
    Downloading,
    Paused,
    Completed,
    Stopped,
    Failed,
}

/// <summary>Uma foto do download para a interface. A velocidade é calculada por quem lê.</summary>
public sealed record DownloadStatus(
    DownloadState State,
    int PiecesHave,
    int PiecesTotal,
    long BytesVerified,
    long TotalBytes,
    long BytesReceived,
    int ConnectedPeers,
    int KnownPeers,
    string? LastTrackerError)
{
    public double Progress => TotalBytes == 0 ? 1 : (double)BytesVerified / TotalBytes;
}
