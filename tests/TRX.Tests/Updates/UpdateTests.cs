using System.Net;
using System.Security.Cryptography;
using System.Text;
using TRX.Core.Updates;
using TRX.Tests.Support;

namespace TRX.Tests.Updates;

public class UpdateTests
{
    private const string Repo = "exemplo/trx-torrent";

    /// <summary>Um GitHub de mentira: responde por URL com o que o teste mandar.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, byte[] Body)> Routes { get; } = [];
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            var (status, body) = Routes.TryGetValue(url, out var route) ? route : (HttpStatusCode.NotFound, []);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    private sealed class Release
    {
        public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public byte[] Installer { get; } = RandomNumberGenerator.GetBytes(200_000);
        public string PublicKey => Key.ExportSubjectPublicKeyInfoPem();

        public FakeGitHub Serve(string tag = "v0.2.0", Func<byte[], byte[]>? tamperSums = null, byte[]? signature = null,
            byte[]? servedInstaller = null)
        {
            var sums = Encoding.UTF8.GetBytes($"{Convert.ToHexStringLower(SHA256.HashData(Installer))}  TRX-Torrent-Setup-x64.exe\n" +
                                              $"{new string('0', 64)}  trx-torrent_amd64.deb\n");
            var signed = Key.SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            sums = tamperSums?.Invoke(sums) ?? sums;
            var d = "https://github.com/exemplo/trx-torrent/releases/download/" + tag + "/";
            var json = $$"""
                {"tag_name":"{{tag}}","name":"TRX {{tag}}","body":"- Novidades","html_url":"https://github.com/{{Repo}}/releases/tag/{{tag}}",
                 "published_at":"2026-12-04T10:00:00Z","assets":[
                  {"name":"TRX-Torrent-Setup-x64.exe","browser_download_url":"{{d}}TRX-Torrent-Setup-x64.exe","size":{{Installer.Length}}},
                  {"name":"SHA256SUMS.txt","browser_download_url":"{{d}}SHA256SUMS.txt","size":1},
                  {"name":"SHA256SUMS.txt.sig","browser_download_url":"{{d}}SHA256SUMS.txt.sig","size":1},
                  {"name":"inseguro.exe","browser_download_url":"http://exemplo.com/inseguro.exe","size":1}]}
                """;
            var fake = new FakeGitHub();
            fake.Routes[$"https://api.github.com/repos/{Repo}/releases/latest"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(json));
            fake.Routes[d + "SHA256SUMS.txt"] = (HttpStatusCode.OK, sums);
            fake.Routes[d + "SHA256SUMS.txt.sig"] = (HttpStatusCode.OK, signature ?? signed);
            fake.Routes[d + "TRX-Torrent-Setup-x64.exe"] = (HttpStatusCode.OK, servedInstaller ?? Installer);
            return fake;
        }
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("v2.0.1-beta.1", "2.0.1")]
    public void Le_versao_da_tag(string tag, string expected)
        => Assert.Equal(Version.Parse(expected), ReleaseInfo.ParseVersion(tag));

    [Fact]
    public async Task Avisa_so_quando_ha_versao_maior()
    {
        var release = new Release();
        var client = new UpdateClient(new HttpClient(release.Serve()), Repo, release.PublicKey);

        var found = await client.CheckAsync(new Version(0, 1, 0));
        Assert.NotNull(found);
        Assert.Equal(new Version(0, 2, 0), found.Version);
        Assert.Equal("- Novidades", found.Notes);
        Assert.DoesNotContain(found.Assets, a => a.Name == "inseguro.exe"); // só https

        Assert.Null(await client.CheckAsync(new Version(0, 2, 0)));
        Assert.Null(await client.CheckAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task Sem_release_publicada_nao_e_erro()
    {
        var client = new UpdateClient(new HttpClient(new FakeGitHub()), Repo, "");
        Assert.Null(await client.CheckAsync(new Version(0, 1, 0)));
    }

    [Fact]
    public async Task Baixa_o_instalador_quando_assinatura_e_hash_conferem()
    {
        var release = new Release();
        var client = new UpdateClient(new HttpClient(release.Serve()), Repo, release.PublicKey);
        var info = (await client.CheckAsync(new Version(0, 1, 0)))!;
        using var dir = new TempDirectory();
        var progress = new List<double>();

        var path = await client.DownloadVerifiedAsync(info, "TRX-Torrent-Setup-x64.exe", dir.Path, new SyncProgress(progress));
        Assert.Equal(release.Installer, await File.ReadAllBytesAsync(path));
        Assert.Equal(1.0, progress[^1]);
    }

    [Fact]
    public async Task Recusa_assinatura_de_outra_chave()
    {
        var release = new Release();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var client = new UpdateClient(new HttpClient(release.Serve()), Repo, other.ExportSubjectPublicKeyInfoPem());
        var info = (await client.CheckAsync(new Version(0, 1, 0)))!;
        using var dir = new TempDirectory();
        var e = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadVerifiedAsync(info, "TRX-Torrent-Setup-x64.exe", dir.Path));
        Assert.Contains("assinatura", e.Message);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task Recusa_lista_de_hashes_alterada()
    {
        var release = new Release();
        var fake = release.Serve(tamperSums: s => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(s).Replace("deb", "exe2")));
        var client = new UpdateClient(new HttpClient(fake), Repo, release.PublicKey);
        var info = (await client.CheckAsync(new Version(0, 1, 0)))!;
        using var dir = new TempDirectory();
        await Assert.ThrowsAsync<UpdateException>(() => client.DownloadVerifiedAsync(info, "TRX-Torrent-Setup-x64.exe", dir.Path));
    }

    [Fact]
    public async Task Recusa_instalador_trocado_no_caminho()
    {
        var release = new Release();
        var fake = release.Serve(servedInstaller: RandomNumberGenerator.GetBytes(200_000));
        var client = new UpdateClient(new HttpClient(fake), Repo, release.PublicKey);
        var info = (await client.CheckAsync(new Version(0, 1, 0)))!;
        using var dir = new TempDirectory();
        var e = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadVerifiedAsync(info, "TRX-Torrent-Setup-x64.exe", dir.Path));
        Assert.Contains("hash", e.Message);
        Assert.Empty(Directory.GetFiles(dir.Path)); // nem o .part fica
    }

    [Fact]
    public void Chave_publica_embutida_e_valida()
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(UpdateKey.PublicKeyPem);
        Assert.Equal(256, key.KeySize);
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
