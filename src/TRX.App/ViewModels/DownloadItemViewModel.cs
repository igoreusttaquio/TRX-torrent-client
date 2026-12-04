using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.App.Player;
using TRX.App.Services;
using TRX.Core.Downloads;

namespace TRX.App.ViewModels;

/// <summary>Uma linha da lista de downloads. <see cref="Refresh"/> é chamado uma vez por segundo.</summary>
public partial class DownloadItemViewModel : ViewModelBase
{
    /// <summary>Amostras guardadas: 5 minutos, para o gráfico do painel de detalhes.</summary>
    public const int HistorySeconds = 300;

    private readonly DownloadManager _manager;
    private readonly IWindowService _window;
    private readonly int _videoIndex;
    private long _lastBytes = -1;
    private long _lastSent = -1;
    private DateTime _lastTime;
    private double _speed;
    private double _uploadSpeed;
    private int _playersOpen;

    public DownloadItemViewModel(ManagedDownload download, DownloadManager manager, IWindowService window)
    {
        Download = download;
        _manager = manager;
        _window = window;
        Name = download.Torrent.Name;
        _videoIndex = VideoFiles.FindMainVideo(download.Torrent);
        KindIcon = Icon(_videoIndex >= 0 ? "IconFilm"
            : download.Torrent.Name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? "IconDisc"
            : download.Torrent.IsMultiFile ? "IconFolder"
            : "IconFile");
        _risky = TRX.Core.Security.FileRisk.Assess(download.Torrent);
        IsSuspicious = TRX.Core.Security.FileRisk.IsSuspicious(download.Torrent, _risky);
        Refresh();
    }

    private readonly System.Collections.Generic.IReadOnlyList<TRX.Core.Security.RiskyFile> _risky;

    /// <summary>O torrent traz programas, scripts, atalhos ou macros.</summary>
    public bool HasRisk => _risky.Count > 0;

    /// <summary>Programa no meio de mídia ou extensão disfarçada: quase sempre golpe.</summary>
    public bool IsSuspicious { get; }

    public bool IsRiskNotice => HasRisk && !IsSuspicious;
    public string RiskLabel => IsSuspicious ? "SUSPEITO" : _risky.Count == 1 ? "1 PROGRAMA" : $"{_risky.Count} PROGRAMAS";

    public string RiskTip
    {
        get
        {
            if (!HasRisk)
                return "";
            var first = _risky.FirstOrDefault(r => r.Kind == TRX.Core.Security.RiskKind.Disguised) ?? _risky[0];
            var head = IsSuspicious
                ? "Cuidado: este torrent parece mídia, mas traz um programa. É o golpe mais comum em torrents. Não abra esse arquivo."
                : "Este torrent traz arquivos que executam código. Só abra se confiar em quem publicou.";
            var more = _risky.Count > 1 ? $"\n…e mais {_risky.Count - 1}." : "";
            var selection = Download.Selection;
            var skipped = _risky.All(r => !selection.IsWanted(r.Index))
                ? "\n\nEsses arquivos estão desmarcados e não vão ser baixados. Para baixar mesmo assim, marque na aba Arquivos."
                : "";
            return $"{head}\n\n{first.Name}: {first.Reason}{more}{skipped}";
        }
    }

    /// <summary>Todos os arquivos de risco estão fora do download.</summary>
    public bool RiskSkipped => HasRisk && _risky.All(r => !Download.Selection.IsWanted(r.Index));

    /// <summary>Motivo do risco de um arquivo, ou null.</summary>
    public string? RiskReason(int index) => _risky.FirstOrDefault(r => r.Index == index)?.Reason;

    public ManagedDownload Download { get; }
    public string Name { get; }
    public Geometry? KindIcon { get; }

    /// <summary>Velocidade de download suavizada, em bytes por segundo.</summary>
    public double Speed => _speed;

    /// <summary>Velocidade de upload suavizada, em bytes por segundo.</summary>
    public double UploadSpeed => _uploadSpeed;

    public SpeedHistory DownloadHistory { get; } = new(HistorySeconds);
    public SpeedHistory UploadHistory { get; } = new(HistorySeconds);

    /// <summary>O torrent tem um vídeo que dá para assistir enquanto baixa.</summary>
    public bool HasVideo => _videoIndex >= 0;

    /// <summary>A última foto dos detalhes (peers, pedaços), lida junto com o status.</summary>
    public TorrentDetails? Details { get; private set; }

    public DownloadStatus Status { get; private set; } = null!;

    /// <summary>Mensagem de erro para a janela principal mostrar (por exemplo, player indisponível).</summary>
    public event Action<string>? ErrorRaised;

    public void ReportError(string message) => ErrorRaised?.Invoke(message);

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial string SizeText { get; set; } = "";

    /// <summary>"3 de 4 arquivos" quando parte do torrent ficou de fora; vazio se baixa tudo.</summary>
    [ObservableProperty] public partial string SelectionText { get; set; } = "";
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string DownText { get; set; } = "";
    [ObservableProperty] public partial string UpText { get; set; } = "";
    [ObservableProperty] public partial string PeersText { get; set; } = "";
    [ObservableProperty] public partial string RatioText { get; set; } = "";
    [ObservableProperty] public partial string EtaText { get; set; } = "";
    [ObservableProperty] public partial string HealthText { get; set; } = "";
    [ObservableProperty] public partial string HealthExplanation { get; set; } = "";
    [ObservableProperty] public partial HealthLevel Health { get; set; }
    [ObservableProperty] public partial bool HasHealth { get; set; }
    [ObservableProperty] public partial bool IsHealthFast { get; set; }
    [ObservableProperty] public partial bool IsHealthGood { get; set; }
    [ObservableProperty] public partial bool IsHealthSlow { get; set; }
    [ObservableProperty] public partial bool IsHealthRisk { get; set; }
    [ObservableProperty] public partial double[] Spark { get; set; } = [];
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty] public partial bool IsCompleted { get; set; }
    [ObservableProperty] public partial bool IsFailed { get; set; }
    [ObservableProperty] public partial bool IsChecking { get; set; }
    [ObservableProperty] public partial bool IsDownloading { get; set; }
    [ObservableProperty] public partial bool IsSeeding { get; set; }
    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial string ToggleTip { get; set; } = "Pausar";

    /// <summary>Para o filtro da barra lateral.</summary>
    public string Category => IsDownloading || IsChecking ? "down"
        : IsSeeding ? "seed"
        : IsCompleted ? "done"
        : "paused";

    public void Refresh()
    {
        var status = Download.GetStatus();
        Status = status;
        Details = Download.GetDetails();
        UpdateSpeed(status);

        Progress = status.Progress * 100;
        ProgressText = status.Progress >= 1 ? "100%" : Format.Percent(status.Progress);
        SizeText = status.Progress >= 1
            ? Format.Bytes(status.TotalBytes)
            : $"{Format.Bytes(status.BytesVerified)} de {Format.Bytes(status.TotalBytes)}";

        var selection = Download.Selection;
        var files = Download.Torrent.Files.Count;
        SelectionText = selection.IsAll ? "" : $"{files - selection.SkippedCount} de {files} arquivos";

        IsRunning = Download.IsRunning;
        IsChecking = status.State == DownloadState.Checking;
        IsDownloading = status.State == DownloadState.Downloading;
        IsSeeding = status.State == DownloadState.Seeding;
        IsFailed = status.State == DownloadState.Failed;
        IsCompleted = !IsRunning && status.State == DownloadState.Completed;
        IsPaused = !IsRunning && !IsCompleted;
        ToggleTip = IsRunning ? (IsSeeding ? "Parar de semear" : "Pausar") : (IsCompleted ? "Voltar a semear" : "Retomar");

        StatusText = status.State switch
        {
            DownloadState.Checking => "Conferindo " + Format.Percent(status.CheckProgress),
            DownloadState.Downloading when status.ConnectedPeers == 0 => "Procurando peers",
            DownloadState.Downloading => "Baixando",
            DownloadState.Completed => "Concluído",
            DownloadState.Seeding => "Semeando",
            DownloadState.Failed => "Erro",
            _ => "Pausado",
        };

        DownText = "↓ " + (IsRunning ? Format.Speed(_speed) : "—");
        UpText = "↑ " + (IsRunning ? Format.Speed(_uploadSpeed) : "—");

        var details = Details!;
        if (!IsRunning || IsChecking)
            PeersText = "";
        else if (IsSeeding)
            PeersText = $"{status.ConnectedPeers} {(status.ConnectedPeers == 1 ? "peer conectado" : "peers conectados")}";
        else
        {
            var seeds = details.ConnectedSeeds;
            var others = status.ConnectedPeers - seeds;
            PeersText = $"{seeds} {(seeds == 1 ? "seed" : "seeds")} · {others} {(others == 1 ? "peer" : "peers")}";
        }
        RatioText = "Ratio " + Format.Ratio(Download.Ratio);

        var left = status.TotalBytes - status.BytesVerified;
        EtaText = IsFailed ? Download.Error ?? "Falha desconhecida"
            : IsDownloading && _speed > 1024 && left > 0 ? Format.Remaining(TimeSpan.FromSeconds(left / _speed)) + " restantes"
            : IsDownloading ? ""
            : IsSeeding ? "Semeando há " + Format.Duration(details.ActiveTime)
            : "Adicionado em " + Format.Date(Download.AddedAt);

        var health = TorrentHealth.Evaluate(status, details);
        Health = health.Level;
        HealthText = health.Label;
        HealthExplanation = health.Explanation;
        HasHealth = IsDownloading && health.Level != HealthLevel.Unknown;
        IsHealthFast = health.Level == HealthLevel.Fast;
        IsHealthGood = health.Level == HealthLevel.Good;
        IsHealthSlow = health.Level == HealthLevel.Slow;
        IsHealthRisk = health.Level == HealthLevel.AtRisk;

        DownloadHistory.Push(_speed);
        UploadHistory.Push(_uploadSpeed);
        Spark = (IsSeeding ? UploadHistory : DownloadHistory).Last(40);
        OnPropertyChanged(nameof(Category));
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

    private static Geometry? Icon(string key)
        => Application.Current?.TryGetResource(key, null, out var value) == true ? value as Geometry : null;

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (Download.IsRunning)
            await _manager.PauseAsync(Download);
        else
            await _manager.ResumeAsync(Download);
        Refresh();
    }

    [RelayCommand]
    private Task RemoveAsync() => _manager.RemoveAsync(Download, deleteFiles: false);

    [RelayCommand]
    private Task RemoveWithFilesAsync() => _manager.RemoveAsync(Download, deleteFiles: true);

    [RelayCommand]
    private void Watch() => WatchFile(_videoIndex);

    /// <summary>Abre o player num arquivo do torrent (o principal, ou um da aba Arquivos).</summary>
    public void WatchFile(int fileIndex)
    {
        if (fileIndex < 0)
            return;
        if (_window.OpenPlayer(Download, fileIndex, () =>
            {
                _playersOpen = Math.Max(0, _playersOpen - 1);
                IsPlaying = _playersOpen > 0;
            }) is { } error)
        {
            ErrorRaised?.Invoke(error);
            return;
        }
        _playersOpen++;
        IsPlaying = true;
        Refresh();
    }

    [RelayCommand]
    private Task OpenFolderAsync()
        => _window.OpenFolderAsync(Download.Torrent.IsMultiFile ? Download.ContentPath : Download.DownloadDirectory);

    [RelayCommand]
    private Task CopyMagnetAsync() => _window.CopyAsync(Download.Torrent.ToMagnetLink());

    [RelayCommand]
    private Task CopyInfoHashAsync() => _window.CopyAsync(Download.Torrent.InfoHash.ToHex());

    public string FolderPath => Download.Torrent.IsMultiFile ? Download.ContentPath : Path.Combine(Download.DownloadDirectory);

    public bool IsVideoFile(int index) => VideoFiles.IsVideo(Download.Torrent.Files[index].Path.Last());
}
