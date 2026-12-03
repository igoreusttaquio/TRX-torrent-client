using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.App.Services;
using TRX.Core.Downloads;
using TRX.Core.Torrents;

namespace TRX.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly DownloadManager _manager;
    private readonly IWindowService _window;
    private readonly DispatcherTimer _timer;
    private DispatcherTimer? _messageTimer;

    public MainViewModel(DownloadManager manager, IWindowService window)
    {
        _manager = manager;
        _window = window;

        foreach (var download in manager.Downloads)
            Downloads.Add(CreateItem(download));
        manager.DownloadAdded += (_, d) => Dispatcher.UIThread.Post(() => OnAdded(d));
        manager.DownloadRemoved += (_, d) => Dispatcher.UIThread.Post(() => OnRemoved(d));

        DownloadFolder = manager.DefaultDownloadDirectory;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
        Refresh();
    }

    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = [];

    [ObservableProperty] public partial bool IsEmpty { get; set; } = true;
    [ObservableProperty] public partial string DownloadFolder { get; set; }
    [ObservableProperty] public partial string SummaryText { get; set; } = "";
    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>Nome curto da pasta para o botão do topo.</summary>
    public string DownloadFolderName => Path.GetFileName(DownloadFolder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name
        ? name
        : DownloadFolder;

    partial void OnDownloadFolderChanged(string value) => OnPropertyChanged(nameof(DownloadFolderName));

    [RelayCommand]
    private async Task AddTorrentAsync()
    {
        var files = await _window.PickTorrentFilesAsync();
        await AddFilesAsync(files);
    }

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        var folder = await _window.PickFolderAsync(DownloadFolder);
        if (folder is null)
            return;
        _manager.DefaultDownloadDirectory = folder;
        DownloadFolder = folder;
        await _manager.SaveAsync();
    }

    [RelayCommand]
    private void DismissMessage() => Message = null;

    /// <summary>Carrega a lista salva e adiciona os .torrent recebidos na abertura.</summary>
    public async Task InitializeAsync(IReadOnlyList<string> torrentFiles)
    {
        try
        {
            await _manager.LoadAsync();
            DownloadFolder = _manager.DefaultDownloadDirectory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Não deu para ler a lista de downloads salva: " + e.Message);
        }
        await AddFilesAsync(torrentFiles);
    }

    /// <summary>Adiciona arquivos vindos do seletor, de arrastar e soltar ou da linha de comando.</summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                await _manager.AddAsync(path);
            }
            catch (Exception e) when (e is TorrentFormatException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }
        if (errors.Count > 0)
            ShowMessage(errors.Count == 1
                ? "Não deu para abrir " + errors[0]
                : "Não deu para abrir alguns arquivos:\n" + string.Join("\n", errors));
    }

    private void ShowMessage(string text)
    {
        Message = text;
        _messageTimer?.Stop();
        _messageTimer = new DispatcherTimer(TimeSpan.FromSeconds(8), DispatcherPriority.Background, (_, _) =>
        {
            Message = null;
            _messageTimer?.Stop();
        });
        _messageTimer.Start();
    }

    private void OnAdded(ManagedDownload download)
    {
        if (Downloads.Any(d => d.Download == download))
            return;
        Downloads.Insert(0, CreateItem(download));
        Refresh();
    }

    private DownloadItemViewModel CreateItem(ManagedDownload download)
    {
        var item = new DownloadItemViewModel(download, _manager, _window);
        item.ErrorRaised += ShowMessage;
        return item;
    }

    private void OnRemoved(ManagedDownload download)
    {
        var item = Downloads.FirstOrDefault(d => d.Download == download);
        if (item is not null)
            Downloads.Remove(item);
        Refresh();
    }

    private void Refresh()
    {
        foreach (var item in Downloads)
            item.Refresh();

        IsEmpty = Downloads.Count == 0;
        var downloading = Downloads.Count(d => d.IsDownloading);
        var seeding = Downloads.Count(d => d.IsSeeding);
        var count = Downloads.Count == 1 ? "1 download" : $"{Downloads.Count} downloads";
        var parts = new List<string>();
        if (downloading > 0 || seeding > 0)
            parts.Add($"↓ {Format.Speed(Downloads.Sum(d => d.Speed))}  ↑ {Format.Speed(Downloads.Sum(d => d.UploadSpeed))}");
        if (downloading > 0)
            parts.Add($"{downloading} baixando");
        if (seeding > 0)
            parts.Add($"{seeding} semeando");
        parts.Add(count);
        SummaryText = string.Join(" · ", parts);
    }
}
