using System.Net;
using TRX.Core.Torrents;

namespace TRX.Core.Trackers;

public enum TrackerEvent
{
    None,
    Started,
    Stopped,
    Completed,
}

/// <summary>Os parâmetros de um anúncio ao tracker (BEP 3).</summary>
public sealed record TrackerAnnounceRequest(
    InfoHash InfoHash,
    byte[] PeerId,
    int Port,
    long Uploaded,
    long Downloaded,
    long Left,
    TrackerEvent Event = TrackerEvent.None,
    int? NumWant = null,
    string? TrackerId = null);

/// <summary>A resposta de um tracker que aceitou o anúncio.</summary>
public sealed record TrackerAnnounceResponse(
    TimeSpan Interval,
    TimeSpan? MinInterval,
    int? Seeders,
    int? Leechers,
    IReadOnlyList<IPEndPoint> Peers,
    string? TrackerId,
    string? WarningMessage);

/// <summary>O tracker respondeu com erro, ou a resposta não pôde ser entendida.</summary>
public sealed class TrackerException(string message, Exception? innerException = null)
    : Exception(message, innerException);
