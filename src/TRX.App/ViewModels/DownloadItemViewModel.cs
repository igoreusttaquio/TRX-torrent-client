using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.App.Services;
using TRX.Core.Downloads;

namespace TRX.App.ViewModels;

/// <summary>Uma linha da lista de downloads. <see cref="Refresh"/> é chamado uma vez por segundo.</summary>
public partial class DownloadItemViewModel : ViewModelBase
{
    private readonly DownloadManager _manager;
    private readonly IWindowService _window;
    private long _lastBytes = -1;
    private DateTime _lastTime;
    private double _speed;

    public DownloadItemViewModel(ManagedDownload download, DownloadManager manager, IWindowService window)
    {
        Download = download;
        _manager = manager;
        _window = window;
        Name = download.Torrent.Name;
        Refresh();
    }

    public ManagedDownload Download { get; }
    public string Name { get; }

    /// <summary>Velocidade de download suavizada, em bytes por segundo.</summary>
    public double Speed => _speed;

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial string SizeText { get; set; } = "";
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string SpeedText { get; set; } = "";
    [ObservableProperty] public partial string PeersText { get; set; } = "";
    [ObservableProperty] public partial string RemainingText { get; set; } = "";
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty] public partial bool IsCompleted { get; set; }
    [ObservableProperty] public partial bool IsFailed { get; set; }
    [ObservableProperty] public partial bool IsDownloading { get; set; }

    public void Refresh()
    {
        var status = Download.GetStatus();
        UpdateSpeed(status);

        Progress = status.Progress * 100;
        ProgressText = Format.Percent(status.Progress);
        SizeText = status.State == DownloadState.Completed
            ? Format.Bytes(status.TotalBytes)
            : $"{Format.Bytes(status.BytesVerified)} de {Format.Bytes(status.TotalBytes)}";

        IsRunning = Download.IsRunning;
        IsCompleted = status.State == DownloadState.Completed;
        IsFailed = status.State == DownloadState.Failed;
        IsPaused = !IsRunning && !IsCompleted;
        IsDownloading = status.State == DownloadState.Downloading;

        StatusText = status.State switch
        {
            DownloadState.Checking => "Conferindo arquivos " + Format.Percent(status.CheckProgress),
            DownloadState.Downloading when status.ConnectedPeers == 0 => "Procurando peers",
            DownloadState.Downloading => "Baixando",
            DownloadState.Completed => "Concluído",
            DownloadState.Failed => "Erro: " + (Download.Error ?? "falha desconhecida"),
            _ => "Pausado",
        };

        SpeedText = IsDownloading ? "↓ " + Format.Speed(_speed) : "";
        PeersText = IsDownloading ? $"{status.ConnectedPeers} {(status.ConnectedPeers == 1 ? "peer" : "peers")}" : "";
        var left = status.TotalBytes - status.BytesVerified;
        RemainingText = IsDownloading && _speed > 1024 && left > 0
            ? Format.Remaining(TimeSpan.FromSeconds(left / _speed)) + " restantes"
            : "";
    }

    private void UpdateSpeed(DownloadStatus status)
    {
        var now = DateTime.UtcNow;
        if (!Download.IsRunning || _lastBytes < 0 || status.BytesReceived < _lastBytes)
        {
            _speed = 0;
        }
        else
        {
            var seconds = Math.Max(0.001, (now - _lastTime).TotalSeconds);
            var instant = (status.BytesReceived - _lastBytes) / seconds;
            _speed = _speed == 0 ? instant : 0.6 * _speed + 0.4 * instant; // suaviza os saltos
        }
        _lastBytes = status.BytesReceived;
        _lastTime = now;
    }

    [RelayCommand]
    private async Task PauseAsync()
    {
        await _manager.PauseAsync(Download);
        Refresh();
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        await _manager.ResumeAsync(Download);
        Refresh();
    }

    [RelayCommand]
    private Task RemoveAsync() => _manager.RemoveAsync(Download, deleteFiles: false);

    [RelayCommand]
    private Task RemoveWithFilesAsync() => _manager.RemoveAsync(Download, deleteFiles: true);

    [RelayCommand]
    private Task OpenFolderAsync() => _window.OpenFolderAsync(Download.ContentPath);
}
