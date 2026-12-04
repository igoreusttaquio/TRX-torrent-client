namespace TRX.Core.Trackers;

/// <summary>Anuncia a qualquer tracker que o TRX entende, escolhendo HTTP(S) ou UDP pelo endereço.</summary>
public sealed class TrackerClient(HttpClient? httpClient)
{
    private readonly HttpTrackerClient? _http = httpClient is null ? null : new HttpTrackerClient(httpClient);
    private readonly UdpTrackerClient _udp = new();

    public static bool Supports(Uri url) => url.Scheme is "http" or "https" or "udp";

    public Task<TrackerAnnounceResponse> AnnounceAsync(Uri url, TrackerAnnounceRequest request, CancellationToken cancellationToken = default) =>
        url.Scheme switch
        {
            "udp" => _udp.AnnounceAsync(url, request, cancellationToken),
            "http" or "https" when _http is not null => _http.AnnounceAsync(url, request, cancellationToken),
            "http" or "https" => throw new TrackerException("Trackers HTTP estão desligados."),
            _ => throw new TrackerException($"Tipo de tracker não suportado: {url.Scheme}."),
        };
}
