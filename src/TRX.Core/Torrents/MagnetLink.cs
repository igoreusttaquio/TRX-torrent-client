using System.Net;
using System.Web;

namespace TRX.Core.Torrents;

/// <summary>Um link magnet (BEP 9): o info hash e, opcionalmente, nome, tamanho, trackers e peers.</summary>
public sealed record MagnetLink(
    InfoHash InfoHash,
    string? DisplayName,
    long? Size,
    IReadOnlyList<Uri> Trackers,
    IReadOnlyList<IPEndPoint> Peers)
{
    /// <summary>Nome para mostrar enquanto os metadados não chegam.</summary>
    public string Title => DisplayName is { Length: > 0 } name ? name : InfoHash.ToHex();

    public static bool LooksLikeMagnet(string text)
        => text.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);

    public static MagnetLink Parse(string text)
    {
        text = text.Trim();
        if (!LooksLikeMagnet(text))
            throw new TorrentFormatException("O texto não é um link magnet.");

        InfoHash? hash = null;
        string? name = null;
        long? size = null;
        var trackers = new List<Uri>();
        var peers = new List<IPEndPoint>();

        foreach (var part in text[(text.IndexOf('?') + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = part[..equals].ToLowerInvariant();
            var value = HttpUtility.UrlDecode(part[(equals + 1)..]);
            // Chaves numeradas ("tr.1", "xt.1") valem como as simples.
            if (key.IndexOf('.') is var dot and > 0)
                key = key[..dot];

            switch (key)
            {
                case "xt" when hash is null && value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase):
                    hash = ParseHash(value["urn:btih:".Length..]);
                    break;
                case "dn":
                    name = value;
                    break;
                case "xl" when long.TryParse(value, out var length) && length >= 0:
                    size = length;
                    break;
                case "tr" when Uri.TryCreate(value, UriKind.Absolute, out var tracker)
                               && tracker.Scheme is "http" or "https" or "udp":
                    trackers.Add(tracker);
                    break;
                case "x.pe" or "x" when IPEndPoint.TryParse(value, out var peer) && peer.Port > 0:
                    peers.Add(peer);
                    break;
            }
        }

        return new MagnetLink(
            hash ?? throw new TorrentFormatException("O link magnet não tem um info hash de BitTorrent (xt=urn:btih:...)."),
            name, size, trackers.Distinct().ToList(), peers);
    }

    private static InfoHash ParseHash(string text)
    {
        try
        {
            return text.Length switch
            {
                40 => InfoHash.FromHex(text),
                32 => new InfoHash(Base32(text)),
                _ => throw new TorrentFormatException("Info hash do magnet com tamanho inválido."),
            };
        }
        catch (FormatException)
        {
            throw new TorrentFormatException("Info hash do magnet inválido.");
        }
    }

    /// <summary>Base32 (RFC 4648), usado por links magnet antigos.</summary>
    private static byte[] Base32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new byte[text.Length * 5 / 8];
        int buffer = 0, bits = 0, index = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            var value = alphabet.IndexOf(c);
            if (value < 0)
                throw new FormatException();
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes[index++] = (byte)(buffer >> (bits - 8));
                bits -= 8;
            }
        }
        return bytes;
    }
}
