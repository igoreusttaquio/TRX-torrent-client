using TRX.Core.Torrents;
using TRX.Core.Trackers;

namespace TRX.Tests.Trackers;

/// <summary>
/// Trackers UDP públicos conhecem a ISO do Ubuntu e devolvem peers. Só anuncia (não baixa nada)
/// e avisa que saiu no fim. Precisa de internet. Para pular: dotnet test --filter "Category!=Network"
/// </summary>
[Trait("Category", "Network")]
public class PublicUdpTrackerIntegrationTests
{
    private static readonly Uri[] Trackers =
    [
        new("udp://tracker.opentrackr.org:1337/announce"),
        new("udp://open.stealth.si:80/announce"),
        new("udp://tracker.torrent.eu.org:451/announce"),
    ];

    [Fact]
    public async Task Tracker_UDP_publico_devolve_peers_da_ISO_do_Ubuntu()
    {
        var torrent = await TorrentMetainfo.LoadAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "ubuntu-24.04.5-live-server-amd64.iso.torrent"));
        var client = new UdpTrackerClient();
        var request = new TrackerAnnounceRequest(
            torrent.InfoHash, PeerId.Generate(), Port: 6881,
            Uploaded: 0, Downloaded: 0, Left: torrent.TotalLength, TrackerEvent.Started, NumWant: 50);

        var errors = new List<string>();
        foreach (var url in Trackers)
        {
            try
            {
                var response = await client.AnnounceAsync(url, request);
                try
                {
                    await client.AnnounceAsync(url, request with { Event = TrackerEvent.Stopped });
                }
                catch (TrackerException)
                {
                }
                Assert.NotEmpty(response.Peers);
                return;
            }
            catch (TrackerException e)
            {
                errors.Add($"{url.Host}: {e.Message}");
            }
        }
        Assert.Fail("Nenhum tracker UDP respondeu: " + string.Join("; ", errors));
    }
}
