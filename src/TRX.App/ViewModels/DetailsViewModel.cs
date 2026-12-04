using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.Core.Downloads;
using TRX.Core.Torrents;

namespace TRX.App.ViewModels;

/// <summary>O painel de detalhes do download selecionado: geral, arquivos, peers, pedaços e trackers.</summary>
public partial class DetailsViewModel : ViewModelBase
{
    private readonly Dictionary<string, PeerRowViewModel> _peers = [];
    private readonly Dictionary<string, TrackerRowViewModel> _trackers = [];

    public DetailsViewModel(DownloadItemViewModel item)
    {
        Item = item;
        var torrent = item.Download.Torrent;
        InfoHash = torrent.InfoHash.ToHex();
        Files = [.. torrent.Files.Select((f, i) => new FileRowViewModel(item, f, i, SetWanted)).OrderByDescending(f => f.Length)];
        CanChooseFiles = Files.Count > 1;
        FilesCount = Files.Count.ToString();
        PiecesCount = Format.Count(torrent.PieceCount);
        Refresh();
    }

    public DownloadItemViewModel Item { get; }
    public string InfoHash { get; }
    public string FolderPath => Item.Download.Torrent.IsMultiFile ? Item.Download.ContentPath : Item.Download.DownloadDirectory;

    public ObservableCollection<FactViewModel> Facts { get; } = [];
    public IReadOnlyList<FileRowViewModel> Files { get; }
    public ObservableCollection<PeerRowViewModel> Peers { get; } = [];
    public ObservableCollection<TrackerRowViewModel> Trackers { get; } = [];
    public string FilesCount { get; }

    /// <summary>Com um arquivo só não há o que escolher: as caixas somem.</summary>
    public bool CanChooseFiles { get; }

    [ObservableProperty] public partial string SelectionSummary { get; set; } = "";
    [ObservableProperty] public partial bool IsPartial { get; set; }

    private async void SetWanted(FileRowViewModel file, bool wanted)
    {
        try
        {
            await Item.Download.SetFileWantedAsync(file.Index, wanted);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Item.ReportError("Não deu para mudar a escolha: " + e.Message);
        }
        Refresh();
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task SelectAllAsync(string? which)
    {
        var download = Item.Download;
        var selection = which switch
        {
            "none" => download.Selection.WithAll(false),
            "safe" => Files.Aggregate(download.Selection.WithAll(true), (s, f) => f.HasRisk ? s.With(f.Index, false) : s),
            _ => download.Selection.WithAll(true),
        };
        await download.SetSelectionAsync(selection);
        Refresh();
    }

    public bool HasRiskyFiles => Files.Any(f => f.HasRisk);
    public string PiecesCount { get; }

    [ObservableProperty] public partial string Subtitle { get; set; } = "";
    [ObservableProperty] public partial string PeersCount { get; set; } = "0";
    [ObservableProperty] public partial string TrackersCount { get; set; } = "0";
    [ObservableProperty] public partial PieceState[] Pieces { get; set; } = [];
    [ObservableProperty] public partial int[] Availability { get; set; } = [];
    [ObservableProperty] public partial int PlayerPiece { get; set; } = -1;
    [ObservableProperty] public partial string AvailabilityText { get; set; } = "";
    [ObservableProperty] public partial string PiecesLegendHave { get; set; } = "";
    [ObservableProperty] public partial string PiecesLegendWindow { get; set; } = "";
    [ObservableProperty] public partial bool IsStreaming { get; set; }
    [ObservableProperty] public partial double[] ChartDown { get; set; } = [];
    [ObservableProperty] public partial double[] ChartUp { get; set; } = [];
    [ObservableProperty] public partial bool HasPeers { get; set; }

    public void Refresh()
    {
        var item = Item;
        var download = item.Download;
        var torrent = download.Torrent;
        var status = item.Status;
        var details = item.Details ?? download.GetDetails();

        var window = details.Pieces.Count(p => p == PieceState.Window);
        IsStreaming = details.PlayerPiece >= 0;
        PlayerPiece = details.PlayerPiece;
        Subtitle = !IsStreaming ? $"Adicionado em {Format.Date(download.AddedAt)} · {FolderPath}"
            : window == 0 ? "Tocando no player · o trecho à frente já está baixado"
            : $"Tocando no player · baixando em ordem os {window} {(window == 1 ? "pedaço" : "pedaços")} à frente";

        var have = details.Pieces.Count(p => p == PieceState.Have);
        SetFacts(
            ("Tamanho", download.Selection.IsAll
                ? $"{Format.Bytes(torrent.TotalLength)} em {torrent.Files.Count} {(torrent.Files.Count == 1 ? "arquivo" : "arquivos")}"
                : $"{Format.Bytes(download.Selection.WantedBytes)} escolhidos de {Format.Bytes(torrent.TotalLength)}"),
            ("Pedaços", $"{PiecesCount} × {Format.Bytes(torrent.PieceLength)} ({Format.Count(have)} com você)"),
            ("Recebido", Format.Bytes(download.TotalDownloaded)),
            ("Enviado", Format.Bytes(download.TotalUploaded)),
            ("Ratio", Format.Ratio(download.Ratio)),
            ("Disponibilidade", details.Availability.Length == 0 ? "—" : AverageCopies(details) + " cópias"),
            ("Adicionado", Format.Date(download.AddedAt)),
            ("Tempo ativo", item.IsRunning ? Format.Duration(details.ActiveTime) : "Parado"),
            ("Desperdiçado", details.WastedBytes == 0 ? "Nada" : $"{Format.Bytes(details.WastedBytes)} (pedaços com erro)"),
            ("Conexões", item.IsRunning ? $"{status.ConnectedPeers} conectados · {status.KnownPeers} conhecidos" : "—"));

        var selection = download.Selection;
        foreach (var file in Files)
        {
            file.SetWantedSilently(selection.IsWanted(file.Index));
            file.Refresh(details.Pieces, torrent, item.IsPlaying);
        }
        IsPartial = !selection.IsAll;
        var chosen = Files.Count - selection.SkippedCount;
        SelectionSummary = selection.IsAll
            ? $"Baixando todos os {Files.Count} arquivos · {Format.Bytes(torrent.TotalLength)}"
            : chosen == 0
                ? "Nenhum arquivo marcado: nada vai ser baixado"
                : $"Baixando {chosen} de {Files.Count} arquivos · {Format.Bytes(selection.WantedBytes)} de {Format.Bytes(torrent.TotalLength)}";

        SyncPeers(details.Peers);
        SyncTrackers(details.Trackers);

        Pieces = details.Pieces;
        if (details.Availability.Length == 0 || details.Peers.Count == 0)
        {
            Availability = [];
            AvailabilityText = item.IsRunning ? "Sem peers conectados agora" : "Aparece com o download rodando";
        }
        else
        {
            // Pedaços que você já tem e ninguém mais tem não são risco: ficam neutros (-1).
            Availability = [.. details.Availability.Select((c, i) => c == 0 && details.Pieces[i] == PieceState.Have ? -1 : c)];
            var missing = details.Availability.Where((_, i) => details.Pieces[i] != PieceState.Have).ToList();
            AvailabilityText = missing.Count == 0
                ? $"média {AverageCopies(details)} cópias · você já tem tudo"
                : $"mín. {missing.Min()} · média {AverageCopies(details)} cópias";
        }
        PiecesLegendHave = $"Baixado e conferido ({Format.Count(have)})";
        PiecesLegendWindow = $"Janela de streaming ({Format.Count(window)})";

        ChartDown = item.DownloadHistory.Last(DownloadItemViewModel.HistorySeconds);
        ChartUp = item.UploadHistory.Last(DownloadItemViewModel.HistorySeconds);
    }

    private static string AverageCopies(TorrentDetails details)
        => Format.Number(details.Availability.Average());

    private void SetFacts(params (string Key, string Value)[] facts)
    {
        if (Facts.Count != facts.Length)
        {
            Facts.Clear();
            foreach (var (key, value) in facts)
                Facts.Add(new FactViewModel(key) { Value = value });
            return;
        }
        for (var i = 0; i < facts.Length; i++)
            Facts[i].Value = facts[i].Value;
    }

    private void SyncPeers(IReadOnlyList<PeerInfo> peers)
    {
        var seen = new HashSet<string>();
        foreach (var peer in peers)
        {
            var key = peer.EndPoint.ToString();
            seen.Add(key);
            if (!_peers.TryGetValue(key, out var row))
                _peers[key] = row = new PeerRowViewModel(peer);
            row.Update(peer);
        }
        foreach (var gone in _peers.Keys.Where(k => !seen.Contains(k)).ToList())
            _peers.Remove(gone);

        var ordered = _peers.Values
            .OrderByDescending(p => p.DownSpeed + p.UpSpeed)
            .ThenByDescending(p => p.Progress)
            .ThenBy(p => p.Address, StringComparer.Ordinal)
            .ToList();
        Peers.SyncTo(ordered);
        PeersCount = Peers.Count.ToString();
        HasPeers = Peers.Count > 0;
    }

    private void SyncTrackers(IReadOnlyList<TrackerInfo> trackers)
    {
        var rows = new List<TrackerRowViewModel>();
        foreach (var tracker in trackers)
        {
            if (!_trackers.TryGetValue(tracker.Url, out var row))
                _trackers[tracker.Url] = row = new TrackerRowViewModel(tracker.Url);
            row.Update(tracker);
            rows.Add(row);
        }
        Trackers.SyncTo(rows);
        TrackersCount = Trackers.Count.ToString();
    }

    [RelayCommand]
    private void Watch(FileRowViewModel file) => Item.WatchFile(file.Index);
}

public partial class FactViewModel(string key) : ViewModelBase
{
    public string Key { get; } = key;
    [ObservableProperty] public partial string Value { get; set; } = "";
}

/// <summary>Um arquivo do torrent na aba Arquivos.</summary>
public partial class FileRowViewModel : ViewModelBase
{
    private readonly TorrentFile _file;
    private readonly Action<FileRowViewModel, bool>? _setWanted;
    private bool _syncing;

    public FileRowViewModel(DownloadItemViewModel item, TorrentFile file, int index, Action<FileRowViewModel, bool>? setWanted = null)
    {
        _file = file;
        _setWanted = setWanted;
        _syncing = true;
        IsWanted = item.Download.Selection.IsWanted(index);
        _syncing = false;
        Index = index;
        // Em torrents de vários arquivos, o primeiro nível é a pasta do torrent: não repete.
        var parts = file.Path.Count > 1 && file.Path[0] == item.Download.Torrent.Name ? file.Path.Skip(1) : file.Path;
        Name = string.Join(" / ", parts);
        Length = file.Length;
        SizeText = Format.Bytes(file.Length);
        IsVideo = item.IsVideoFile(index);
        RiskReason = item.RiskReason(index);
    }

    /// <summary>Por que esse arquivo pede cuidado (programa, script…), ou null.</summary>
    public string? RiskReason { get; }
    public bool HasRisk => RiskReason is not null;
    public bool IsPlainFile => !IsVideo && !HasRisk;

    public int Index { get; }
    public string Name { get; }
    public long Length { get; }
    public string SizeText { get; }
    public bool IsVideo { get; }

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";

    /// <summary>Marcado para baixar. Mudar pela caixa avisa o download.</summary>
    [ObservableProperty] public partial bool IsWanted { get; set; }

    partial void OnIsWantedChanged(bool value)
    {
        if (!_syncing)
            _setWanted?.Invoke(this, value);
    }

    public void SetWantedSilently(bool wanted)
    {
        _syncing = true;
        IsWanted = wanted;
        _syncing = false;
    }

    /// <summary>Soma a parte de cada pedaço baixado que cai dentro deste arquivo.</summary>
    public void Refresh(PieceState[] pieces, TorrentMetainfo torrent, bool playing)
    {
        if (!IsWanted)
        {
            // Fora do download: o que estiver nos pedaços divididos fica guardado à parte, não no arquivo.
            Progress = 0;
            ProgressText = "Fora";
            return;
        }
        if (_file.Length == 0 || pieces.Length == 0)
        {
            Progress = 100;
            ProgressText = "100%";
            return;
        }
        var start = _file.Offset;
        var end = _file.Offset + _file.Length;
        var first = (int)(start / torrent.PieceLength);
        var last = (int)((end - 1) / torrent.PieceLength);
        long have = 0;
        for (var p = first; p <= last && p < pieces.Length; p++)
        {
            if (pieces[p] != PieceState.Have)
                continue;
            var pieceStart = (long)p * torrent.PieceLength;
            var pieceEnd = pieceStart + torrent.GetPieceSize(p);
            have += Math.Min(end, pieceEnd) - Math.Max(start, pieceStart);
        }
        var fraction = (double)have / _file.Length;
        Progress = fraction * 100;
        ProgressText = fraction >= 1 ? "100%" : Format.Percent(fraction);
    }
}

/// <summary>Um peer conectado na aba Peers. A velocidade vem da diferença entre duas leituras.</summary>
public partial class PeerRowViewModel : ViewModelBase
{
    private long _lastDown = -1;
    private long _lastUp = -1;
    private DateTime _lastTime;

    public PeerRowViewModel(PeerInfo peer)
    {
        // Conexões IPv4 recebidas pelo socket de duas pilhas chegam como ::ffff:a.b.c.d.
        var address = peer.EndPoint.Address.IsIPv4MappedToIPv6 ? peer.EndPoint.Address.MapToIPv4() : peer.EndPoint.Address;
        Address = address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{address}]:{peer.EndPoint.Port}"
            : $"{address}:{peer.EndPoint.Port}";
        Client = peer.Client;
        Connection = (peer.Incoming ? "Entrada" : "Saída")
                     + (address.AddressFamily == AddressFamily.InterNetworkV6 ? " · IPv6" : "");
    }

    public string Address { get; }
    public string Client { get; }
    public string Connection { get; }
    public double DownSpeed { get; private set; }
    public double UpSpeed { get; private set; }

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial string DownText { get; set; } = "";
    [ObservableProperty] public partial string UpText { get; set; } = "";
    [ObservableProperty] public partial string StateTip { get; set; } = "";

    public void Update(PeerInfo peer)
    {
        var now = DateTime.UtcNow;
        var seconds = Math.Max(0.001, (now - _lastTime).TotalSeconds);
        DownSpeed = _lastDown < 0 ? 0 : 0.5 * DownSpeed + 0.5 * Math.Max(0, peer.Downloaded - _lastDown) / seconds;
        UpSpeed = _lastUp < 0 ? 0 : 0.5 * UpSpeed + 0.5 * Math.Max(0, peer.Uploaded - _lastUp) / seconds;
        _lastDown = peer.Downloaded;
        _lastUp = peer.Uploaded;
        _lastTime = now;

        Progress = peer.Progress * 100;
        ProgressText = peer.Progress >= 1 ? "100%" : Format.Number(peer.Progress * 100, "0") + "%";
        DownText = Format.Speed(DownSpeed);
        UpText = Format.Speed(UpSpeed);
        StateTip = string.Join(" · ", new[]
        {
            peer.PeerChoking ? "Não está enviando para você" : "Enviando para você",
            peer.AmChoking ? "você não envia para ele" : "você envia para ele",
            peer.PeerInterested ? "quer seus pedaços" : null,
        }.Where(s => s is not null));
    }
}

/// <summary>Um tracker na aba Trackers.</summary>
public partial class TrackerRowViewModel(string url) : ViewModelBase
{
    public string Url { get; } = url;

    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial string Seeds { get; set; } = "—";
    [ObservableProperty] public partial string Leechers { get; set; } = "—";
    [ObservableProperty] public partial string PeersReceived { get; set; } = "—";
    [ObservableProperty] public partial string NextText { get; set; } = "—";
    [ObservableProperty] public partial bool IsWorking { get; set; }
    [ObservableProperty] public partial bool IsError { get; set; }
    [ObservableProperty] public partial bool IsIdle { get; set; }

    public void Update(TrackerInfo info)
    {
        StatusText = info.State switch
        {
            TrackerState.Working => "Funcionando",
            TrackerState.Error => "Erro",
            TrackerState.Unsupported => "Não suportado",
            TrackerState.Stopped => "Parado",
            TrackerState.Updating => "Anunciando",
            _ => "Aguardando",
        };
        IsWorking = info.State == TrackerState.Working;
        IsError = info.State == TrackerState.Error;
        IsIdle = !IsWorking && !IsError;
        var isDht = Url == TorrentDownloader.DhtName;
        if (isDht && info.State == TrackerState.Waiting)
            StatusText = "Procurando";
        Message = info.Message ?? (info.State != TrackerState.Waiting ? null
            : isDht ? "Rede distribuída: acha peers sem tracker"
            : "Usado se o tracker atual falhar ou der poucos peers");
        Seeds = info.Seeders?.ToString() ?? "—";
        Leechers = info.Leechers?.ToString() ?? "—";
        PeersReceived = info.State == TrackerState.Working ? info.PeersReceived.ToString() : "—";
        NextText = info.NextAnnounce is { } next ? "em " + Format.Countdown(next - DateTimeOffset.UtcNow) : "—";
    }
}
