using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibVLCSharp.Shared;
using TRX.App.Services;
using TRX.App.ViewModels;
using TRX.Core.Downloads;

namespace TRX.App.Player;

/// <summary>Toca um arquivo do torrent enquanto ele baixa.</summary>
public sealed partial class PlayerViewModel : ViewModelBase, IDisposable
{
    private static LibVLC? _libVlc;

    private readonly ManagedDownload _download;
    private readonly TorrentFileStream _stream;
    private readonly StreamMediaInput _input;
    private Media _media;
    private readonly MediaPlayer _player;
    private readonly DispatcherTimer _timer;
    private bool _seeking;
    private bool _refreshing;
    private bool _disposed;
    private long? _resumeAt;
    private DispatcherTimer? _badgeTimer;

    /// <summary>Velocidades do menu.</summary>
    public static readonly float[] Rates = [0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f];

    public PlayerViewModel(ManagedDownload download, int fileIndex)
    {
        _download = download;
        Title = Path.GetFileName(download.Torrent.Files[fileIndex].RelativePath);

        _libVlc ??= CreateLibVlc();
        _stream = download.OpenFileStream(fileIndex);
        _input = new StreamMediaInput(_stream);
        _media = CreateMedia();
        IsSharpen = UiSettings.PlayerSharpen;
        IsFill = UiSettings.PlayerFill;
        _player = new MediaPlayer(_libVlc) { Volume = 100 };
        Surface = new VideoSurface(_player);

        _player.Playing += (_, _) => Dispatcher.UIThread.Post(OnPlaying);
        _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => IsPlaying = false);
        _player.Buffering += (_, e) => Dispatcher.UIThread.Post(() => IsBuffering = e.Cache < 100);
        _player.EndReached += (_, _) => Dispatcher.UIThread.Post(() => { IsPlaying = false; Message = "Fim"; });
        _player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => Message = "O VLC não conseguiu tocar este arquivo.");

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();

        _player.Play(_media);
        Message = "Baixando o começo do vídeo…";
    }

    public string Title { get; }
    public VideoSurface Surface { get; }

    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial bool IsBuffering { get; set; } = true;
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial string TimeText { get; set; } = "0:00 / 0:00";
    [ObservableProperty] public partial string DownloadedText { get; set; } = "";
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial string? StartedWithText { get; set; }
    [ObservableProperty] public partial int Volume { get; set; } = 100;
    [ObservableProperty] public partial bool ShowStartedBadge { get; set; }
    [ObservableProperty] public partial float Rate { get; set; } = 1f;
    [ObservableProperty] public partial bool IsSharpen { get; set; }
    [ObservableProperty] public partial bool IsFill { get; set; }

    public string RateText => Rate.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + "×";
    public Avalonia.Media.Stretch VideoStretch => IsFill ? Avalonia.Media.Stretch.UniformToFill : Avalonia.Media.Stretch.Uniform;

    partial void OnVolumeChanged(int value) => _player.Volume = value;

    partial void OnRateChanged(float value)
    {
        _player.SetRate(value);
        OnPropertyChanged(nameof(RateText));
        Flash($"Velocidade {RateText}");
    }

    partial void OnIsFillChanged(bool value)
    {
        UiSettings.PlayerFill = value;
        OnPropertyChanged(nameof(VideoStretch));
    }

    /// <summary>A nitidez é um filtro do VLC: para trocar, reabre o vídeo no mesmo ponto.</summary>
    partial void OnIsSharpenChanged(bool value)
    {
        if (UiSettings.PlayerSharpen == value)
            return;
        UiSettings.PlayerSharpen = value;
        Reopen();
    }

    [RelayCommand]
    private void SetRate(string rate) => Rate = float.Parse(rate, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Teclas [ e ]: uma velocidade abaixo ou acima.</summary>
    public void StepRate(int direction)
    {
        var index = Array.IndexOf(Rates, Rate);
        if (index < 0)
            index = Array.IndexOf(Rates, 1f);
        Rate = Rates[Math.Clamp(index + direction, 0, Rates.Length - 1)];
    }

    [ObservableProperty] public partial string? Toast { get; set; }
    private DispatcherTimer? _toastTimer;

    /// <summary>Aviso curto no canto (velocidade, nitidez), que some sozinho.</summary>
    private void Flash(string text)
    {
        Toast = text;
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.6), DispatcherPriority.Background, (_, _) =>
        {
            Toast = null;
            _toastTimer?.Stop();
        });
        _toastTimer.Start();
    }

    private Media CreateMedia()
    {
        var media = new Media(_libVlc!, _input);
        if (UiSettings.PlayerSharpen)
        {
            media.AddOption(":video-filter=sharpen");
            media.AddOption(":sharpen-sigma=0.1");
        }
        return media;
    }

    private void Reopen()
    {
        var time = _player.Time;
        var playing = _player.IsPlaying;
        Message = "Aplicando…";
        var old = _media;
        _media = CreateMedia();
        var media = _media;
        // Stop pode esperar um pedaço do torrent: fora da thread da interface.
        Task.Run(() =>
        {
            _player.Stop();
            old.Dispose();
            _resumeAt = time > 0 ? time : null;
            _player.Play(media);
            if (!playing)
                Dispatcher.UIThread.Post(() => Flash(IsSharpen ? "Nitidez realçada" : "Nitidez normal"));
        });
        Flash(IsSharpen ? "Nitidez realçada" : "Nitidez normal");
    }

    /// <summary>Barra mudada pelo teclado ou acessibilidade (arrastar com o mouse só pula ao soltar).</summary>
    partial void OnPositionChanged(double value)
    {
        if (!_refreshing && !_seeking)
            SeekTo(value);
    }

    /// <summary>A posição (0 a 1000) mudou porque o usuário arrastou a barra.</summary>
    public void SeekTo(double position)
    {
        if (_player.Length <= 0)
            return;
        _player.Position = (float)(position / 1000);
        Message = null;
    }

    public void BeginSeek() => _seeking = true;

    public void EndSeek(double position)
    {
        _seeking = false;
        SeekTo(position);
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (_player.IsPlaying)
            _player.Pause();
        else if (_player.State == VLCState.Ended)
            _player.Play(_media);
        else
            _player.Play();
    }

    [RelayCommand]
    private void Jump(string seconds)
    {
        if (_player.Length <= 0)
            return;
        _player.Time = Math.Clamp(_player.Time + int.Parse(seconds) * 1000L, 0, _player.Length - 1000);
    }

    private void OnPlaying()
    {
        IsPlaying = true;
        IsBuffering = false;
        Message = null;
        if (_resumeAt is { } resume)
        {
            _resumeAt = null;
            _player.Time = resume;
            if (Rate != 1f)
                _player.SetRate(Rate);
        }
        if (StartedWithText is null)
        {
            // Quanto do torrent já tinha baixado quando o vídeo começou: o critério da fase 4.
            var progress = _download.GetStatus().Progress;
            StartedWithText = $"Começou a tocar com {Format.Percent(progress)} do torrent baixado";
            System.Diagnostics.Trace.WriteLine($"[TRX] {StartedWithText}");
            // Aparece por alguns segundos e some: depois disso só atrapalha o vídeo.
            ShowStartedBadge = true;
            _badgeTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) =>
            {
                ShowStartedBadge = false;
                _badgeTimer?.Stop();
            });
            _badgeTimer.Start();
        }
    }

    private void Refresh()
    {
        if (_disposed)
            return;
        var length = _player.Length;
        var time = Math.Max(0, _player.Time);
        if (!_seeking && length > 0)
        {
            _refreshing = true;
            Position = _player.Position * 1000;
            _refreshing = false;
        }
        TimeText = $"{Clock(time)} / {Clock(length)}";

        var status = _download.GetStatus();
        DownloadedText = status.Progress >= 1 ? "Baixado" : $"{Format.Percent(status.Progress)} baixado";
        if (IsPlaying && IsBuffering)
            Message = "Carregando…";
        else if (IsPlaying)
            Message = null;
    }

    private static string Clock(long milliseconds)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private static LibVLC CreateLibVlc()
    {
        LibVLCSharp.Shared.Core.Initialize();
        // Sem título por cima do vídeo e com um pouco de cache: os dados chegam pelo torrent.
        // Decodificação pela placa de vídeo quando der e desentrelaçamento automático
        // (vídeos gravados da TV ficam com "pente" sem ele).
        return new LibVLC("--no-video-title-show", "--file-caching=1500", "--network-caching=1500",
            "--avcodec-hw=any", "--deinterlace=-1", "--deinterlace-mode=yadif");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _badgeTimer?.Stop();
        _toastTimer?.Stop();
        // Parar o VLC pode demorar se ele estiver esperando um pedaço: fecha o stream antes.
        _stream.Dispose();
        Task.Run(() =>
        {
            _player.Stop();
            _player.Dispose();
            _media.Dispose();
            _input.Dispose();
        });
        Surface.Dispose();
    }
}
