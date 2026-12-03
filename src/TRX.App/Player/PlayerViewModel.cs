using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibVLCSharp.Shared;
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
    private readonly Media _media;
    private readonly MediaPlayer _player;
    private readonly DispatcherTimer _timer;
    private bool _seeking;
    private bool _refreshing;
    private bool _disposed;

    public PlayerViewModel(ManagedDownload download, int fileIndex)
    {
        _download = download;
        Title = Path.GetFileName(download.Torrent.Files[fileIndex].RelativePath);

        _libVlc ??= CreateLibVlc();
        _stream = download.OpenFileStream(fileIndex);
        _input = new StreamMediaInput(_stream);
        _media = new Media(_libVlc, _input);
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

    partial void OnVolumeChanged(int value) => _player.Volume = value;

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
        if (StartedWithText is null)
        {
            // Quanto do torrent já tinha baixado quando o vídeo começou: o critério da fase 4.
            var progress = _download.GetStatus().Progress;
            StartedWithText = $"Começou a tocar com {Format.Percent(progress)} do torrent baixado";
            System.Diagnostics.Trace.WriteLine($"[TRX] {StartedWithText}");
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
        return new LibVLC("--no-video-title-show", "--file-caching=1500", "--network-caching=1500");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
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
