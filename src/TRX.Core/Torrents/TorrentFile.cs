namespace TRX.Core.Torrents;

/// <summary>Um arquivo do torrent e onde ele fica no fluxo contínuo de bytes.</summary>
/// <param name="Path">Partes do caminho relativo, já validadas (sem "..", sem raiz).</param>
/// <param name="Length">Tamanho em bytes.</param>
/// <param name="Offset">Posição do primeiro byte do arquivo no torrent inteiro.</param>
public sealed record TorrentFile(IReadOnlyList<string> Path, long Length, long Offset)
{
    /// <summary>Caminho relativo com o separador do sistema.</summary>
    public string RelativePath => System.IO.Path.Combine([.. Path]);
}
