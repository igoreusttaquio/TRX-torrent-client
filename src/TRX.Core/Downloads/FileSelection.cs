using TRX.Core.Peers;
using TRX.Core.Security;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// Quais arquivos do torrent baixar. Imutável: mudar a escolha cria outra seleção.
/// Um pedaço é baixado se toca algum arquivo escolhido; o resto do pedaço que cai num
/// arquivo não escolhido vai para um arquivo à parte (veja <see cref="Storage.TorrentStorage"/>).
/// </summary>
public sealed class FileSelection
{
    private readonly bool[] _skipped;

    private FileSelection(TorrentMetainfo torrent, bool[] skipped)
    {
        Torrent = torrent;
        _skipped = skipped;
        Pieces = new Bitfield(torrent.PieceCount);
        for (var i = 0; i < skipped.Length; i++)
        {
            var file = torrent.Files[i];
            if (skipped[i] || file.Length == 0)
                continue;
            WantedBytes += file.Length;
            var first = (int)(file.Offset / torrent.PieceLength);
            var last = (int)((file.Offset + file.Length - 1) / torrent.PieceLength);
            for (var p = first; p <= last; p++)
                Pieces[p] = true;
        }
        SkippedCount = skipped.Count(s => s);
    }

    /// <summary>Todos os arquivos.</summary>
    public static FileSelection All(TorrentMetainfo torrent) => new(torrent, new bool[torrent.Files.Count]);

    /// <summary>Todos menos os índices em <paramref name="skipped"/> (índices inválidos são ignorados).</summary>
    public static FileSelection Except(TorrentMetainfo torrent, IEnumerable<int>? skipped)
    {
        var flags = new bool[torrent.Files.Count];
        foreach (var index in skipped ?? [])
            if (index >= 0 && index < flags.Length)
                flags[index] = true;
        return new FileSelection(torrent, flags);
    }

    /// <summary>
    /// A escolha de quando o torrent é adicionado: um nome disfarçado (<c>filme.mp4.exe</c>)
    /// nunca vem marcado; num torrent suspeito (programa no meio de um filme), nenhum
    /// programa, script, atalho ou macro vem marcado. Se isso deixaria o torrent vazio,
    /// baixa tudo (é um torrent de programa, e o usuário vê o aviso).
    /// </summary>
    public static FileSelection Default(TorrentMetainfo torrent)
    {
        var risky = FileRisk.Assess(torrent);
        if (risky.Count == 0)
            return All(torrent);
        var suspicious = FileRisk.IsSuspicious(torrent, risky);
        var skipped = risky.Where(r => suspicious || r.Kind == RiskKind.Disguised).Select(r => r.Index).ToList();
        var selection = Except(torrent, skipped);
        return selection.WantedBytes == 0 && torrent.TotalLength > 0 ? All(torrent) : selection;
    }

    public TorrentMetainfo Torrent { get; }

    /// <summary>Os pedaços que precisam ser baixados.</summary>
    public Bitfield Pieces { get; }

    /// <summary>Soma do tamanho dos arquivos escolhidos.</summary>
    public long WantedBytes { get; }

    public int SkippedCount { get; }
    public bool IsAll => SkippedCount == 0;

    public bool IsWanted(int file) => !_skipped[file];

    public IReadOnlyList<int> Skipped => [.. Enumerable.Range(0, _skipped.Length).Where(i => _skipped[i])];

    public FileSelection With(int file, bool wanted)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(file);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(file, _skipped.Length);
        if (_skipped[file] == !wanted)
            return this;
        var flags = (bool[])_skipped.Clone();
        flags[file] = !wanted;
        return new FileSelection(Torrent, flags);
    }

    public FileSelection WithAll(bool wanted)
    {
        var flags = new bool[_skipped.Length];
        if (!wanted)
            Array.Fill(flags, true);
        return new FileSelection(Torrent, flags);
    }

    /// <summary>Já temos todos os pedaços que importam.</summary>
    public bool IsComplete(Bitfield have)
    {
        for (var i = 0; i < have.Length; i++)
            if (Pieces[i] && !have[i])
                return false;
        return true;
    }

    /// <summary>Bytes dos arquivos escolhidos que já estão conferidos (para a barra de progresso).</summary>
    public long VerifiedBytes(Bitfield have)
    {
        if (IsAll)
        {
            long all = 0;
            for (var i = 0; i < have.Length; i++)
                if (have[i])
                    all += Torrent.GetPieceSize(i);
            return all;
        }

        long total = 0;
        var pieceLength = Torrent.PieceLength;
        for (var f = 0; f < _skipped.Length; f++)
        {
            var file = Torrent.Files[f];
            if (_skipped[f] || file.Length == 0)
                continue;
            var end = file.Offset + file.Length;
            for (var p = (int)(file.Offset / pieceLength); p <= (int)((end - 1) / pieceLength); p++)
            {
                if (!have[p])
                    continue;
                var pieceStart = (long)p * pieceLength;
                total += Math.Min(end, pieceStart + Torrent.GetPieceSize(p)) - Math.Max(file.Offset, pieceStart);
            }
        }
        return total;
    }
}
