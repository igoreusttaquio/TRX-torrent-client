using System.Collections.Generic;
using System.Threading.Tasks;

namespace TRX.App.Services;

/// <summary>O que os ViewModels precisam da janela, sem conhecer o Avalonia.</summary>
public interface IWindowService
{
    Task<IReadOnlyList<string>> PickTorrentFilesAsync();
    Task<string?> PickFolderAsync(string? startFolder);
    Task OpenFolderAsync(string path);
}
