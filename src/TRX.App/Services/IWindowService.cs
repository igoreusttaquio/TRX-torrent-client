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
    /// <paramref name="closed"/> é chamado quando a janela do player fecha.
    string? OpenPlayer(TRX.Core.Downloads.ManagedDownload download, int fileIndex, System.Action? closed = null);

    /// <summary>Copia um texto para a área de transferência.</summary>
    Task CopyAsync(string text);

    /// <summary>O texto da área de transferência, ou null.</summary>
    Task<string?> PasteAsync();

    /// <summary>Abre um endereço no navegador.</summary>
    Task OpenUrlAsync(System.Uri url);
}
