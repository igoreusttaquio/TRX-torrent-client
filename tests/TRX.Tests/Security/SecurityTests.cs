using TRX.Core.Downloads;
using TRX.Core.Security;
using TRX.Tests.Support;

namespace TRX.Tests.Security;

public class SecurityTests
{
    [Theory]
    [InlineData("filme.mkv", null)]
    [InlineData("legenda.srt", null)]
    [InlineData("ubuntu.iso", null)]
    [InlineData("setup.exe", RiskKind.Program)]
    [InlineData("instalar.MSI", RiskKind.Program)]
    [InlineData("app.apk", RiskKind.Program)]
    [InlineData("rodar.bat", RiskKind.Script)]
    [InlineData("script.ps1", RiskKind.Script)]
    [InlineData("Assistir aqui.lnk", RiskKind.Shortcut)]
    [InlineData("planilha.xlsm", RiskKind.Macro)]
    [InlineData("Filme 2026 1080p.mp4.exe", RiskKind.Disguised)]
    [InlineData("Filme.avi                    .scr", RiskKind.Disguised)]
    [InlineData("filme‮vkm.exe", RiskKind.Disguised)]
    public void Classifica_o_risco_pelo_nome(string name, RiskKind? expected)
        => Assert.Equal(expected, FileRisk.Assess(name)?.Kind);

    [Fact]
    public void Filme_com_programa_junto_e_suspeito_mas_software_com_instalador_nao()
    {
        var filme = TestTorrent.Create(32 * 1024, ("filme.mkv", 300_000), ("Codec necessario/instalar.exe", 2_000));
        var risky = FileRisk.Assess(filme.Metainfo);
        Assert.Equal("instalar.exe", Assert.Single(risky).Name);
        Assert.True(FileRisk.IsSuspicious(filme.Metainfo, risky));

        var software = TestTorrent.Create(32 * 1024, ("setup.exe", 300_000), ("leia.txt", 2_000));
        Assert.False(FileRisk.IsSuspicious(software.Metainfo, FileRisk.Assess(software.Metainfo)));

        var limpo = TestTorrent.Create(32 * 1024, ("filme.mkv", 300_000), ("legenda.srt", 2_000));
        Assert.Empty(FileRisk.Assess(limpo.Metainfo));
    }

    [Fact]
    public async Task Arquivos_baixados_ganham_a_marca_da_internet()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var torrent = TestTorrent.Create(32 * 1024, ("video.mkv", 100_000), ("extras/leia.txt", 1_000));
        using var dir = new TempDirectory();
        await using var seeder = new TestSeeder(torrent);
        await using var downloader = new TorrentDownloader(torrent.Metainfo, dir.Path,
            new DownloadOptions { UseTrackers = false, SeedAfterCompletion = false });
        downloader.AddPeers([seeder.EndPoint]);
        await downloader.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        foreach (var (path, _) in torrent.Files)
        {
            var full = Path.Combine(dir.Path, "teste", path);
            Assert.True(ZoneIdentifier.IsMarked(full), $"Sem marca: {path}");
            Assert.Contains("ZoneId=3", File.ReadAllText(full + ":Zone.Identifier"));
        }
    }
}
