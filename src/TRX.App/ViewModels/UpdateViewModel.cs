using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.App.Services;
using TRX.Core.Updates;

namespace TRX.App.ViewModels;

public enum UpdateStage { None, Available, Downloading, Ready, Failed }

/// <summary>O cartão "versão nova disponível" e o botão de procurar no rodapé.</summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);
    private readonly UpdateService _service;
    private readonly Func<Uri, Task> _openUrl;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _download;
    private string? _installer;

    public UpdateViewModel(UpdateService service, Func<Uri, Task> openUrl)
    {
        _service = service;
        _openUrl = openUrl;
        _timer = new DispatcherTimer(CheckEvery, DispatcherPriority.Background, async (_, _) => await CheckAsync(manual: false));
    }

    public string CurrentText => "TRX " + Short(UpdateService.CurrentVersion);

    [ObservableProperty] public partial ReleaseInfo? Release { get; set; }
    [ObservableProperty] public partial UpdateStage Stage { get; set; }
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsChecking { get; set; }
    [ObservableProperty] public partial bool ShowNotes { get; set; }
    [ObservableProperty] public partial string? CheckResult { get; set; }

    public bool IsVisible => Stage != UpdateStage.None;
    public bool IsAvailable => Stage == UpdateStage.Available;
    public bool IsDownloading => Stage == UpdateStage.Downloading;
    public bool IsReady => Stage == UpdateStage.Ready;
    public bool IsFailed => Stage == UpdateStage.Failed;
    public bool CanInstallHere => UpdateService.AssetName is not null;
    public bool CanOnlyOpenPage => UpdateService.AssetName is null;
    public bool HasUpdate => Release is not null;

    public string Title => Release is null ? "" : $"TRX {Short(Release.Version)} disponível";

    public string Subtitle
    {
        get
        {
            if (Release is null)
                return "";
            var when = Release.PublishedAt is { } date ? " · publicada em " + date.ToLocalTime().ToString("dd/MM/yyyy") : "";
            var size = Release.FindAsset(UpdateService.AssetName ?? "") is { Size: > 0 } asset ? " · " + Format.Bytes(asset.Size) : "";
            return $"Você está na {Short(UpdateService.CurrentVersion)}{when}{size}";
        }
    }

    public string StatusText => Stage switch
    {
        UpdateStage.Downloading => $"Baixando e conferindo a assinatura… {Progress:P0}",
        UpdateStage.Ready => "Pronta. O TRX salva os downloads, fecha, instala e abre de novo.",
        UpdateStage.Failed => Error ?? "",
        _ => CanInstallHere
            ? "Assinada pelo projeto: o app confere a assinatura e o SHA-256 antes de instalar."
            : "Esta instalação não se atualiza sozinha. Baixe a versão nova na página do projeto.",
    };

    /// <summary>As notas da versão, sem a marcação do Markdown.</summary>
    public string Notes => Release is null ? "" : CleanNotes(Release.Notes);
    public bool HasNotes => Notes.Length > 0;

    /// <summary>Texto do botão do rodapé.</summary>
    public string FooterText => CheckResult ?? (HasUpdate ? $"Atualizar para {Short(Release!.Version)}" : CurrentText);

    public string FooterTip => HasUpdate ? "Ver a versão nova" : "Procurar atualização no GitHub";

    public string InstallText => IsFailed ? "Tentar de novo" : "Instalar";

    partial void OnCheckResultChanged(string? value) => OnPropertyChanged(nameof(FooterText));

    public void Start()
    {
        _service.CleanOldDownloads();
        // Espera o app abrir e os downloads começarem antes de ir à internet.
        DispatcherTimer.RunOnce(async () => await CheckAsync(manual: false), TimeSpan.FromSeconds(8));
        _timer.Start();
    }

    /// <summary>Clicar na versão no rodapé: procura agora, ou reabre o cartão.</summary>
    [RelayCommand]
    private async Task FooterAsync()
    {
        if (HasUpdate && Stage == UpdateStage.None)
        {
            Stage = UpdateStage.Available;
            return;
        }
        if (!HasUpdate)
            await CheckAsync(manual: true);
    }

    public async Task CheckAsync(bool manual)
    {
        if (IsChecking || Stage is UpdateStage.Downloading or UpdateStage.Ready)
            return;
        IsChecking = true;
        CheckResult = manual ? "Procurando atualização…" : null;
        try
        {
            var release = await _service.CheckAsync();
            if (release is null)
            {
                CheckResult = manual ? $"Você está na versão mais nova ({Short(UpdateService.CurrentVersion)})." : null;
                return;
            }
            var isNew = Release?.Version != release.Version;
            Release = release;
            CheckResult = null;
            // Avisa uma vez por versão; "Depois" esconde até a próxima.
            if (isNew || manual)
                Stage = UpdateStage.Available;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UpdateException)
        {
            CheckResult = manual ? "Não deu para procurar atualização: " + Describe(e) : null;
        }
        finally
        {
            IsChecking = false;
            if (manual && CheckResult is not null)
                DispatcherTimer.RunOnce(() => CheckResult = null, TimeSpan.FromSeconds(6));
        }
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (Release is null || !CanInstallHere)
            return;
        _download = new CancellationTokenSource();
        Progress = 0;
        Error = null;
        Stage = UpdateStage.Downloading;
        try
        {
            _installer = await _service.DownloadAsync(Release, new Progress<double>(p => Progress = p), _download.Token);
            Stage = UpdateStage.Ready;
        }
        catch (OperationCanceledException) when (_download.IsCancellationRequested)
        {
            Stage = UpdateStage.Available;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UpdateException or System.IO.IOException
                                      or UnauthorizedAccessException)
        {
            Error = Describe(e);
            Stage = UpdateStage.Failed;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _download?.Cancel();

    /// <summary>"Fechar e atualizar".</summary>
    [RelayCommand]
    private void CloseAndUpdate()
    {
        if (_installer is not null)
            _service.RequestCloseForUpdate(_installer);
    }

    [RelayCommand]
    private void Later()
    {
        _download?.Cancel();
        Stage = UpdateStage.None;
        ShowNotes = false;
    }

    [RelayCommand]
    private void ToggleNotes() => ShowNotes = !ShowNotes;

    [RelayCommand]
    private Task OpenPageAsync() => _openUrl(Release?.PageUrl ?? _service.ReleasesPage);

    partial void OnStageChanged(UpdateStage value)
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(InstallText));
    }

    partial void OnProgressChanged(double value) => OnPropertyChanged(nameof(StatusText));

    partial void OnReleaseChanged(ReleaseInfo? value)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(FooterTip));
    }

    private static string Describe(Exception e) => e switch
    {
        TaskCanceledException => "o GitHub demorou demais para responder.",
        HttpRequestException => "sem conexão com o GitHub.",
        _ => e.Message,
    };

    private static string Short(Version version) => version.Build > 0 ? version.ToString(3) : version.ToString(2);

    internal static string CleanNotes(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n')
            .Select(line => Regex.Replace(line, @"^\s*#{1,6}\s*", ""))
            .Select(line => Regex.Replace(line, @"^\s*[-*+]\s+", "•  "))
            .Select(line => Regex.Replace(line, @"\*\*(.+?)\*\*|__(.+?)__", "$1$2"))
            .Select(line => Regex.Replace(line, @"`([^`]*)`", "$1"))
            .Select(line => Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1"));
        return Regex.Replace(string.Join('\n', lines), @"\n{3,}", "\n\n").Trim();
    }
}
