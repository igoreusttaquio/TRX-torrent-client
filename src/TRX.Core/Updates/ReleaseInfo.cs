using System.Text.Json;

namespace TRX.Core.Updates;

public sealed record ReleaseAsset(string Name, Uri DownloadUrl, long Size);

/// <summary>Uma versão publicada no GitHub Releases.</summary>
public sealed record ReleaseInfo(
    Version Version, string Tag, string Title, string Notes, Uri PageUrl, DateTimeOffset? PublishedAt,
    IReadOnlyList<ReleaseAsset> Assets)
{
    public ReleaseAsset? FindAsset(string name)
        => Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lê a resposta de <c>GET /repos/{dono}/{repo}/releases/latest</c>.</summary>
    public static ReleaseInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? throw new FormatException("Release sem tag.");
        var version = ParseVersion(tag) ?? throw new FormatException($"A tag '{tag}' não é uma versão (ex.: v1.2.3).");
        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var list))
            foreach (var asset in list.EnumerateArray())
                if (asset.GetProperty("name").GetString() is { } name
                    && Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url)
                    && (url.Scheme == Uri.UriSchemeHttps || url.IsLoopback)) // http só no próprio PC (testes)
                    assets.Add(new ReleaseAsset(name, url, asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0));

        return new ReleaseInfo(
            version, tag,
            root.TryGetProperty("name", out var title) && title.GetString() is { Length: > 0 } t ? t : tag,
            root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
            new Uri(root.GetProperty("html_url").GetString()!),
            root.TryGetProperty("published_at", out var published) && published.ValueKind == JsonValueKind.String
                ? published.GetDateTimeOffset() : null,
            assets);
    }

    /// <summary>"v1.2.3", "1.2" ou "v1.2.3-beta" (o sufixo é ignorado). Null se não for versão.</summary>
    public static Version? ParseVersion(string text)
    {
        text = text.Trim().TrimStart('v', 'V');
        var end = text.IndexOfAny(['-', '+']);
        if (end >= 0)
            text = text[..end];
        if (!Version.TryParse(text, out var version))
            return null;
        // 1.2 e 1.2.0 são a mesma versão.
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }
}
