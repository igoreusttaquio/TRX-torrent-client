using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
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
    private TRX.Core.Network.UpnpPortMapper? _upnp;
    private bool _closing;
    private string? _installer;
    private System.Threading.Mutex? _runningMutex;
    private TrayIcon? _tray;
    private SummaryWindow? _summary;
    private SingleInstance? _instance;
    private DateTime _summaryHiddenAt;
    /// <summary>O usuário pediu para sair de verdade (menu da bandeja ou atualização), não só fechar a janela.</summary>
    private bool _exiting;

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
            // TRX_LOG=1 grava o diagnóstico (UPnP, trackers, fechar) em trx.log na pasta de dados.
            if (Environment.GetEnvironmentVariable("TRX_LOG") == "1")
            {
                Directory.CreateDirectory(DataDirectory);
                System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(Path.Combine(DataDirectory, "trx.log")));
                System.Diagnostics.Trace.AutoFlush = true;
            }
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TRX/0.1");
            // Recebe conexões de outros peers (upload). O Windows pode pedir permissão no firewall.
            _listener = new PeerListener();
            _listener.Start(6881);
            // DHT na mesma porta, em UDP: acha peers sem tracker (links magnet).
            _dht = new TRX.Core.Dht.DhtNode(_listener.Port, stateFile: Path.Combine(DataDirectory, "dht.dat"));
            _dht.Start();
            _manager = new DownloadManager(DataDirectory, _http, listener: _listener, dht: _dht);
            // Pede ao roteador (UPnP) para encaminhar a porta: mais peers conseguem conectar em nós.
            _upnp = new TRX.Core.Network.UpnpPortMapper(_http);
            var listener = _listener;
            _upnp.StatusChanged += status => listener.ExternalPort =
                status.State == TRX.Core.Network.UpnpState.Mapped && status.ExternalPort != listener.Port ? status.ExternalPort : null;
            _upnp.Start(_listener.Port);

            var window = new MainWindow();
            var updates = new UpdateService(_http, DataDirectory);
            var viewModel = new MainViewModel(_manager, new WindowService(window), _listener, _dht, updates, _upnp);
            updates.CloseForUpdateRequested += installer =>
            {
                // "Fechar e atualizar": fecha como sempre (grava tudo) e roda o instalador no fim.
                _installer = installer;
                _exiting = true;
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
            var initialized = false;
            window.Opened += async (_, _) =>
            {
                // Opened volta a disparar quando a janela sai da bandeja: carrega a lista uma vez só.
                if (initialized)
                    return;
                initialized = true;
                await viewModel.InitializeAsync(files);
            };

            SetupTray(window, viewModel);
            // Abrir o TRX de novo (ou um .torrent/magnet) com ele já rodando cai aqui.
            _instance = new SingleInstance();
            _instance.Listen(args => Dispatcher.UIThread.Post(async () =>
            {
                if (args.Contains(SingleInstance.ExitCommand))
                {
                    Exit(window);
                    return;
                }
                ShowMain(window, viewModel, null);
                if (args.Any(a => a != SingleInstance.ShowCommand))
                    await viewModel.AddFromArgumentsAsync(args);
            }));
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
        // Fechar no X manda para a bandeja: os downloads continuam. Desligar o PC ou "Sair" fecha de verdade.
        if (!_exiting && _tray is not null && UiSettings.CloseToTray
            && e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
        {
            e.Cancel = true;
            HideToTray(window);
            return;
        }
        e.Cancel = true;
        _closing = true;
        window.IsEnabled = false;

        if (_summary is not null)
            _summary.AllowClose = true;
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
            _instance?.Dispose();
            _tray?.Dispose();
            _http?.Dispose();
            if (_installer is not null)
                StartInstaller(_installer);
            window.Close();
        }
    }

    private void SetupTray(MainWindow window, MainViewModel viewModel)
    {
        _summary = new SummaryWindow { DataContext = viewModel };
        _summary.Deactivated += (_, _) => _summaryHiddenAt = DateTime.UtcNow;
        _summary.OpenRequested += item => ShowMain(window, viewModel, item);
        _summary.ExitRequested += () => Exit(window);

        var pause = new NativeMenuItem("Pausar tudo") { Command = viewModel.PauseAllCommand };
        var resume = new NativeMenuItem("Retomar tudo") { Command = viewModel.ResumeAllCommand };
        var slow = new NativeMenuItem("Modo lento") { ToggleType = MenuItemToggleType.CheckBox, Command = viewModel.Bandwidth.ToggleAltCommand };
        var closeToTray = new NativeMenuItem("Fechar a janela deixa o TRX aqui")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = UiSettings.CloseToTray,
            ToolTip = "Desmarcado, fechar a janela encerra o TRX e para os downloads",
        };
        closeToTray.Click += (_, _) =>
        {
            UiSettings.CloseToTray = !UiSettings.CloseToTray;
            closeToTray.IsChecked = UiSettings.CloseToTray;
        };
        var summary = new NativeMenuItem("Ver resumo");
        summary.Click += (_, _) => ShowSummary();
        var open = new NativeMenuItem("Abrir o TRX");
        open.Click += (_, _) => ShowMain(window, viewModel, null);
        var exit = new NativeMenuItem("Sair do TRX");
        exit.Click += (_, _) => Exit(window);

        var menu = new NativeMenu();
        foreach (var item in new NativeMenuItemBase[]
                 {
                     summary, open, new NativeMenuItemSeparator(), pause, resume, slow,
                     new NativeMenuItemSeparator(), closeToTray, new NativeMenuItemSeparator(), exit,
                 })
            menu.Items.Add(item);

        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TRX/Assets/trx.ico"))),
            ToolTipText = viewModel.TrayTooltip,
            Menu = menu,
            IsVisible = true,
        };
        // Clique no ícone abre (ou fecha) o resumo.
        _tray.Clicked += (_, _) => ShowSummary();
        TrayIcon.SetIcons(this, [_tray]);

        void Sync()
        {
            _tray.ToolTipText = viewModel.TrayTooltip;
            pause.IsVisible = viewModel.AnyRunning;
            resume.IsVisible = !viewModel.AnyRunning && viewModel.HasDownloads;
            slow.IsChecked = viewModel.Bandwidth.IsAltActive;
        }
        Sync();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.TrayTooltip) or nameof(MainViewModel.AnyRunning) or nameof(MainViewModel.HasDownloads))
                Sync();
        };
        viewModel.Bandwidth.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BandwidthViewModel.IsAltActive))
                Sync();
        };
    }

    private void ShowSummary()
    {
        if (_summary is null || _closing)
            return;
        // O clique no ícone tira o foco do resumo (e o esconde) antes de chegar aqui: clicar de novo fecha.
        if (_summary.IsVisible || (DateTime.UtcNow - _summaryHiddenAt).TotalMilliseconds < 350)
        {
            _summary.Hide();
            return;
        }
        _summary.ShowNearTray();
    }

    private void ShowMain(MainWindow window, MainViewModel viewModel, DownloadItemViewModel? item)
    {
        if (_closing)
            return;
        viewModel.ShowTrayNotice = false;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        if (item is not null)
            viewModel.SelectedItem = item;
    }

    private void HideToTray(Window window)
    {
        window.Hide();
        if (UiSettings.TrayNoticeShown || _summary?.DataContext is not MainViewModel viewModel)
            return;
        // Primeira vez: mostra o resumo explicando que o TRX continua aqui.
        UiSettings.TrayNoticeShown = true;
        viewModel.ShowTrayNotice = true;
        _summary.ShowNearTray();
    }

    private void Exit(Window window)
    {
        _exiting = true;
        window.Close();
    }

    private async Task ShutdownAsync()
    {
        await _manager!.DisposeAsync();
        // Fecha a porta no roteador ao mesmo tempo que o resto para (no máximo 2 s).
        var upnp = _upnp?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await _listener!.DisposeAsync();
        if (_dht is not null)
            await _dht.DisposeAsync();
        await upnp;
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
