using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Storage;

/// <summary>
/// Grava e lê pedaços no disco. Um pedaço pode atravessar vários arquivos: cada
/// arquivo ocupa o intervalo [Offset, Offset + Length) do fluxo contínuo do torrent.
/// </summary>
public sealed class TorrentStorage : IDisposable
{
    private readonly TorrentMetainfo _torrent;
    private readonly string[] _paths;
    private readonly SafeFileHandle?[] _handles;
    private readonly object _handleLock = new();

    public TorrentStorage(TorrentMetainfo torrent, string downloadDirectory)
    {
        _torrent = torrent;
        DownloadDirectory = Path.GetFullPath(downloadDirectory);
        _paths = torrent.Files.Select(f => ResolvePath(DownloadDirectory, f)).ToArray();
        _handles = new SafeFileHandle?[_paths.Length];
    }

    public string DownloadDirectory { get; }

    /// <summary>Caminho absoluto de cada arquivo do torrent, na mesma ordem de <c>Files</c>.</summary>
    public IReadOnlyList<string> FilePaths => _paths;

    /// <summary>Cria as pastas e os arquivos vazios (arquivos de 0 bytes nunca recebem dados).</summary>
    public void CreateFiles()
    {
        for (var i = 0; i < _paths.Length; i++)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_paths[i])!);
            if (_torrent.Files[i].Length == 0)
                File.Create(_paths[i]).Dispose();
        }
    }

    public async Task WritePieceAsync(int pieceIndex, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (data.Length != _torrent.GetPieceSize(pieceIndex))
            throw new ArgumentException("O tamanho dos dados não bate com o do pedaço.", nameof(data));

        foreach (var (file, fileOffset, dataOffset, length) in Spans(pieceIndex))
        {
            var handle = GetHandle(file, write: true);
            await RandomAccess.WriteAsync(handle, data.Slice(dataOffset, length), fileOffset, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Lê o pedaço inteiro. Devolve null se algum arquivo dele ainda não existir ou for curto.</summary>
    public async Task<byte[]?> ReadPieceAsync(int pieceIndex, CancellationToken cancellationToken)
    {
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

    private SafeFileHandle GetHandle(int file, bool write)
    {
        lock (_handleLock)
        {
            if (_handles[file] is { IsClosed: false } handle)
                return handle;

            Directory.CreateDirectory(Path.GetDirectoryName(_paths[file])!);
            _handles[file] = File.OpenHandle(
                _paths[file],
                write ? FileMode.OpenOrCreate : FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite, // o player do streaming lê enquanto gravamos
                FileOptions.Asynchronous | FileOptions.RandomAccess);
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
            }
        }
    }

    public void Dispose() => CloseFiles();
}
