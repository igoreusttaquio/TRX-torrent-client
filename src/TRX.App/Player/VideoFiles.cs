using System;
using System.IO;
using System.Linq;
using TRX.Core.Torrents;

namespace TRX.App.Player;

public static class VideoFiles
{
    private static readonly string[] Extensions =
        [".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".wmv", ".flv", ".ogv", ".mpg", ".mpeg", ".ts", ".m2ts"];

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>O maior vídeo do torrent (o filme, não o trailer nem a amostra), ou -1.</summary>
    public static int FindMainVideo(TorrentMetainfo torrent)
        => torrent.Files
            .Select((file, index) => (file, index))
            .Where(x => IsVideo(x.file.Path[^1]))
            .OrderByDescending(x => x.file.Length)
            .Select(x => x.index)
            .DefaultIfEmpty(-1)
            .First();
}
