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
    private long _lastSent = -1;
    private DateTime _lastTime;
    private double _speed;
    private double _uploadSpeed;
    private readonly int _videoIndex;

    public DownloadItemViewModel(ManagedDownload download, DownloadManager manager, IWindowService window)
    {
        Download = download;
        _manager = manager;
        _window = window;
        Name = download.Torrent.Name;
        _videoIndex = TRX.App.Player.VideoFiles.FindMainVideo(download.Torrent);
        Refresh();
    }

    public ManagedDownload Download { get; }
    public string Name { get; }

    /// <summary>Velocidade de download suavizada, em bytes por segundo.</summary>
    public double Speed => _speed;

    /// <summary>Velocidade de upload suavizada, em bytes por segundo.</summary>
    public double UploadSpeed => _uploadSpeed;

    /// <summary>O torrent tem um vídeo que dá para assistir enquanto baixa.</summary>
    public bool HasVideo => _videoIndex >= 0;

    /// <summary>Mensagem de erro para a janela principal mostrar (por exemplo, player indisponível).</summary>
    public event Action<string>? ErrorRaised;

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
    [ObservableProperty] public partial bool IsSeeding { get; set; }
    [ObservableProperty] public partial bool ShowPlainStatus { get; set; }
    [ObservableProperty] public partial string UploadText { get; set; } = "";
    [ObservableProperty] public partial string PauseTip { get; set; } = "Pausar";
    [ObservableProperty] public partial string ResumeTip { get; set; } = "Retomar";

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
        IsSeeding = status.State == DownloadState.Seeding;
        ShowPlainStatus = !IsDownloading && !IsSeeding;
        PauseTip = IsSeeding ? "Parar de semear" : "Pausar";
        ResumeTip = IsCompleted ? "Voltar a semear" : "Retomar";

        StatusText = status.State switch
        {
            DownloadState.Checking => "Conferindo arquivos " + Format.Percent(status.CheckProgress),
            DownloadState.Downloading when status.ConnectedPeers == 0 => "Procurando peers",
            DownloadState.Downloading => "Baixando",
            DownloadState.Completed => "Concluído",
            DownloadState.Seeding => "Semeando",
            DownloadState.Failed => "Erro: " + (Download.Error ?? "falha desconhecida"),
            _ => "Pausado",
        };

        SpeedText = IsDownloading ? "↓ " + Format.Speed(_speed) : "";
        PeersText = IsRunning && status.State != DownloadState.Checking
            ? $"{status.ConnectedPeers} {(status.ConnectedPeers == 1 ? "peer" : "peers")}"
            : "";
        UploadText = IsRunning && (_uploadSpeed > 0 || IsSeeding) ? "↑ " + Format.Speed(_uploadSpeed) : "";
        var left = status.TotalBytes - status.BytesVerified;
        RemainingText = IsDownloading && _speed > 1024 && left > 0
            ? Format.Remaining(TimeSpan.FromSeconds(left / _speed)) + " restantes"
            : "";
    }

    private void UpdateSpeed(DownloadStatus status)
    {
        var now = DateTime.UtcNow;
        var seconds = Math.Max(0.001, (now - _lastTime).TotalSeconds);
        _speed = Smooth(_speed, _lastBytes, status.BytesReceived, seconds);
        _uploadSpeed = Smooth(_uploadSpeed, _lastSent, status.BytesSent, seconds);
        _lastBytes = status.BytesReceived;
        _lastSent = status.BytesSent;
        _lastTime = now;
    }

    private double Smooth(double previous, long lastBytes, long bytes, double seconds)
    {
        if (!Download.IsRunning || lastBytes < 0 || bytes < lastBytes)
            return 0;
        var instant = (bytes - lastBytes) / seconds;
        return previous == 0 ? instant : 0.6 * previous + 0.4 * instant; // suaviza os saltos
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
    private void Watch()
    {
        if (_videoIndex < 0)
            return;
        if (_window.OpenPlayer(Download, _videoIndex) is { } error)
            ErrorRaised?.Invoke(error);
        Refresh();
    }

    [RelayCommand]
    private Task OpenFolderAsync() => _window.OpenFolderAsync(Download.ContentPath);
}
