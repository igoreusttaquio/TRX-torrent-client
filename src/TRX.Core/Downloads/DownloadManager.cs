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
        _options = options ?? new DownloadOptions();
        DefaultDownloadDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Pasta usada quando o download é adicionado sem escolher outra.</summary>
    public string DefaultDownloadDirectory { get; set; }

    public IReadOnlyList<ManagedDownload> Downloads
    {
        get { lock (_gate) return [.. _downloads]; }
    }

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
                entry.Uploaded, entry.Downloaded);
            if (!entry.Paused)
                download.Start(); // concluídos voltam a semear
        }
    }

    /// <summary>Adiciona um .torrent. Se ele já está na lista, devolve o existente.</summary>
    public async Task<ManagedDownload> AddAsync(string torrentFile, string? downloadDirectory = null, bool start = true,
        CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(torrentFile, cancellationToken).ConfigureAwait(false);
        var torrent = TorrentMetainfo.Parse(bytes);

        lock (_gate)
        {
            if (_downloads.FirstOrDefault(d => d.Torrent.InfoHash == torrent.InfoHash) is { } existing)
                return existing;
        }

        Directory.CreateDirectory(TorrentsDirectory);
        await File.WriteAllBytesAsync(TorrentPath(torrent.InfoHash), bytes, cancellationToken).ConfigureAwait(false);

        var download = Create(torrent, downloadDirectory ?? DefaultDownloadDirectory, DateTimeOffset.UtcNow, null, 0, false);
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
                };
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
        Bitfield? have, long verifiedBytes, bool completed, long uploaded = 0, long downloaded = 0)
    {
        var download = new ManagedDownload(
            torrent, directory, addedAt, _options, _httpClient, _listener, have, verifiedBytes, completed,
            uploaded, downloaded, _dht);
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
    }
}
