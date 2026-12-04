using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.App.Services;
using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly DownloadManager _manager;
    private readonly IWindowService _window;
    private readonly PeerListener? _listener;
    private readonly TRX.Core.Dht.DhtNode? _dht;
    private readonly DispatcherTimer _timer;
    private readonly List<DownloadItemViewModel> _all = [];
    private readonly SpeedHistory _downHistory = new(60);
    private readonly SpeedHistory _upHistory = new(60);
    private DispatcherTimer? _messageTimer;
    private string _filter = "all";
    private long _sessionDown;
    private long _sessionUp;

    public MainViewModel(DownloadManager manager, IWindowService window, PeerListener? listener = null,
        TRX.Core.Dht.DhtNode? dht = null, UpdateService? updates = null, TRX.Core.Network.UpnpPortMapper? upnp = null)
    {
        _dht = dht;
        _upnp = upnp;
        Update = updates is null ? null : new UpdateViewModel(updates, url => window.OpenUrlAsync(url));
        _manager = manager;
        _window = window;
        _listener = listener;

        Filters =
        [
            new FilterViewModel("all", "Todos", "TrxPaperBrush", SelectFilter),
            new FilterViewModel("down", "Baixando", "TrxCurrentBrush", SelectFilter),
            new FilterViewModel("seed", "Semeando", "TrxSparkBrush", SelectFilter),
            new FilterViewModel("done", "Concluídos", "TrxDoneBrush", SelectFilter),
            new FilterViewModel("paused", "Pausados", "TrxSlateBrush", SelectFilter),
        ];
        Filters[0].IsActive = true;

        foreach (var download in manager.Downloads)
            _all.Add(CreateItem(download));
        manager.DownloadAdded += (_, d) => Dispatcher.UIThread.Post(() => OnAdded(d));
        manager.DownloadRemoved += (_, d) => Dispatcher.UIThread.Post(() => OnRemoved(d));
        foreach (var magnet in manager.PendingMagnets)
            Magnets.Add(new MagnetItemViewModel(magnet, CancelMagnet));
        manager.MagnetAdded += (_, m) => Dispatcher.UIThread.Post(() =>
        {
            if (Magnets.All(i => i.Magnet != m))
                Magnets.Insert(0, new MagnetItemViewModel(m, CancelMagnet));
            UpdateVisible();
        });
        manager.MagnetRemoved += (_, m) => Dispatcher.UIThread.Post(() =>
        {
            if (Magnets.FirstOrDefault(i => i.Magnet == m) is { } item)
                Magnets.Remove(item);
            UpdateVisible();
        });
        manager.MagnetFailed += (_, text) => Dispatcher.UIThread.Post(() => ShowMessage("O magnet não deu certo: " + text));

        DownloadFolder = manager.DefaultDownloadDirectory;
        Bandwidth = new BandwidthViewModel(manager);
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
        Refresh();
    }

    /// <summary>A lista na tela: filtrada, buscada e ordenada.</summary>
    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = [];

    /// <summary>Links magnet esperando os metadados.</summary>
    public ObservableCollection<MagnetItemViewModel> Magnets { get; } = [];
    public IReadOnlyList<FilterViewModel> Filters { get; }
    public BandwidthViewModel Bandwidth { get; }

    /// <summary>Todos os downloads, sem filtro nem busca (para o resumo da bandeja).</summary>
    public IReadOnlyList<DownloadItemViewModel> AllItems => _all;

    /// <summary>Adiciona .torrent e magnets que chegaram de outra abertura do TRX.</summary>
    public async Task AddFromArgumentsAsync(IReadOnlyList<string> args)
    {
        foreach (var magnet in args.Where(MagnetLink.LooksLikeMagnet))
            await TryAddMagnetAsync(magnet);
        await AddFilesAsync(args.Where(a => a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Versão nova no GitHub (null nos testes, sem atualizador).</summary>
    public UpdateViewModel? Update { get; }
    public IReadOnlyList<string> SortOptions { get; } = ["Adicionados por último", "Nome", "Progresso", "Velocidade"];

    [ObservableProperty] public partial bool IsEmpty { get; set; } = true;
    [ObservableProperty] public partial bool NoMatches { get; set; }
    [ObservableProperty] public partial string DownloadFolder { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial int SortIndex { get; set; }
    [ObservableProperty] public partial DownloadItemViewModel? SelectedItem { get; set; }
    [ObservableProperty] public partial DetailsViewModel? Details { get; set; }

    [ObservableProperty] public partial string TotalDownText { get; set; } = "0";
    [ObservableProperty] public partial string TotalUpText { get; set; } = "0";
    [ObservableProperty] public partial string TotalDownUnit { get; set; } = "B/s";
    [ObservableProperty] public partial string TotalUpUnit { get; set; } = "B/s";
    [ObservableProperty] public partial double[] DownHistory { get; set; } = [];
    [ObservableProperty] public partial double[] UpHistory { get; set; } = [];

    // Resumo da bandeja
    [ObservableProperty] public partial DownloadItemViewModel[] TrayItems { get; set; } = [];
    [ObservableProperty] public partial string TrayStatus { get; set; } = "";
    [ObservableProperty] public partial string TrayMoreText { get; set; } = "";
    [ObservableProperty] public partial string TrayTooltip { get; set; } = "TRX Torrent";
    [ObservableProperty] public partial bool AnyRunning { get; set; }
    [ObservableProperty] public partial bool HasDownloads { get; set; }
    /// <summary>Aviso de primeira vez no resumo: o TRX continua rodando na bandeja.</summary>
    [ObservableProperty] public partial bool ShowTrayNotice { get; set; }
    [ObservableProperty] public partial string SessionText { get; set; } = "";

    [ObservableProperty] public partial string PortText { get; set; } = "";
    [ObservableProperty] public partial bool IsListening { get; set; }

    private readonly TRX.Core.Network.UpnpPortMapper? _upnp;
    [ObservableProperty] public partial string RouterText { get; set; } = "";
    [ObservableProperty] public partial string RouterTip { get; set; } = "";
    [ObservableProperty] public partial bool IsRouterOpen { get; set; }
    [ObservableProperty] public partial string ConnectionsText { get; set; } = "";
    [ObservableProperty] public partial string DiskText { get; set; } = "";
    [ObservableProperty] public partial string DhtText { get; set; } = "";
    [ObservableProperty] public partial ThemeMode Theme { get; set; } = UiSettings.Theme;

    public bool IsThemeSystem => Theme == ThemeMode.System;
    public bool IsThemeLight => Theme == ThemeMode.Light;
    public bool IsThemeDark => Theme == ThemeMode.Dark;

    partial void OnThemeChanged(ThemeMode value)
    {
        UiSettings.SetTheme(value);
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
    }

    [RelayCommand]
    private void SetTheme(ThemeMode mode) => Theme = mode;
    [ObservableProperty] public partial bool HasMagnets { get; set; }
    [ObservableProperty] public partial bool IsMagnetBarOpen { get; set; }
    [ObservableProperty] public partial string MagnetText { get; set; } = "";
    [ObservableProperty] public partial string? MagnetError { get; set; }
    [ObservableProperty] public partial string FooterDown { get; set; } = "";
    [ObservableProperty] public partial string FooterUp { get; set; } = "";

    /// <summary>Nome curto da pasta para o botão do rodapé.</summary>
    public string DownloadFolderName => Path.GetFileName(DownloadFolder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name
        ? name
        : DownloadFolder;

    public string Version => "TRX " + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(2) ?? "0.1");

    partial void OnDownloadFolderChanged(string value) => OnPropertyChanged(nameof(DownloadFolderName));
    partial void OnSearchTextChanged(string value) => UpdateVisible();
    partial void OnSortIndexChanged(int value) => UpdateVisible();
    partial void OnSelectedItemChanged(DownloadItemViewModel? value)
        => Details = value is null ? null : new DetailsViewModel(value);

    private void SelectFilter(FilterViewModel filter)
    {
        _filter = filter.Id;
        foreach (var f in Filters)
            f.IsActive = f == filter;
        UpdateVisible();
    }

    [RelayCommand]
    private async Task AddTorrentAsync()
    {
        var files = await _window.PickTorrentFilesAsync();
        await AddFilesAsync(files);
    }

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        var folder = await _window.PickFolderAsync(DownloadFolder);
        if (folder is null)
            return;
        _manager.DefaultDownloadDirectory = folder;
        DownloadFolder = folder;
        await _manager.SaveAsync();
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        foreach (var item in _all.Where(i => i.IsRunning).ToList())
            await _manager.PauseAsync(item.Download);
        Refresh();
    }

    [RelayCommand]
    private async Task ResumeAllAsync()
    {
        foreach (var item in _all.Where(i => !i.IsRunning).ToList())
            await _manager.ResumeAsync(item.Download);
        Refresh();
    }

    [RelayCommand]
    private void DismissMessage() => Message = null;

    /// <summary>
    /// "Colar link magnet": se a área de transferência já tem um link, adiciona direto;
    /// senão abre a barra para colar ou digitar.
    /// </summary>
    [RelayCommand]
    private async Task PasteMagnetAsync()
    {
        var text = await _window.PasteAsync();
        if (text is not null && MagnetLink.LooksLikeMagnet(text) && await TryAddMagnetAsync(text))
            return;
        MagnetText = "";
        MagnetError = null;
        IsMagnetBarOpen = true;
    }

    [RelayCommand]
    private async Task SubmitMagnetAsync()
    {
        if (await TryAddMagnetAsync(MagnetText))
            IsMagnetBarOpen = false;
    }

    [RelayCommand]
    private void CloseMagnetBar() => IsMagnetBarOpen = false;

    private async Task<bool> TryAddMagnetAsync(string text)
    {
        try
        {
            var existing = await _manager.AddMagnetAsync(text);
            if (existing is not null)
            {
                SelectedItem = _all.FirstOrDefault(i => i.Download == existing);
                ShowMessage($"\"{existing.Torrent.Name}\" já está na lista.");
            }
            MagnetError = null;
            return true;
        }
        catch (TorrentFormatException e)
        {
            MagnetError = e.Message;
            return false;
        }
        catch (IOException e)
        {
            MagnetError = "Não deu para salvar a lista: " + e.Message;
            return false;
        }
    }

    private async void CancelMagnet(MagnetItemViewModel item)
    {
        try
        {
            await _manager.CancelMagnetAsync(item.Magnet);
        }
        catch (IOException e)
        {
            ShowMessage("Não deu para salvar a lista: " + e.Message);
        }
    }

    /// <summary>Carrega a lista salva e adiciona os .torrent recebidos na abertura.</summary>
    public async Task InitializeAsync(IReadOnlyList<string> torrentFiles)
    {
        try
        {
            await _manager.LoadAsync();
            DownloadFolder = _manager.DefaultDownloadDirectory;
            Bandwidth.Reload();
            Update?.Start();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Não deu para ler a lista de downloads salva: " + e.Message);
        }
        foreach (var magnet in torrentFiles.Where(MagnetLink.LooksLikeMagnet))
            await TryAddMagnetAsync(magnet);
        await AddFilesAsync(torrentFiles.Where(f => !MagnetLink.LooksLikeMagnet(f)));
    }

    /// <summary>Adiciona arquivos vindos do seletor, de arrastar e soltar ou da linha de comando.</summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                var download = await _manager.AddAsync(path);
                SelectedItem = _all.FirstOrDefault(i => i.Download == download) ?? SelectedItem;
            }
            catch (Exception e) when (e is TorrentFormatException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }
        if (errors.Count > 0)
            ShowMessage(errors.Count == 1
                ? "Não deu para abrir " + errors[0]
                : "Não deu para abrir alguns arquivos:\n" + string.Join("\n", errors));
    }

    /// <summary>Mostra o aviso. Avisos de segurança (<paramref name="sticky"/>) só saem quando a pessoa fecha.</summary>
    private void ShowMessage(string text) => ShowMessage(text, sticky: false);

    private void ShowMessage(string text, bool sticky)
    {
        Message = text;
        _messageTimer?.Stop();
        if (sticky)
            return;
        _messageTimer = new DispatcherTimer(TimeSpan.FromSeconds(8), DispatcherPriority.Background, (_, _) =>
        {
            Message = null;
            _messageTimer?.Stop();
        });
        _messageTimer.Start();
    }

    private void OnAdded(ManagedDownload download)
    {
        if (_all.Any(d => d.Download == download))
            return;
        var item = CreateItem(download);
        _all.Insert(0, item);
        // Recém-adicionado (não o que volta da lista salva) e com cara de golpe: avisa na hora.
        if (item.IsSuspicious && DateTimeOffset.UtcNow - download.AddedAt < TimeSpan.FromMinutes(2))
            ShowMessage($"Cuidado com \"{item.Name}\": parece filme ou música, mas traz um programa. "
                        + "É o golpe mais comum em torrents. "
                        + (item.RiskSkipped
                            ? "O TRX deixou o programa desmarcado: ele não vai ser baixado. Veja a aba Arquivos."
                            : "Não abra esse arquivo; veja a aba Arquivos."), sticky: true);
        UpdateVisible();
        SelectedItem ??= item;
    }

    private DownloadItemViewModel CreateItem(ManagedDownload download)
    {
        var item = new DownloadItemViewModel(download, _manager, _window);
        item.ErrorRaised += ShowMessage;
        return item;
    }

    private void OnRemoved(ManagedDownload download)
    {
        var item = _all.FirstOrDefault(d => d.Download == download);
        if (item is null)
            return;
        _all.Remove(item);
        if (SelectedItem == item)
            SelectedItem = null;
        UpdateVisible();
    }

    private void UpdateVisible()
    {
        IEnumerable<DownloadItemViewModel> items = _all;
        if (_filter != "all")
            items = items.Where(i => i.Category == _filter);
        if (SearchText.Trim() is { Length: > 0 } search)
            items = items.Where(i => i.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        items = SortIndex switch
        {
            1 => items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => items.OrderByDescending(i => i.Progress),
            3 => items.OrderByDescending(i => i.Speed + i.UploadSpeed),
            _ => items.OrderByDescending(i => i.Download.AddedAt),
        };
        Downloads.SyncTo(items.ToList());

        IsEmpty = _all.Count == 0 && Magnets.Count == 0;
        HasMagnets = Magnets.Count > 0;
        NoMatches = _all.Count > 0 && Downloads.Count == 0;
        foreach (var filter in Filters)
            filter.Count = filter.Id == "all" ? _all.Count : _all.Count(i => i.Category == filter.Id);
        if (SelectedItem is null && Downloads.Count > 0)
            SelectedItem = Downloads[0];
    }

    private void Refresh()
    {
        foreach (var item in _all)
            item.Refresh();
        UpdateVisible();
        Details?.Refresh();
        foreach (var magnet in Magnets)
            magnet.Refresh();
        Bandwidth.Refresh();

        var down = _all.Sum(d => d.Speed);
        var up = _all.Sum(d => d.UploadSpeed);
        _sessionDown += (long)down;
        _sessionUp += (long)up;
        _downHistory.Push(down);
        _upHistory.Push(up);
        DownHistory = _downHistory.Last(60);
        UpHistory = _upHistory.Last(60);
        (TotalDownText, TotalDownUnit) = SplitSpeed(down);
        (TotalUpText, TotalUpUnit) = SplitSpeed(up);
        SessionText = $"↓ {Format.Bytes(_sessionDown)}   ↑ {Format.Bytes(_sessionUp)}";
        FooterDown = "↓ " + Format.Speed(down);
        FooterUp = "↑ " + Format.Speed(up);
        RefreshTray(down, up);

        IsListening = _listener?.Port is > 0;
        PortText = IsListening ? $"Recebendo conexões na porta {_listener!.Port}" : "Sem porta de entrada";
        var connections = _all.Where(i => i.IsRunning).Sum(i => i.Status.ConnectedPeers);
        ConnectionsText = connections == 1 ? "1 conexão" : $"{connections} conexões";
        DiskText = FreeSpace(DownloadFolder);
        RefreshRouter();
        DhtText = _dht is null ? "" : _dht.NodeCount == 0 ? "DHT conectando" : $"DHT {Format.Count(_dht.NodeCount)} nós";
    }

    /// <summary>O que o UPnP conseguiu no roteador, para o rodapé.</summary>
    private void RefreshRouter()
    {
        if (_upnp is null || _listener?.Port is not > 0)
        {
            RouterText = "";
            return;
        }
        var port = _listener.Port;
        var status = _upnp.Status;
        var manual = $"Se poucos peers conseguirem conectar em você, ative o UPnP no roteador ou abra a porta {port} (TCP e UDP) nele à mão.";
        IsRouterOpen = status.State == TRX.Core.Network.UpnpState.Mapped;
        (RouterText, RouterTip) = status.State switch
        {
            TRX.Core.Network.UpnpState.Mapped => ("Porta aberta no roteador",
                $"O roteador{(status.Router is { } name ? $" \"{name}\"" : "")} encaminha a porta {status.ExternalPort ?? port} (TCP e UDP) para a {port} deste computador, "
                + "então outros peers conseguem conectar em você."
                + (status.ExternalAddress is { } ip ? Environment.NewLine + $"IP na internet: {ip}" : "")),
            TRX.Core.Network.UpnpState.Searching or TRX.Core.Network.UpnpState.Off => ("Abrindo a porta no roteador…",
                "Procurando o roteador (UPnP) para abrir a porta e receber mais peers."),
            TRX.Core.Network.UpnpState.NoRouter => ("Roteador sem UPnP",
                (status.Message ?? "Nenhum roteador respondeu") + "." + Environment.NewLine + manual),
            _ => ("Roteador não abriu a porta", (status.Message ?? "O roteador recusou") + "." + Environment.NewLine + manual),
        };
    }

    private const int TrayLimit = 5;

    /// <summary>Os downloads que importam primeiro (baixando, depois semeando, depois o resto) e a dica do ícone.</summary>
    private void RefreshTray(double down, double up)
    {
        static int Rank(DownloadItemViewModel i) => i.IsDownloading || i.IsChecking ? 0 : i.IsSeeding ? 1 : i.IsFailed ? 2 : i.IsPaused ? 3 : 4;
        var ordered = _all.OrderBy(Rank).ThenByDescending(i => i.Speed + i.UploadSpeed).ToList();
        var shown = ordered.Take(TrayLimit).ToArray();
        if (!shown.SequenceEqual(TrayItems))
            TrayItems = shown;
        TrayMoreText = ordered.Count > TrayLimit ? $"+ {ordered.Count - TrayLimit} na janela principal" : "";
        HasDownloads = ordered.Count > 0;
        AnyRunning = _all.Any(i => i.IsRunning);

        var downloading = _all.Count(i => i.IsDownloading || i.IsChecking);
        var seeding = _all.Count(i => i.IsSeeding);
        var parts = new List<string>();
        if (downloading > 0)
            parts.Add(downloading == 1 ? "1 baixando" : $"{downloading} baixando");
        if (seeding > 0)
            parts.Add(seeding == 1 ? "1 semeando" : $"{seeding} semeando");
        TrayStatus = parts.Count > 0 ? string.Join(" · ", parts)
            : _all.Count == 0 ? "Nenhum download" : "Nada baixando agora";
        TrayTooltip = $"TRX Torrent · {TrayStatus}" + Environment.NewLine + $"↓ {Format.Speed(down)}   ↑ {Format.Speed(up)}";
    }

    private static (string Value, string Unit) SplitSpeed(double bytesPerSecond)
    {
        var text = Format.Speed(bytesPerSecond);
        var space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..]);
    }

    private static string FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root))
                return "";
            var drive = new DriveInfo(root);
            return $"{root.TrimEnd('\\', '/')} {Format.Bytes(drive.AvailableFreeSpace)} livres";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }
}

/// <summary>Um filtro da barra lateral, com a contagem de downloads.</summary>
public partial class FilterViewModel : ViewModelBase
{
    private readonly string _dotBrushKey;
    private readonly Action<FilterViewModel> _select;

    public FilterViewModel(string id, string label, string dotBrushKey, Action<FilterViewModel> select)
    {
        Id = id;
        Label = label;
        _dotBrushKey = dotBrushKey;
        _select = select;
        // As cores mudam com o tema: avisa a tela para buscar de novo.
        if (Avalonia.Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) => OnPropertyChanged(nameof(DotBrush));
    }

    public string Id { get; }
    public string Label { get; }

    /// <summary>Cor da bolinha no tema atual.</summary>
    public Avalonia.Media.IBrush? DotBrush
        => Avalonia.Application.Current is { } app
           && app.TryGetResource(_dotBrushKey, app.ActualThemeVariant, out var brush)
            ? brush as Avalonia.Media.IBrush
            : null;

    [ObservableProperty] public partial int Count { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }

    [RelayCommand]
    private void Select() => _select(this);
}
