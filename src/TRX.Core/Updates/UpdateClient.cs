using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace TRX.Core.Updates;

public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Procura versões novas no GitHub Releases e baixa o instalador conferido.
/// Só fala com api.github.com e com os endereços de download da própria release.
/// </summary>
public sealed class UpdateClient(HttpClient http, string repository, string publicKeyPem)
{
    /// <summary>Endereço da API (trocado nos testes).</summary>
    public Uri ApiBase { get; init; } = new("https://api.github.com/");

    /// <summary>A versão mais nova publicada, se for maior que <paramref name="current"/>; senão null.</summary>
    public async Task<ReleaseInfo?> CheckAsync(Version current, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiBase, $"repos/{repository}/releases/latest"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("TRX-Torrent-Updater");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null; // ainda sem release publicada
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"O GitHub respondeu {(int)response.StatusCode} ao procurar atualização.");
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        ReleaseInfo release;
        try
        {
            release = ReleaseInfo.Parse(json);
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("Resposta do GitHub em formato inesperado: " + e.Message);
        }
        return release.Version > current ? release : null;
    }

    /// <summary>
    /// Baixa <paramref name="assetName"/> para <paramref name="directory"/> e só devolve o caminho
    /// se a lista de hashes estiver assinada pela chave do projeto e o arquivo bater com ela.
    /// </summary>
    public async Task<string> DownloadVerifiedAsync(ReleaseInfo release, string assetName, string directory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var asset = release.FindAsset(assetName) ?? throw new UpdateException($"A versão {release.Tag} não tem o arquivo {assetName}.");
        var sumsAsset = release.FindAsset(SignedChecksums.SumsFile)
                        ?? throw new UpdateException("A versão não tem a lista de hashes (SHA256SUMS.txt).");
        var sigAsset = release.FindAsset(SignedChecksums.SignatureFile)
                       ?? throw new UpdateException("A versão não está assinada (falta SHA256SUMS.txt.sig).");

        var sums = await GetSmallAsync(sumsAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        var signature = await GetSmallAsync(sigAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        if (!SignedChecksums.VerifySignature(sums, signature, publicKeyPem))
            throw new UpdateException("A assinatura da versão não confere. A atualização foi recusada.");
        if (!SignedChecksums.Parse(sums).TryGetValue(assetName, out var expected))
            throw new UpdateException($"{assetName} não está na lista assinada.");

        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, assetName);
        var partial = target + ".part";
        using (var response = await http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                   .ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"O download respondeu {(int)response.StatusCode}.");
            var total = response.Content.Headers.ContentLength ?? asset.Size;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = File.Create(partial);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (total > 0)
                    progress?.Report(Math.Min(1, (double)received / total));
            }
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (actual != expected)
            {
                output.Close();
                File.Delete(partial);
                throw new UpdateException("O arquivo baixado não bate com o hash assinado. A atualização foi recusada.");
            }
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    private async Task<byte[]> GetSmallAsync(Uri url, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"O GitHub respondeu {(int)response.StatusCode} ao baixar {url.Segments[^1]}.");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > 1 << 20)
            throw new UpdateException("Arquivo de verificação grande demais.");
        return bytes;
    }
}
