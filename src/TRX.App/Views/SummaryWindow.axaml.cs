using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TRX.App.ViewModels;

namespace TRX.App.Views;

/// <summary>
/// Janela pequena que abre pelo ícone da bandeja: velocidade, os downloads mais importantes
/// e atalhos. Some quando perde o foco, como um menu.
/// </summary>
public partial class SummaryWindow : Window
{
    /// <summary>Abrir a janela principal (com o download clicado selecionado, se houver).</summary>
    public event Action<DownloadItemViewModel?>? OpenRequested;
    public event Action? ExitRequested;

    public SummaryWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        // Fechar (Alt+F4) só esconde: a janela é reaproveitada.
        Closing += (_, e) =>
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    public bool AllowClose { get; set; }

    /// <summary>Mostra no canto da área de trabalho, perto da bandeja.</summary>
    public void ShowNearTray()
    {
        Show();
        PlaceInCorner();
        Activate();
    }

    // A altura muda com a lista (SizeToContent): mantém a janela presa ao canto de baixo.
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsVisible)
            PlaceInCorner();
    }

    private void PlaceInCorner()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
            return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var size = FrameSize ?? Bounds.Size;
        var margin = (int)(12 * scale);
        Position = new PixelPoint(area.Right - (int)(size.Width * scale) - margin, area.Bottom - (int)(size.Height * scale) - margin);
    }

    private void OnHide(object? sender, RoutedEventArgs e) => Hide();

    private void OnOpenMain(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenRequested?.Invoke(null);
    }

    private void OnOpenItem(object? sender, RoutedEventArgs e)
    {
        Hide();
        OpenRequested?.Invoke((sender as Control)?.Tag as DownloadItemViewModel);
    }

    private void OnExit(object? sender, RoutedEventArgs e)
    {
        Hide();
        ExitRequested?.Invoke();
    }
}
