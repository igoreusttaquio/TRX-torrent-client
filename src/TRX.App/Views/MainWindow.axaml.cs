using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using TRX.App.ViewModels;

namespace TRX.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
            {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            }
        };
        // Ao abrir a barra do magnet, o cursor já vai para o campo.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.IsMagnetBarOpen) && vm.IsMagnetBarOpen)
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => MagnetBox.Focus());
                };
        };
    }

    private static string[] TorrentFiles(DragEventArgs e)
        => e.DataTransfer.TryGetFiles()?
               .Select(f => f.TryGetLocalPath())
               .OfType<string>()
               .Where(p => p.EndsWith(".torrent", System.StringComparison.OrdinalIgnoreCase))
               .ToArray()
           ?? [];

    private void OnDragOver(object? sender, DragEventArgs e)
        => e.DragEffects = TorrentFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = TorrentFiles(e);
        if (files.Length > 0 && DataContext is MainViewModel viewModel)
            await viewModel.AddFilesAsync(files);
    }
}
