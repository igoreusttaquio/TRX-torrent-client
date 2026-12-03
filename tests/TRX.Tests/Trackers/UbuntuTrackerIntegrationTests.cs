using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Tests.Trackers;

/// <summary>
/// Critério de aceite da fase 1: o tracker real do Ubuntu devolve peers.
/// Usa a versão mais recente: o tracker do Ubuntu deixa de aceitar ISOs antigas
/// (a 24.04.3 já responde "not authorized"). Precisa de internet. Para pular: dotnet test --filter "Category!=Network"
/// </summary>
[Trait("Category", "Network")]
public class UbuntuTrackerIntegrationTests
{
    [Fact]
    public async Task Tracker_do_Ubuntu_devolve_peers()
    {
        var torrent = await TorrentMetainfo.LoadAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.5-live-server-amd64.iso.torrent"));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var client = new HttpTrackerClient(http);
        var request = new TrackerAnnounceRequest(
            torrent.InfoHash, PeerId.Generate(), Port: 6881,
            Uploaded: 0, Downloaded: 0, Left: torrent.TotalLength, TrackerEvent.Started, NumWant: 50);

        Assert.Equal("a3b4136a174e30b121a6bb6ab75b577ea7eda5f3", torrent.InfoHash.ToHex());
        var urls = torrent.Trackers.Select(tier => tier[0]).ToList();
        var (url, response) = await AnnounceWithRetryAsync(client, urls, request);

        Assert.NotEmpty(response.Peers);
        Assert.True(response.Interval > TimeSpan.Zero);

        // Avisa o tracker que saímos, para não ficar na lista dele.
        try
        {
            await client.AnnounceAsync(url, request with { Event = TrackerEvent.Stopped });
        }
        catch (TrackerException)
        {
            // Melhor esforço: o tracker esquece o peer sozinho depois do intervalo.
        }
    }

    /// <summary>
    /// O tracker do Ubuntu às vezes responde 503 e muitas vezes devolve a lista vazia:
    /// a maioria dos seeds é IPv6 e ele só manda os poucos que servem para quem pergunta.
    /// Por isso alterna entre os trackers do torrent, com até 12 tentativas.
    /// </summary>
    private static async Task<(Uri Url, TrackerAnnounceResponse Response)> AnnounceWithRetryAsync(
        HttpTrackerClient client, IReadOnlyList<Uri> urls, TrackerAnnounceRequest request)
    {
        const int attempts = 12;
        for (var attempt = 0; ; attempt++)
        {
            var url = urls[attempt % urls.Count];
            try
            {
                var response = await client.AnnounceAsync(url, request);
                if (response.Peers.Count > 0 || attempt == attempts - 1)
                    return (url, response);
            }
            catch (TrackerException e) when (attempt < attempts - 1 && e.Message.Contains("HTTP 5"))
            {
            }
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}
