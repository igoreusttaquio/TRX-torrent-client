using System.Collections.Generic;
using System.Threading.Tasks;

namespace TRX.App.Services;

/// <summary>O que os ViewModels precisam da janela, sem conhecer o Avalonia.</summary>
public interface IWindowService
{
    Task<IReadOnlyList<string>> PickTorrentFilesAsync();
    Task<string?> PickFolderAsync(string? startFolder);
    Task OpenFolderAsync(string path);

    /// <summary>Abre o player para um arquivo do torrent. Devolve uma mensagem de erro, ou null.</summary>
    string? OpenPlayer(TRX.Core.Downloads.ManagedDownload download, int fileIndex);
}
