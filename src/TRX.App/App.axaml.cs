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
using TRX.Core.Peers;

namespace TRX.App;

public partial class App : Application
{
    private DownloadManager? _manager;
    private HttpClient? _http;
    private PeerListener? _listener;
    private TRX.Core.Dht.DhtNode? _dht;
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
            ThemeService.LoadAndApply();
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TRX/0.1");
            // Recebe conexões de outros peers (upload). O Windows pode pedir permissão no firewall.
            _listener = new PeerListener();
            _listener.Start(6881);
            // DHT na mesma porta, em UDP: acha peers sem tracker (links magnet).
            _dht = new TRX.Core.Dht.DhtNode(_listener.Port, stateFile: Path.Combine(DataDirectory, "dht.dat"));
            _dht.Start();
            _manager = new DownloadManager(DataDirectory, _http, listener: _listener, dht: _dht);

            var window = new MainWindow();
            var viewModel = new MainViewModel(_manager, new WindowService(window), _listener, _dht);
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            // Fechar a janela principal fecha o app, mesmo com o player aberto.
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Closing += OnWindowClosing;

            // .torrent passados na linha de comando (ou por "Abrir com").
            var files = desktop.Args?.Where(a => a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)
                                                 || TRX.Core.Torrents.MagnetLink.LooksLikeMagnet(a)).ToList() ?? [];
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

        // Fecha o player primeiro: com ele aberto, o stream retomaria o download pausado abaixo.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            foreach (var other in lifetime.Windows.Where(w => w != window).ToList())
                other.Close();

        try
        {
            await _manager.DisposeAsync();
            await _listener!.DisposeAsync();
            if (_dht is not null)
                await _dht.DisposeAsync();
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
