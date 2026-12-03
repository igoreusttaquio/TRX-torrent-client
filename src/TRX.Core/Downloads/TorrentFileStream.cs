using TRX.Core.Storage;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// Lê um arquivo do torrent enquanto ele baixa. Cada leitura espera o pedaço necessário
/// chegar e ser conferido; a posição de leitura vira a prioridade do download (streaming).
/// </summary>
public sealed class TorrentFileStream : Stream
{
    private readonly ManagedDownload _download;
    private readonly TorrentFile _file;
    private readonly TorrentStorage _storage;
    private readonly CancellationTokenSource _disposed = new();
    private long _position;
    private int _lastPiece = -1;

    internal TorrentFileStream(ManagedDownload download, TorrentFile file)
    {
        _download = download;
        _file = file;
        _storage = new TorrentStorage(download.Torrent, download.DownloadDirectory);
        _download.SetStreamingPosition(file.Offset, FileEnd);
    }

    public TorrentFile File => _file;

    /// <summary>Fim do arquivo no torrent: a janela de streaming não passa daqui.</summary>
    private long FileEnd => _file.Offset + _file.Length;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _file.Length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _file.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        ArgumentOutOfRangeException.ThrowIfNegative(target, nameof(offset));
        _position = target;
        if (_position < _file.Length)
            _download.SetStreamingPosition(_file.Offset + _position, FileEnd);
        return _position;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position >= _file.Length || buffer.IsEmpty)
            return 0;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        var torrent = _download.Torrent;
        var offset = _file.Offset + _position;
        var piece = (int)(offset / torrent.PieceLength);
        var begin = (int)(offset - (long)piece * torrent.PieceLength);
        var count = (int)Math.Min(buffer.Length,
            Math.Min(torrent.GetPieceSize(piece) - begin, _file.Length - _position));

        if (piece != _lastPiece)
        {
            _download.SetStreamingPosition(offset, FileEnd); // a janela anda junto com a leitura
            _lastPiece = piece;
        }

        await _download.WaitForPieceAsync(piece, linked.Token).ConfigureAwait(false);
        await _storage.ReadBlockAsync(piece, begin, buffer[..count], linked.Token).ConfigureAwait(false);
        _position += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Leitura bloqueante, para players que leem da própria thread (como o LibVLC).</summary>
    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed.IsCancellationRequested)
        {
            _disposed.Cancel();
            _download.ClearStreaming();
            _storage.Dispose();
            _disposed.Dispose();
        }
        base.Dispose(disposing);
    }
}
