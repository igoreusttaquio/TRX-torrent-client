using TRX.Core.Bandwidth;
using System.Text.Json;
using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>
/// A lista de downloads do app. Guarda uma cópia de cada .torrent e um
/// <c>downloads.json</c> na pasta de dados, para reabrir tudo no próximo início.
/// </summary>
public sealed class DownloadManager : IAsyncDisposable
{
    private const string StateFile = "downloads.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _dataDirectory;
    private readonly HttpClient? _httpClient;
    private readonly PeerListener? _listener;
    private readonly Dht.DhtNode? _dht;
    private readonly DownloadOptions _options;
    private readonly List<ManagedDownload> _downloads = [];
    private readonly List<PendingMagnet> _magnets = [];
    private readonly CancellationTokenSource _closing = new();
    private readonly Timer _bandwidthTimer;
    private BandwidthSettings _bandwidth = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly object _gate = new();
    private HashSet<ManagedDownload> _resumeOnNextStart = [];

    /// <param name="listener">Recebe conexões de outros peers (upload). Sem ele, só conectamos para fora.</param>
    public DownloadManager(string dataDirectory, HttpClient? httpClient, DownloadOptions? options = null,
        PeerListener? listener = null, Dht.DhtNode? dht = null)
    {
        _dht = dht;
        _dataDirectory = dataDirectory;
        _httpClient = httpClient;
        _listener = listener;
        _options = (options ?? new DownloadOptions()) with { Limits = Limits };
        _bandwidthTimer = new Timer(_ => ApplyBandwidth(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
        DefaultDownloadDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Pasta usada quando o download é adicionado sem escolher outra.</summary>
    public string DefaultDownloadDirectory { get; set; }

    public IReadOnlyList<ManagedDownload> Downloads
    {
        get { lock (_gate) return [.. _downloads]; }
    }

    /// <summary>Os limitadores globais, ajustados conforme <see cref="Bandwidth"/> e o horário.</summary>
    public TransferLimits Limits { get; } = new();

    /// <summary>Limites de velocidade e horário do modo alternativo.</summary>
    public BandwidthSettings Bandwidth
    {
        get => _bandwidth;
        set
        {
            _bandwidth = value;
            ApplyBandwidth();
        }
    }

    /// <summary>O modo alternativo (limites do horário) está valendo agora.</summary>
    public bool IsAltSpeedActive { get; private set; }

    /// <summary>Relógio usado para o horário (trocado nos testes).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>Confere o horário e aplica os limites. Roda sozinho a cada 20 segundos.</summary>
    public void ApplyBandwidth()
    {
        var (down, up, alt) = _bandwidth.LimitsAt(Clock());
        Limits.Download.BytesPerSecond = down;
        Limits.Upload.BytesPerSecond = up;
        IsAltSpeedActive = alt;
    }

    /// <summary>Links magnet ainda esperando os metadados.</summary>
    public IReadOnlyList<PendingMagnet> PendingMagnets
    {
        get { lock (_gate) return [.. _magnets]; }
    }

    public event EventHandler<PendingMagnet>? MagnetAdded;

    /// <summary>O magnet saiu da espera: virou download, foi cancelado ou falhou.</summary>
    public event EventHandler<PendingMagnet>? MagnetRemoved;

    /// <summary>Um magnet não conseguiu os metadados (o texto explica).</summary>
    public event EventHandler<string>? MagnetFailed;

    public event EventHandler<ManagedDownload>? DownloadAdded;
    public event EventHandler<ManagedDownload>? DownloadRemoved;

    private string TorrentsDirectory => Path.Combine(_dataDirectory, "torrents");
    private string TorrentPath(InfoHash hash) => Path.Combine(TorrentsDirectory, hash.ToHex() + ".torrent");

    /// <summary>Recarrega a lista salva e retoma o que não estava pausado.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_dataDirectory, StateFile);
        if (!File.Exists(path))
            return;

        SavedState? state;
        try
        {
            await using var stream = File.OpenRead(path);
            state = await JsonSerializer.DeserializeAsync<SavedState>(stream, Json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Arquivo estragado: guarda uma cópia para análise e começa com a lista vazia.
            File.Move(path, path + ".corrompido", overwrite: true);
            return;
        }
        if (state is null)
            return;

        if (!string.IsNullOrWhiteSpace(state.DefaultDownloadDirectory))
            DefaultDownloadDirectory = state.DefaultDownloadDirectory;
        if (state.Bandwidth is not null)
            Bandwidth = state.Bandwidth;

        foreach (var entry in state.Downloads)
        {
            TorrentMetainfo torrent;
            try
            {
                torrent = await TorrentMetainfo.LoadAsync(TorrentPath(InfoHash.FromHex(entry.InfoHash)), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or FormatException or ArgumentException)
            {
                continue; // .torrent apagado ou estragado: some da lista
            }

            Bitfield? have = null;
            if (entry.Have is { Length: > 0 } saved)
            {
                try
                {
                    have = Bitfield.FromBytes(Convert.FromBase64String(saved), torrent.PieceCount);
                }
                catch (Exception e) when (e is FormatException or PeerProtocolException)
                {
                    // Bitfield estragado: o disco é conferido de novo.
                }
            }

            var download = Create(torrent, entry.DownloadDirectory, entry.AddedAt, have, entry.VerifiedBytes, entry.Completed,
                entry.Uploaded, entry.Downloaded, FileSelection.Except(torrent, entry.Skipped));
            if (!entry.Paused)
                download.Start(); // concluídos voltam a semear
        }

        foreach (var magnet in state.Magnets)
        {
            try
            {
                StartMagnet(MagnetLink.Parse(magnet.Link), magnet.Link, magnet.DownloadDirectory, magnet.AddedAt);
            }
            catch (TorrentFormatException)
            {
            }
        }
    }

    /// <summary>
    /// Adiciona um link magnet. Se o torrent já está na lista, devolve o download existente;
    /// senão o link fica em <see cref="PendingMagnets"/> até os metadados chegarem.
    /// </summary>
    public async Task<ManagedDownload?> AddMagnetAsync(string text, string? downloadDirectory = null)
    {
        var link = MagnetLink.Parse(text);
        lock (_gate)
        {
            if (_downloads.FirstOrDefault(d => d.Torrent.InfoHash == link.InfoHash) is { } existing)
                return existing;
            if (_magnets.Any(m => m.Link.InfoHash == link.InfoHash))
                return null;
        }
        StartMagnet(link, text.Trim(), downloadDirectory ?? DefaultDownloadDirectory, DateTimeOffset.UtcNow);
        await SaveAsync().ConfigureAwait(false);
        return null;
    }

    /// <summary>Desiste de um magnet que ainda não recebeu os metadados.</summary>
    public async Task CancelMagnetAsync(PendingMagnet magnet)
    {
        magnet.Cancel();
        lock (_gate)
        {
            if (!_magnets.Remove(magnet))
                return;
        }
        MagnetRemoved?.Invoke(this, magnet);
        await SaveAsync().ConfigureAwait(false);
    }

    private void StartMagnet(MagnetLink link, string text, string directory, DateTimeOffset addedAt)
    {
        var magnet = new PendingMagnet(link, text, directory, addedAt);
        lock (_gate)
            _magnets.Add(magnet);
        MagnetAdded?.Invoke(this, magnet);
        _ = ResolveMagnetAsync(magnet);
    }

    private async Task ResolveMagnetAsync(PendingMagnet magnet)
    {
        string? error = null;
        try
        {
            var port = _listener?.Port is > 0 and var p ? p : _options.Port;
            var info = await magnet.FetchAsync(_options.UseTrackers ? _httpClient : null, _dht, port, _closing.Token)
                .ConfigureAwait(false);
            var bytes = TorrentMetainfo.BuildTorrentFile(info, magnet.Link.InfoHash, magnet.Link.Trackers);
            lock (_gate)
                _magnets.Remove(magnet);
            var download = await AddBytesAsync(bytes, magnet.DownloadDirectory, start: true, magnet.AddedAt).ConfigureAwait(false);
            download.AddPeers(magnet.KnownPeers);
            MagnetRemoved?.Invoke(this, magnet);
            return;
        }
        catch (OperationCanceledException)
        {
            return; // cancelado pelo usuário ou app fechando: continua salvo
        }
        catch (Exception e) when (e is TorrentFormatException or IOException or UnauthorizedAccessException)
        {
            error = e.Message;
        }

        lock (_gate)
            _magnets.Remove(magnet);
        MagnetRemoved?.Invoke(this, magnet);
        MagnetFailed?.Invoke(this, $"{magnet.Link.Title}: {error}");
        await SaveQuietlyAsync().ConfigureAwait(false);
    }

    /// <summary>Adiciona um .torrent. Se ele já está na lista, devolve o existente.</summary>
    public async Task<ManagedDownload> AddAsync(string torrentFile, string? downloadDirectory = null, bool start = true,
        CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(torrentFile, cancellationToken).ConfigureAwait(false);
        return await AddBytesAsync(bytes, downloadDirectory, start, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ManagedDownload> AddBytesAsync(byte[] bytes, string? downloadDirectory, bool start,
        DateTimeOffset addedAt, CancellationToken cancellationToken = default)
    {
        var torrent = TorrentMetainfo.Parse(bytes);

        lock (_gate)
        {
            if (_downloads.FirstOrDefault(d => d.Torrent.InfoHash == torrent.InfoHash) is { } existing)
                return existing;
        }

        Directory.CreateDirectory(TorrentsDirectory);
        await File.WriteAllBytesAsync(TorrentPath(torrent.InfoHash), bytes, cancellationToken).ConfigureAwait(false);

        // Arquivos suspeitos (programa disfarçado de vídeo, por exemplo) já vêm desmarcados.
        var download = Create(torrent, downloadDirectory ?? DefaultDownloadDirectory, addedAt, null, 0, false,
            selection: FileSelection.Default(torrent));
        if (start)
            download.Start();
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return download;
    }

    public async Task PauseAsync(ManagedDownload download)
    {
        await download.PauseAsync().ConfigureAwait(false);
        await SaveAsync().ConfigureAwait(false);
    }

    public async Task ResumeAsync(ManagedDownload download)
    {
        download.Start();
        await SaveAsync().ConfigureAwait(false);
    }

    /// <summary>Tira da lista. Com <paramref name="deleteFiles"/>, apaga também o que foi baixado.</summary>
    public async Task RemoveAsync(ManagedDownload download, bool deleteFiles)
    {
        await download.PauseAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (!_downloads.Remove(download))
                return;
        }

        File.Delete(TorrentPath(download.Torrent.InfoHash));
        Storage.TorrentStorage.DeleteParts(download.DownloadDirectory, download.Torrent.InfoHash);
        if (deleteFiles)
        {
            var content = download.ContentPath;
            if (download.Torrent.IsMultiFile && Directory.Exists(content))
                Directory.Delete(content, recursive: true);
            else if (File.Exists(content))
                File.Delete(content);
        }

        DownloadRemoved?.Invoke(this, download);
        await SaveAsync().ConfigureAwait(false);
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        HashSet<ManagedDownload> resume;
        lock (_gate)
            resume = _resumeOnNextStart;
        var state = new SavedState
        {
            DefaultDownloadDirectory = DefaultDownloadDirectory,
            Bandwidth = _bandwidth,
            Downloads = Downloads.Select(d =>
            {
                var status = d.GetStatus();
                var have = d.GetHave();
                return new SavedDownload
                {
                    InfoHash = d.Torrent.InfoHash.ToHex(),
                    DownloadDirectory = d.DownloadDirectory,
                    AddedAt = d.AddedAt,
                    Paused = !d.IsRunning && !resume.Contains(d),
                    Completed = d.IsCompleted,
                    VerifiedBytes = status.BytesVerified,
                    Uploaded = d.TotalUploaded,
                    Downloaded = d.TotalDownloaded,
                    Have = have is null ? null : Convert.ToBase64String(have.ToBytes()),
                    Skipped = d.Selection.IsAll ? null : [.. d.Selection.Skipped],
                };
            }).ToList(),
            Magnets = PendingMagnets.Select(m => new SavedMagnet
            {
                Link = m.Text,
                DownloadDirectory = m.DownloadDirectory,
                AddedAt = m.AddedAt,
            }).ToList(),
        };

        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            var path = Path.Combine(_dataDirectory, StateFile);
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, state, Json, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true); // nunca deixa um arquivo pela metade
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private ManagedDownload Create(TorrentMetainfo torrent, string directory, DateTimeOffset addedAt,
        Bitfield? have, long verifiedBytes, bool completed, long uploaded = 0, long downloaded = 0,
        FileSelection? selection = null)
    {
        var download = new ManagedDownload(
            torrent, directory, addedAt, _options, _httpClient, _listener, have, verifiedBytes, completed,
            uploaded, downloaded, _dht, selection);
        download.StateChanged += (_, _) => _ = SaveQuietlyAsync();
        lock (_gate)
            _downloads.Add(download);
        DownloadAdded?.Invoke(this, download);
        return download;
    }

    private async Task SaveQuietlyAsync()
    {
        try
        {
            await SaveAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// Ao fechar o app: para tudo, mas grava quem estava rodando como não pausado,
    /// para retomar no próximo início.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await _bandwidthTimer.DisposeAsync().ConfigureAwait(false);
        var running = Downloads.Where(d => d.IsRunning).ToList();
        lock (_gate)
            _resumeOnNextStart = [.. running];
        await Task.WhenAll(running.Select(d => d.PauseAsync())).ConfigureAwait(false);
        await SaveAsync().ConfigureAwait(false);
    }

    private sealed class SavedState
    {
        public string? DefaultDownloadDirectory { get; set; }
        public List<SavedDownload> Downloads { get; set; } = [];
        public List<SavedMagnet> Magnets { get; set; } = [];
        public BandwidthSettings? Bandwidth { get; set; }
    }

    private sealed class SavedMagnet
    {
        public string Link { get; set; } = "";
        public string DownloadDirectory { get; set; } = "";
        public DateTimeOffset AddedAt { get; set; }
    }

    private sealed class SavedDownload
    {
        public string InfoHash { get; set; } = "";
        public string DownloadDirectory { get; set; } = "";
        public DateTimeOffset AddedAt { get; set; }
        public bool Paused { get; set; }
        public bool Completed { get; set; }
        public long VerifiedBytes { get; set; }
        public long Uploaded { get; set; }
        public long Downloaded { get; set; }

        /// <summary>Bitfield em base64: retomar sem conferir o disco inteiro.</summary>
        public string? Have { get; set; }

        /// <summary>Índices dos arquivos que o usuário deixou de fora (null = todos).</summary>
        public List<int>? Skipped { get; set; }
    }
}
