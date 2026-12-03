namespace TRX.Core.Torrents;

/// <summary>O arquivo .torrent é bencode válido, mas não segue o formato do BEP 3.</summary>
public sealed class TorrentFormatException(string message) : FormatException(message);
