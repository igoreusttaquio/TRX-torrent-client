using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Storage;

/// <summary>
/// Grava e lê pedaços no disco. Um pedaço pode atravessar vários arquivos: cada
/// arquivo ocupa o intervalo [Offset, Offset + Length) do fluxo contínuo do torrent.
/// Arquivos não escolhidos nunca são criados: se um pedaço escolhido também cai num deles,
/// o pedaço inteiro vai para <c>.trx-partes</c> (escondida), de onde é lido para enviar a
/// outros peers e de onde sai para o arquivo de verdade se ele for escolhido depois.
/// </summary>
public sealed class TorrentStorage : IDisposable
{
    private readonly TorrentMetainfo _torrent;
    private readonly string[] _paths;
    private readonly SafeFileHandle?[] _handles;
    private readonly bool[] _writable;
    private readonly bool[] _marked;
    private readonly object _handleLock = new();
    private volatile bool[] _skipped;

    public TorrentStorage(TorrentMetainfo torrent, string downloadDirectory)
    {
        _torrent = torrent;
        DownloadDirectory = Path.GetFullPath(downloadDirectory);
        _paths = torrent.Files.Select(f => ResolvePath(DownloadDirectory, f)).ToArray();
        _handles = new SafeFileHandle?[_paths.Length];
        _writable = new bool[_paths.Length];
        _marked = new bool[_paths.Length];
        _skipped = new bool[_paths.Length];
        PartsDirectory = PartsDirectoryFor(DownloadDirectory, torrent.InfoHash);
    }

    public string DownloadDirectory { get; }

    /// <summary>Onde ficam os pedaços que tocam arquivos não escolhidos.</summary>
    public string PartsDirectory { get; }

    public static string PartsDirectoryFor(string downloadDirectory, InfoHash hash)
        => Path.Combine(Path.GetFullPath(downloadDirectory), PartsFolder, hash.ToHex());

    public const string PartsFolder = ".trx-partes";

    private string PartPath(int piece) => Path.Combine(PartsDirectory, piece + ".part");

    /// <summary>
    /// Troca os arquivos escolhidos. Os pedaços guardados à parte que tocam um arquivo
    /// que voltou a ser escolhido são gravados nele; os que não tocam mais nenhum
    /// arquivo deixado de fora saem de <see cref="PartsDirectory"/>.
    /// </summary>
    public void SetSelection(Downloads.FileSelection selection)
    {
        var skipped = new bool[_paths.Length];
        for (var i = 0; i < skipped.Length; i++)
            skipped[i] = !selection.IsWanted(i);
        _skipped = skipped;
        if (!Directory.Exists(PartsDirectory))
            return;

        foreach (var part in Directory.EnumerateFiles(PartsDirectory, "*.part"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(part), out var piece) || piece < 0 || piece >= _torrent.PieceCount)
                continue;
            var data = File.ReadAllBytes(part);
            if (data.Length != _torrent.GetPieceSize(piece))
            {
                File.Delete(part);
                continue;
            }
            var touchesSkipped = false;
            foreach (var (file, fileOffset, dataOffset, length) in Spans(piece))
            {
                if (skipped[file])
                    touchesSkipped = true;
                else
                    RandomAccess.Write(GetHandle(file, write: true), data.AsSpan(dataOffset, length), fileOffset);
            }
            if (!touchesSkipped)
                File.Delete(part);
        }
        DeletePartsIfEmpty();
    }

    /// <summary>Apaga os pedaços guardados à parte (ao tirar o download da lista).</summary>
    public static void DeleteParts(string downloadDirectory, InfoHash hash)
    {
        var dir = PartsDirectoryFor(downloadDirectory, hash);
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            var root = Path.GetDirectoryName(dir)!;
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void DeletePartsIfEmpty()
    {
        if (Directory.Exists(PartsDirectory) && !Directory.EnumerateFileSystemEntries(PartsDirectory).Any())
            DeleteParts(DownloadDirectory, _torrent.InfoHash);
    }

    private bool TouchesSkipped(int piece)
    {
        var skipped = _skipped;
        foreach (var (file, _, _, _) in Spans(piece))
            if (skipped[file])
                return true;
        return false;
    }

    private async Task WritePartAsync(int piece, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(PartsDirectory))
        {
            Directory.CreateDirectory(PartsDirectory);
            var root = new DirectoryInfo(Path.GetDirectoryName(PartsDirectory)!);
            if (OperatingSystem.IsWindows())
                root.Attributes |= FileAttributes.Hidden;
        }
        var path = PartPath(piece);
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, data.ToArray(), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Caminho absoluto de cada arquivo do torrent, na mesma ordem de <c>Files</c>.</summary>
    public IReadOnlyList<string> FilePaths => _paths;

    /// <summary>Cria as pastas e os arquivos vazios (arquivos de 0 bytes nunca recebem dados).</summary>
    public void CreateFiles()
    {
        for (var i = 0; i < _paths.Length; i++)
        {
            if (_skipped[i])
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(_paths[i])!);
            if (_torrent.Files[i].Length == 0)
                File.Create(_paths[i]).Dispose();
        }
    }

    public async Task WritePieceAsync(int pieceIndex, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (data.Length != _torrent.GetPieceSize(pieceIndex))
            throw new ArgumentException("O tamanho dos dados não bate com o do pedaço.", nameof(data));

        var skipped = _skipped;
        var toPart = false;
        foreach (var (file, fileOffset, dataOffset, length) in Spans(pieceIndex))
        {
            if (skipped[file])
            {
                toPart = true;
                continue;
            }
            var handle = GetHandle(file, write: true);
            await RandomAccess.WriteAsync(handle, data.Slice(dataOffset, length), fileOffset, cancellationToken)
                .ConfigureAwait(false);
        }
        if (toPart)
            await WritePartAsync(pieceIndex, data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lê o pedaço inteiro. Devolve null se algum arquivo dele ainda não existir ou for curto.</summary>
    public async Task<byte[]?> ReadPieceAsync(int pieceIndex, CancellationToken cancellationToken)
    {
        var part = PartPath(pieceIndex);
        if (File.Exists(part))
        {
            var stored = await File.ReadAllBytesAsync(part, cancellationToken).ConfigureAwait(false);
            if (stored.Length == _torrent.GetPieceSize(pieceIndex))
                return stored;
        }
        var buffer = new byte[_torrent.GetPieceSize(pieceIndex)];
        foreach (var (file, fileOffset, dataOffset, length) in Spans(pieceIndex))
        {
            if (!File.Exists(_paths[file]))
                return null;
            var handle = GetHandle(file, write: false);
            var read = await RandomAccess.ReadAsync(handle, buffer.AsMemory(dataOffset, length), fileOffset, cancellationToken)
                .ConfigureAwait(false);
            if (read < length)
                return null;
        }
        return buffer;
    }

    /// <summary>Lê um trecho de um pedaço que já está no disco (para enviar a outro peer).</summary>
    public async Task ReadBlockAsync(int pieceIndex, int begin, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var pieceSize = _torrent.GetPieceSize(pieceIndex);
        if (begin < 0 || begin + (long)buffer.Length > pieceSize)
            throw new ArgumentOutOfRangeException(nameof(begin), "O trecho passa do fim do pedaço.");

        if (TouchesSkipped(pieceIndex) && File.Exists(PartPath(pieceIndex)))
        {
            await using var stream = new FileStream(PartPath(pieceIndex), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous);
            stream.Position = begin;
            await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            return;
        }

        var blockStart = begin;
        var blockEnd = begin + buffer.Length;
        foreach (var (file, fileOffset, dataOffset, length) in Spans(pieceIndex))
        {
            var from = Math.Max(blockStart, dataOffset);
            var to = Math.Min(blockEnd, dataOffset + length);
            if (from >= to)
                continue;

            var target = buffer.Slice(from - blockStart, to - from);
            int read;
            try
            {
                read = await RandomAccess.ReadAsync(GetHandle(file, write: false), target,
                    fileOffset + (from - dataOffset), cancellationToken).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // CloseFiles rodou no meio (ao completar): abre de novo e tenta mais uma vez.
                read = await RandomAccess.ReadAsync(GetHandle(file, write: false), target,
                    fileOffset + (from - dataOffset), cancellationToken).ConfigureAwait(false);
            }
            if (read < target.Length)
                throw new IOException($"O arquivo '{_paths[file]}' é menor do que deveria.");
        }
    }

    /// <summary>
    /// Confere sem ler os dados se os arquivos no disco são grandes o bastante para
    /// os pedaços marcados. Usado para confiar num bitfield salvo e pular a conferência.
    /// </summary>
    public bool FilesCover(Bitfield have)
    {
        var sizes = new long?[_paths.Length];
        for (var piece = 0; piece < have.Length; piece++)
        {
            if (!have[piece])
                continue;
            if (File.Exists(PartPath(piece)))
                continue;
            foreach (var (file, fileOffset, _, length) in Spans(piece))
            {
                sizes[file] ??= File.Exists(_paths[file]) ? new FileInfo(_paths[file]).Length : -1;
                if (sizes[file] < fileOffset + length)
                    return false;
            }
        }
        return true;
    }

    public bool VerifyPiece(int pieceIndex, ReadOnlySpan<byte> data)
        => data.Length == _torrent.GetPieceSize(pieceIndex)
           && SHA1.HashData(data).AsSpan().SequenceEqual(_torrent.GetPieceHash(pieceIndex));

    /// <summary>Confere o que já está no disco, para retomar um download.</summary>
    public async Task<Bitfield> CheckExistingAsync(IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var have = new Bitfield(_torrent.PieceCount);
        for (var i = 0; i < _torrent.PieceCount; i++)
        {
            var data = await ReadPieceAsync(i, cancellationToken).ConfigureAwait(false);
            if (data is not null && VerifyPiece(i, data))
                have[i] = true;
            progress?.Report(i + 1);
        }
        return have;
    }

    /// <summary>Os trechos de arquivo que formam o pedaço.</summary>
    private IEnumerable<(int File, long FileOffset, int DataOffset, int Length)> Spans(int pieceIndex)
    {
        var start = (long)pieceIndex * _torrent.PieceLength;
        var end = start + _torrent.GetPieceSize(pieceIndex);
        var files = _torrent.Files;

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var fileEnd = file.Offset + file.Length;
            if (file.Length == 0 || fileEnd <= start)
                continue;
            if (file.Offset >= end)
                break;

            var from = Math.Max(start, file.Offset);
            var to = Math.Min(end, fileEnd);
            yield return (i, from - file.Offset, (int)(from - start), (int)(to - from));
        }
    }

    /// <summary>
    /// Abre o arquivo sob demanda. Só pede escrita quando precisa: um arquivo aberto
    /// só para leitura (semeando) não impede outros programas, como um player, de abri-lo.
    /// </summary>
    private SafeFileHandle GetHandle(int file, bool write)
    {
        lock (_handleLock)
        {
            if (_handles[file] is { IsClosed: false } handle && (_writable[file] || !write))
                return handle;

            _handles[file]?.Dispose();
            if (write)
                Directory.CreateDirectory(Path.GetDirectoryName(_paths[file])!);
            _handles[file] = File.OpenHandle(
                _paths[file],
                write ? FileMode.OpenOrCreate : FileMode.Open,
                write ? FileAccess.ReadWrite : FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, // o player do streaming lê enquanto gravamos
                FileOptions.Asynchronous | FileOptions.RandomAccess);
            _writable[file] = write;
            if (write && !_marked[file])
            {
                // Marca da internet: o Windows confere o arquivo antes de rodar ou abrir com macros.
                Security.ZoneIdentifier.Mark(_paths[file]);
                _marked[file] = true;
            }
            return _handles[file]!;
        }
    }

    /// <summary>
    /// Monta o caminho final, trocando caracteres que o sistema não aceita e
    /// garantindo que ele fica dentro da pasta de download.
    /// </summary>
    internal static string ResolvePath(string root, TorrentFile file)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var parts = file.Path.Select(segment =>
        {
            var chars = segment.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            var clean = new string(chars).TrimEnd(' ', '.'); // o Windows remove espaço e ponto no fim
            if (clean.Length == 0 || clean is "." or "..")
                return "_";
            return OperatingSystem.IsWindows() && IsReservedWindowsName(clean) ? clean + "_" : clean;
        });

        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            throw new TorrentFormatException($"O arquivo '{file.RelativePath}' ficaria fora da pasta de download.");
        return full;
    }

    /// <summary>CON, NUL, COM1 e afins não podem ser nomes de arquivo no Windows, nem com extensão.</summary>
    private static bool IsReservedWindowsName(string name)
    {
        var stem = name.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
               || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]));
    }

    /// <summary>Fecha os arquivos abertos. Eles são reabertos se houver nova leitura ou escrita.</summary>
    public void CloseFiles()
    {
        lock (_handleLock)
        {
            for (var i = 0; i < _handles.Length; i++)
            {
                _handles[i]?.Dispose();
                _handles[i] = null;
                _writable[i] = false;
            }
        }
    }

    public void Dispose() => CloseFiles();
}
