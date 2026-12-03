using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace TRX.App.Player;

public partial class PlayerWindow : Window
{
    public PlayerWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        Video.DoubleTapped += (_, _) => ToggleFullScreen();
        Seek.AddHandler(PointerPressedEvent, (_, _) => Model?.BeginSeek(), RoutingStrategies.Tunnel);
        Seek.AddHandler(PointerReleasedEvent, (_, _) => Model?.EndSeek(Seek.Value), RoutingStrategies.Tunnel);
    }

    public PlayerWindow(PlayerViewModel model) : this()
    {
        DataContext = model;
        model.Surface.FrameUpdated += OnFrame;
        Closed += (_, _) =>
        {
            model.Surface.FrameUpdated -= OnFrame;
            model.Dispose();
        };
    }

    private PlayerViewModel? Model => DataContext as PlayerViewModel;

    private void OnFrame()
    {
        var bitmap = Model?.Surface.Bitmap;
        if (!ReferenceEquals(Video.Source, bitmap))
            Video.Source = bitmap;
        Video.InvalidateVisual();
    }

    private void ToggleFullScreen()
        => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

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
            case Key.F:
                ToggleFullScreen();
                break;
            case Key.Escape when WindowState == WindowState.FullScreen:
                WindowState = WindowState.Normal;
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
