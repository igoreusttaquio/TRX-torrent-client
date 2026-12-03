using System.Globalization;
using System.Text;

namespace TRX.Core.Trackers;

/// <summary>Faz anúncios a trackers HTTP e HTTPS (BEP 3), pedindo a lista compacta de peers.</summary>
public sealed class HttpTrackerClient(HttpClient httpClient)
{
    /// <summary>Respostas maiores que isso são recusadas.</summary>
    public const int MaxResponseBytes = 2 * 1024 * 1024;

    public async Task<TrackerAnnounceResponse> AnnounceAsync(
        Uri announceUrl, TrackerAnnounceRequest request, CancellationToken cancellationToken = default)
    {
        if (announceUrl.Scheme is not ("http" or "https"))
            throw new ArgumentException("Só trackers http e https são suportados aqui.", nameof(announceUrl));

        var url = BuildAnnounceUrl(announceUrl, request);
        byte[] body;
        try
        {
            using var response = await httpClient
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw new TrackerException($"O tracker respondeu HTTP {(int)response.StatusCode}.");

            body = await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new TrackerException($"Não foi possível falar com o tracker: {e.Message}", e);
        }

        return TrackerResponseParser.Parse(body);
    }

    /// <summary>Monta a URL do anúncio, preservando a query que o tracker já tiver.</summary>
    public static Uri BuildAnnounceUrl(Uri announceUrl, TrackerAnnounceRequest request)
    {
        if (request.PeerId.Length != PeerId.Length)
            throw new ArgumentException($"O peer id precisa ter {PeerId.Length} bytes.", nameof(request));

        var query = new StringBuilder(announceUrl.Query.TrimStart('?'));
        void Add(string name, string value)
        {
            if (query.Length > 0)
                query.Append('&');
            query.Append(name).Append('=').Append(value);
        }

        Add("info_hash", PercentEncode(request.InfoHash.Span));
        Add("peer_id", PercentEncode(request.PeerId));
        Add("port", request.Port.ToString(CultureInfo.InvariantCulture));
        Add("uploaded", request.Uploaded.ToString(CultureInfo.InvariantCulture));
        Add("downloaded", request.Downloaded.ToString(CultureInfo.InvariantCulture));
        Add("left", request.Left.ToString(CultureInfo.InvariantCulture));
        Add("compact", "1");
        if (request.Event != TrackerEvent.None)
            Add("event", request.Event.ToString().ToLowerInvariant());
        if (request.NumWant is { } numWant)
            Add("numwant", numWant.ToString(CultureInfo.InvariantCulture));
        if (request.TrackerId is { } trackerId)
            Add("trackerid", Uri.EscapeDataString(trackerId));

        return new UriBuilder(announceUrl) { Query = query.ToString() }.Uri;
    }

    /// <summary>Codifica bytes crus em %XX, deixando só os caracteres não reservados da RFC 3986.</summary>
    public static string PercentEncode(ReadOnlySpan<byte> bytes)
    {
        var builder = new StringBuilder(bytes.Length * 3);
        foreach (var b in bytes)
        {
            if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
                or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~')
                builder.Append((char)b);
            else
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
            throw new TrackerException("A resposta do tracker é grande demais.");

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new TrackerException("A resposta do tracker é grande demais.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
