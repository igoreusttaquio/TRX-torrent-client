using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace TRX.App.Services;

public sealed class WindowService(TopLevel topLevel) : IWindowService
{
    private static readonly FilePickerFileType TorrentFiles = new("Arquivos torrent")
    {
        Patterns = ["*.torrent"],
        MimeTypes = ["application/x-bittorrent"],
    };

    public async Task<IReadOnlyList<string>> PickTorrentFilesAsync()
    {
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Adicionar .torrent",
            AllowMultiple = true,
            FileTypeFilter = [TorrentFiles, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string? startFolder)
    {
        var start = startFolder is not null && Directory.Exists(startFolder)
            ? await topLevel.StorageProvider.TryGetFolderFromPathAsync(startFolder)
            : null;
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pasta para os downloads",
            SuggestedStartLocation = start,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public string? OpenPlayer(TRX.Core.Downloads.ManagedDownload download, int fileIndex, Action? closed = null)
    {
        try
        {
            var model = new TRX.App.Player.PlayerViewModel(download, fileIndex);
            var player = new TRX.App.Player.PlayerWindow(model);
            if (closed is not null)
                player.Closed += (_, _) => closed();
            player.Show();
            return null;
        }
        catch (Exception e) when (e is LibVLCSharp.Shared.VLCException or DllNotFoundException or InvalidOperationException)
        {
            return "Não deu para abrir o player (LibVLC): " + e.Message;
        }
    }

    public async Task CopyAsync(string text)
    {
        if (topLevel.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    public async Task<string?> PasteAsync()
        => topLevel.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;

    public async Task OpenFolderAsync(string path)
    {
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (folder is not null && Directory.Exists(folder))
            await topLevel.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }

    public async Task OpenUrlAsync(Uri url)
    {
        if (url.Scheme == Uri.UriSchemeHttps)
            await topLevel.Launcher.LaunchUriAsync(url);
    }
}
