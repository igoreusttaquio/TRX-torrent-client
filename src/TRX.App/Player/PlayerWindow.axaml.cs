using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TRX.App.Services;

namespace TRX.App.Player;

public partial class PlayerWindow : Window
{
    private readonly DispatcherTimer _idle;
    private WindowState _beforeFullScreen = WindowState.Normal;

    public PlayerWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        Video.DoubleTapped += (_, _) => ToggleFullScreen();
        FullScreenButton.Click += (_, _) => ToggleFullScreen();
        Seek.AddHandler(PointerPressedEvent, (_, _) => Model?.BeginSeek(), RoutingStrategies.Tunnel);
        Seek.AddHandler(PointerReleasedEvent, (_, _) => Model?.EndSeek(Seek.Value), RoutingStrategies.Tunnel);

        // Em tela cheia, controles e cursor somem depois de 3 s sem mexer o mouse.
        _idle = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => SetIdle(true));
        PointerMoved += (_, _) => WakeUp();
        PointerPressed += (_, _) => WakeUp();

        if (UiSettings.PlayerMaximized)
            WindowState = WindowState.Maximized;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                OnWindowStateChanged();
        };
        Closing += (_, _) =>
        {
            var state = WindowState == WindowState.FullScreen ? _beforeFullScreen : WindowState;
            UiSettings.PlayerMaximized = state == WindowState.Maximized;
        };
    }

    public PlayerWindow(PlayerViewModel model) : this()
    {
        DataContext = model;
        model.Surface.FrameUpdated += OnFrame;
        Closed += (_, _) =>
        {
            _idle.Stop();
            model.Surface.FrameUpdated -= OnFrame;
            model.Dispose();
        };
    }

    private PlayerViewModel? Model => DataContext as PlayerViewModel;
    private bool IsFullScreen => WindowState == WindowState.FullScreen;

    private void OnFrame()
    {
        var bitmap = Model?.Surface.Bitmap;
        if (!ReferenceEquals(Video.Source, bitmap))
            Video.Source = bitmap;
        Video.InvalidateVisual();
    }

    private void ToggleFullScreen()
    {
        if (IsFullScreen)
            WindowState = _beforeFullScreen;
        else
        {
            _beforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    /// <summary>Em tela cheia, o vídeo ocupa tudo e a barra flutua por cima dele.</summary>
    private void OnWindowStateChanged()
    {
        Classes.Set("fullscreen", IsFullScreen);
        Grid.SetRowSpan(Stage, IsFullScreen ? 2 : 1);
        Grid.SetRow(Controls, IsFullScreen ? 0 : 1);
        Grid.SetRowSpan(Controls, IsFullScreen ? 2 : 1);
        WakeUp();
    }

    private void WakeUp()
    {
        SetIdle(false);
        _idle.Stop();
        if (IsFullScreen)
            _idle.Start();
    }

    private void SetIdle(bool idle)
    {
        // Não esconde com o mouse em cima da barra (o usuário está usando os controles).
        if (idle && Controls.IsPointerOver)
            return;
        _idle.Stop();
        Classes.Set("idle", idle && IsFullScreen);
        Cursor = idle && IsFullScreen ? new Cursor(StandardCursorType.None) : Cursor.Default;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space:
                Model?.TogglePlayCommand.Execute(null);
                break;
            case Key.Left:
                Model?.JumpCommand.Execute("-10");
                break;
            case Key.Right:
                Model?.JumpCommand.Execute("10");
                break;
            case Key.OemOpenBrackets:
                Model?.StepRate(-1);
                break;
            case Key.OemCloseBrackets:
                Model?.StepRate(1);
                break;
            case Key.F:
            case Key.Enter when e.KeyModifiers == KeyModifiers.Alt:
                ToggleFullScreen();
                break;
            case Key.Escape when IsFullScreen:
                WindowState = _beforeFullScreen;
                break;
            default:
                return;
        }
        WakeUp();
        e.Handled = true;
    }
}
