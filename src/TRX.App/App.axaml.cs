using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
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
    private string? _installer;
    private System.Threading.Mutex? _runningMutex;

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
            UiSettings.Load();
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
            var updates = new UpdateService(_http, DataDirectory);
            var viewModel = new MainViewModel(_manager, new WindowService(window), _listener, _dht, updates);
            updates.CloseForUpdateRequested += installer =>
            {
                // "Fechar e atualizar": fecha como sempre (grava tudo) e roda o instalador no fim.
                _installer = installer;
                window.Close();
            };
            PrepareForInstaller(desktop);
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
            // Nunca prende o usuário: se algo não parar em 15 s, grava a lista e fecha assim mesmo.
            var shutdown = ShutdownAsync();
            if (await Task.WhenAny(shutdown, Task.Delay(TimeSpan.FromSeconds(15))) != shutdown)
            {
                System.Diagnostics.Trace.WriteLine("Fechar demorou mais de 15 s; saindo sem esperar.");
                await _manager.SaveAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            else
                await shutdown;
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            // Não conseguir gravar a lista não deve impedir de fechar.
        }
        finally
        {
            _http?.Dispose();
            if (_installer is not null)
                StartInstaller(_installer);
            window.Close();
        }
    }

    private async Task ShutdownAsync()
    {
        await _manager!.DisposeAsync();
        await _listener!.DisposeAsync();
        if (_dht is not null)
            await _dht.DisposeAsync();
    }

    private static void StartInstaller(string installer)
    {
        try
        {
            UpdateService.LaunchInstaller(installer);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            // Usuário recusou o UAC ou o arquivo sumiu: o app só fecha; na próxima vez avisa de novo.
            System.Diagnostics.Trace.WriteLine("Instalador não abriu: " + e.Message);
        }
    }

    /// <summary>
    /// "Close for update" quando o instalador é aberto à mão com o app rodando:
    /// - o mutex deixa o Inno Setup saber que o TRX está aberto (AppMutex);
    /// - o Restart Manager do Windows pede para fechar; o app grava a lista e sai;
    /// - RegisterApplicationRestart deixa o instalador abrir o TRX de novo no fim.
    /// </summary>
    private void PrepareForInstaller(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (!OperatingSystem.IsWindows())
            return;
        _runningMutex = new System.Threading.Mutex(false, "TRX-Torrent-Running");
        RegisterApplicationRestart(null, RestartNoCrash | RestartNoHang | RestartNoReboot);
        desktop.ShutdownRequested += (_, _) =>
        {
            // O Windows (logoff ou instalador) está fechando o app: grava a lista antes, sem esperar a rede.
            if (_closing || _manager is null)
                return;
            try
            {
                _manager.SaveAsync().Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // Melhor sair do que travar o desligamento.
            }
        };
    }

    private const int RestartNoCrash = 1, RestartNoHang = 2, RestartNoReboot = 8;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);
}
