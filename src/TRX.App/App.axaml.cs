using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TRX.App.Services;
using TRX.App.ViewModels;
using TRX.App.Views;
using TRX.Core.Downloads;

namespace TRX.App;

public partial class App : Application
{
    private DownloadManager? _manager;
    private HttpClient? _http;
    private bool _closing;

    /// <summary>
    /// Pasta de dados do app: lista de downloads e cópias dos .torrent.
    /// A variável TRX_DATA_DIR troca a pasta (útil para testar sem mexer na lista real).
    /// </summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("TRX_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TRX Torrent");

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TRX/0.1");
            _manager = new DownloadManager(DataDirectory, _http);

            var window = new MainWindow();
            var viewModel = new MainViewModel(_manager, new WindowService(window));
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            window.Closing += OnWindowClosing;

            // .torrent passados na linha de comando (ou por "Abrir com").
            var files = desktop.Args?.Where(a => a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            window.Opened += async (_, _) => await viewModel.InitializeAsync(files);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Antes de fechar, para os downloads com calma e grava a lista: cancela o primeiro
    /// pedido de fechar, termina o trabalho e fecha a janela de novo.
    /// </summary>
    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing || _manager is null || sender is not Window window)
            return;
        e.Cancel = true;
        _closing = true;
        window.IsEnabled = false;
        try
        {
            await _manager.DisposeAsync();
        }
        catch (IOException)
        {
            // Não conseguir gravar a lista não deve impedir de fechar.
        }
        finally
        {
            _http?.Dispose();
            window.Close();
        }
    }
}
