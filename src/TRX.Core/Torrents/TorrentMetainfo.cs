using System.Buffers;
using TRX.Core.Bencode;

namespace TRX.Core.Torrents;

/// <summary>O conteúdo de um arquivo .torrent (BEP 3, com announce-list do BEP 12).</summary>
public sealed class TorrentMetainfo
{
    public const int PieceHashLength = 20;

    private readonly byte[] _pieceHashes;
    private byte[] _infoBytes = [];

    private TorrentMetainfo(
        InfoHash infoHash, string name, long pieceLength, byte[] pieceHashes,
        IReadOnlyList<TorrentFile> files, bool isMultiFile, bool isPrivate,
        IReadOnlyList<IReadOnlyList<Uri>> trackers, string? comment, string? createdBy,
        DateTimeOffset? creationDate)
    {
        InfoHash = infoHash;
        Name = name;
        PieceLength = pieceLength;
        _pieceHashes = pieceHashes;
        Files = files;
        IsMultiFile = isMultiFile;
        IsPrivate = isPrivate;
        Trackers = trackers;
        Comment = comment;
        CreatedBy = createdBy;
        CreationDate = creationDate;
        TotalLength = files.Sum(f => f.Length);
    }

    public InfoHash InfoHash { get; }

    /// <summary>Os bytes originais do dicionário <c>info</c> (o que os peers trocam no BEP 9).</summary>
    public ReadOnlyMemory<byte> InfoBytes => _infoBytes;

    /// <summary>Nome do arquivo (torrent simples) ou da pasta (vários arquivos).</summary>
    public string Name { get; }

    public long PieceLength { get; }
    public int PieceCount => _pieceHashes.Length / PieceHashLength;
    public long TotalLength { get; }

    public IReadOnlyList<TorrentFile> Files { get; }
    public bool IsMultiFile { get; }
    public bool IsPrivate { get; }

    /// <summary>
    /// Trackers em camadas (BEP 12). Sem announce-list, é uma camada só com o announce.
    /// Só entram URLs http, https e udp.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Uri>> Trackers { get; }

    /// <summary>Link magnet (BEP 9) com o nome, o tamanho e os trackers, para compartilhar.</summary>
    public string ToMagnetLink()
    {
        var builder = new System.Text.StringBuilder("magnet:?xt=urn:btih:").Append(InfoHash.ToHex());
        builder.Append("&dn=").Append(Uri.EscapeDataString(Name));
        builder.Append("&xl=").Append(TotalLength);
        foreach (var tracker in Trackers.SelectMany(t => t).Distinct())
            builder.Append("&tr=").Append(Uri.EscapeDataString(tracker.ToString()));
        return builder.ToString();
    }

    public string? Comment { get; }
    public string? CreatedBy { get; }
    public DateTimeOffset? CreationDate { get; }

    /// <summary>SHA-1 esperado do pedaço <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> GetPieceHash(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PieceCount);
        return _pieceHashes.AsSpan(index * PieceHashLength, PieceHashLength);
    }

    /// <summary>Tamanho do pedaço <paramref name="index"/>; o último costuma ser menor.</summary>
    public long GetPieceSize(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PieceCount);
        return index == PieceCount - 1
            ? TotalLength - (long)index * PieceLength
            : PieceLength;
    }

    /// <summary>
    /// Monta um arquivo .torrent a partir do dicionário <c>info</c> recebido de peers (magnet),
    /// com os trackers do link. Confere se o SHA-1 bate com <paramref name="expected"/>.
    /// </summary>
    public static byte[] BuildTorrentFile(ReadOnlySpan<byte> info, InfoHash expected, IEnumerable<Uri> trackers)
    {
        if (InfoHash.Compute(info) != expected)
            throw new TorrentFormatException("Os metadados recebidos não batem com o info hash do link.");

        var tiers = trackers.Distinct().Select(t => (BValue)new BList([new BString(t.ToString())])).ToList();
        var output = new System.Buffers.ArrayBufferWriter<byte>();
        output.Write("d"u8);
        if (tiers.Count > 0)
        {
            output.Write("8:announce"u8);
            BencodeEncoder.Write(output, ((BList)tiers[0])[0]);
            output.Write("13:announce-list"u8);
            BencodeEncoder.Write(output, new BList(tiers));
        }
        output.Write("4:info"u8);
        output.Write(info); // os bytes originais: reencodar poderia mudar o hash
        output.Write("e"u8);
        return output.WrittenSpan.ToArray();
    }

    public static async Task<TorrentMetainfo> LoadAsync(string path, CancellationToken cancellationToken = default)
        => Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));

    public static TorrentMetainfo Parse(byte[] data)
    {
        BDictionary root;
        try
        {
            root = BencodeDecoder.DecodeDictionary(data);
        }
        catch (BencodeException e)
        {
            throw new TorrentFormatException($"O arquivo não é um .torrent válido: {e.Message}");
        }

        var info = root.Get<BDictionary>("info")
                   ?? throw new TorrentFormatException("Falta o dicionário 'info'.");

        var name = ReadText(info, "name.utf-8") ?? ReadText(info, "name")
                   ?? throw new TorrentFormatException("Falta o campo 'name'.");
        ValidatePathSegment(name);

        var pieceLength = info.Get<BInteger>("piece length")?.Value
                          ?? throw new TorrentFormatException("Falta o campo 'piece length'.");
        if (pieceLength <= 0)
            throw new TorrentFormatException("'piece length' precisa ser positivo.");

        var pieces = info.Get<BString>("pieces")
                     ?? throw new TorrentFormatException("Falta o campo 'pieces'.");
        if (pieces.Length == 0 || pieces.Length % PieceHashLength != 0)
            throw new TorrentFormatException("'pieces' precisa ter um múltiplo de 20 bytes.");

        var (files, isMultiFile) = ReadFiles(info, name);
        var totalLength = files.Sum(f => f.Length);
        var pieceCount = pieces.Length / PieceHashLength;
        var expectedPieces = totalLength == 0 ? 0 : (totalLength + pieceLength - 1) / pieceLength;
        if (expectedPieces != pieceCount)
            throw new TorrentFormatException(
                $"O torrent tem {pieceCount} hashes de pedaço, mas o tamanho pede {expectedPieces}.");

        var creationDate = root.Get<BInteger>("creation date")?.Value is { } seconds
                           && seconds >= 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : (DateTimeOffset?)null;

        var metainfo = new TorrentMetainfo(
            InfoHash.Compute(info.Raw.Span),
            name,
            pieceLength,
            pieces.Span.ToArray(),
            files,
            isMultiFile,
            isPrivate: info.Get<BInteger>("private")?.Value == 1,
            ReadTrackers(root),
            ReadText(root, "comment"),
            ReadText(root, "created by"),
            creationDate);
        metainfo._infoBytes = info.Raw.ToArray();
        return metainfo;
    }

    private static (List<TorrentFile> Files, bool IsMultiFile) ReadFiles(BDictionary info, string name)
    {
        if (info.Get<BInteger>("length") is { } length)
        {
            if (length.Value < 0)
                throw new TorrentFormatException("'length' não pode ser negativo.");
            return ([new TorrentFile([name], length.Value, 0)], false);
        }

        var list = info.Get<BList>("files")
                   ?? throw new TorrentFormatException("O torrent precisa de 'length' ou de 'files'.");
        if (list.Count == 0)
            throw new TorrentFormatException("'files' está vazio.");

        var files = new List<TorrentFile>(list.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long offset = 0;

        foreach (var item in list)
        {
            if (item is not BDictionary entry)
                throw new TorrentFormatException("Item de 'files' não é um dicionário.");

            var fileLength = entry.Get<BInteger>("length")?.Value
                             ?? throw new TorrentFormatException("Arquivo sem 'length'.");
            if (fileLength < 0)
                throw new TorrentFormatException("Arquivo com 'length' negativo.");

            var pathList = entry.Get<BList>("path.utf-8") ?? entry.Get<BList>("path");
            if (pathList is null || pathList.Count == 0)
                throw new TorrentFormatException("Arquivo sem 'path'.");

            var path = new List<string>(pathList.Count + 1) { name };
            foreach (var segment in pathList)
            {
                var text = (segment as BString)?.Text
                           ?? throw new TorrentFormatException("Parte de 'path' não é texto.");
                ValidatePathSegment(text);
                path.Add(text);
            }

            // Sistemas como Windows e macOS não diferenciam maiúsculas: dois iguais sobrescreveriam.
            if (!seen.Add(string.Join('/', path)))
                throw new TorrentFormatException($"Arquivo repetido: {string.Join('/', path)}");

            files.Add(new TorrentFile(path, fileLength, offset));
            offset = checked(offset + fileLength);
        }

        return (files, true);
    }

    /// <summary>
    /// Barra nomes que escapariam da pasta de download ou que o sistema não aceita.
    /// </summary>
    private static void ValidatePathSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or ".."
            || segment.IndexOfAny(['/', '\\', '\0', ':']) >= 0
            || Path.IsPathRooted(segment))
            throw new TorrentFormatException($"Nome de arquivo inseguro no torrent: '{segment}'");
    }

    private static IReadOnlyList<IReadOnlyList<Uri>> ReadTrackers(BDictionary root)
    {
        var tiers = new List<IReadOnlyList<Uri>>();

        if (root.Get<BList>("announce-list") is { } announceList)
        {
            foreach (var tierValue in announceList)
            {
                if (tierValue is not BList tier)
                    continue;
                var urls = tier.OfType<BString>()
                    .Select(s => TryParseTracker(s.Text))
                    .OfType<Uri>()
                    .Distinct()
                    .ToList();
                if (urls.Count > 0)
                    tiers.Add(urls);
            }
        }

        if (tiers.Count == 0 && TryParseTracker(ReadText(root, "announce")) is { } announce)
            tiers.Add([announce]);

        return tiers;
    }

    private static Uri? TryParseTracker(string? text)
        => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri)
           && uri.Scheme is "http" or "https" or "udp"
            ? uri
            : null;

    private static string? ReadText(BDictionary dictionary, string key) => dictionary.Get<BString>(key)?.Text;
}
