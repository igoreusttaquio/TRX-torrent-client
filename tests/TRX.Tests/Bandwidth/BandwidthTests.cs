using System.Diagnostics;
using TRX.Core.Bandwidth;
using TRX.Core.Downloads;
using TRX.Tests.Support;

namespace TRX.Tests.Bandwidth;

public class BandwidthTests
{
    // 2026-12-07 é uma segunda-feira.
    private static DateTime Monday(int hour, int minute = 0) => new(2026, 12, 7, hour, minute, 0);

    [Fact]
    public void Horario_de_dia_vale_so_nos_dias_marcados()
    {
        var settings = new BandwidthSettings { ScheduleEnabled = true, StartMinute = 8 * 60, EndMinute = 18 * 60, Days = DaysOfWeek.Weekdays };
        Assert.True(settings.IsAltActive(Monday(8)));
        Assert.True(settings.IsAltActive(Monday(17, 59)));
        Assert.False(settings.IsAltActive(Monday(18)));
        Assert.False(settings.IsAltActive(Monday(7, 59)));
        Assert.False(settings.IsAltActive(Monday(10).AddDays(-1))); // domingo
        Assert.Equal(Monday(18), settings.NextChange(Monday(9)));
    }

    [Fact]
    public void Horario_que_passa_da_meia_noite_conta_pelo_dia_em_que_comeca()
    {
        var settings = new BandwidthSettings { ScheduleEnabled = true, StartMinute = 23 * 60, EndMinute = 7 * 60, Days = DaysOfWeek.Sunday };
        Assert.True(settings.IsAltActive(Monday(23).AddDays(-1)));  // domingo 23h
        Assert.True(settings.IsAltActive(Monday(6)));              // segunda 6h, começou domingo
        Assert.False(settings.IsAltActive(Monday(23)));            // segunda 23h, não marcado
        Assert.False(settings.IsAltActive(Monday(7)));
    }

    [Fact]
    public void Ligado_a_mao_vale_sempre_e_desligado_usa_os_limites_normais()
    {
        var settings = new BandwidthSettings { DownloadKiB = 1000, UploadKiB = 200, AltDownloadKiB = 50, AltUploadKiB = 10 };
        Assert.Equal((1000 * 1024L, 200 * 1024L, false), settings.LimitsAt(Monday(12)));
        Assert.Equal((50 * 1024L, 10 * 1024L, true), (settings with { AltManual = true }).LimitsAt(Monday(12)));
        Assert.Null((settings with { AltManual = true }).NextChange(Monday(12)));
    }

    [Fact]
    public async Task Limitador_segura_a_media()
    {
        var limiter = new RateLimiter { BytesPerSecond = 200_000 };
        var clock = Stopwatch.StartNew();
        // 1 s de folga no balde vazio, depois 400 KB a 200 KB/s: cerca de 2 s.
        for (var i = 0; i < 25; i++)
            await limiter.ConsumeAsync(16_000, CancellationToken.None);
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.6, 3.5);

        limiter.BytesPerSecond = 0;
        clock.Restart();
        for (var i = 0; i < 100; i++)
            await limiter.ConsumeAsync(1_000_000, CancellationToken.None);
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task Download_respeita_o_limite_global()
    {
        var torrent = TestTorrent.Create(32 * 1024, ("lento.bin", 400_000));
        using var dir = new TempDirectory();
        await using var seeder = new TestSeeder(torrent);
        var limits = new TransferLimits();
        limits.Download.BytesPerSecond = 200_000;
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path,
            new DownloadOptions { UseTrackers = false, SeedAfterCompletion = false, Limits = limits });
        downloader.AddPeers([seeder.EndPoint]);

        var clock = Stopwatch.StartNew();
        await downloader.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        // Sem limite leva milissegundos; com 200 KB/s, 400 KB passam de 1 s mesmo com o balde inicial.
        Assert.True(clock.Elapsed > TimeSpan.FromSeconds(0.9), $"Terminou em {clock.Elapsed}");
    }

    [Fact]
    public async Task Gerenciador_aplica_o_horario_e_salva_os_limites()
    {
        using var root = new TempDirectory();
        var settings = new BandwidthSettings
        {
            DownloadKiB = 0, UploadKiB = 100, AltDownloadKiB = 300, AltUploadKiB = 30,
            ScheduleEnabled = true, StartMinute = 8 * 60, EndMinute = 18 * 60, Days = DaysOfWeek.All,
        };
        await using (var manager = new DownloadManager(root.Path, null, new DownloadOptions { UseTrackers = false }))
        {
            manager.Clock = () => Monday(10);
            manager.Bandwidth = settings;
            Assert.True(manager.IsAltSpeedActive);
            Assert.Equal(300 * 1024, manager.Limits.Download.BytesPerSecond);

            manager.Clock = () => Monday(20);
            manager.ApplyBandwidth();
            Assert.False(manager.IsAltSpeedActive);
            Assert.Equal(0, manager.Limits.Download.BytesPerSecond);
            Assert.Equal(100 * 1024, manager.Limits.Upload.BytesPerSecond);
            await manager.SaveAsync();
        }

        await using var again = new DownloadManager(root.Path, null, new DownloadOptions { UseTrackers = false });
        await again.LoadAsync();
        Assert.Equal(settings, again.Bandwidth);
    }
}
