using System.Net;

namespace TRX.Core.Downloads;

/// <summary>Um peer conectado, para o painel de detalhes.</summary>
/// <param name="Progress">Quanto do torrent o peer tem, de 0 a 1.</param>
/// <param name="Downloaded">Bytes que recebemos dele nesta conexão.</param>
/// <param name="Uploaded">Bytes que enviamos a ele nesta conexão.</param>
public sealed record PeerInfo(
    IPEndPoint EndPoint,
    string Client,
    bool Incoming,
    double Progress,
    long Downloaded,
    long Uploaded,
    bool PeerChoking,
    bool AmChoking,
    bool PeerInterested);

public enum TrackerState
{
    /// <summary>Ainda não foi anunciado (ou é reserva de outro que funciona).</summary>
    Waiting,
    Working,
    Error,
    /// <summary>Protocolo que o TRX não fala (por exemplo wss://).</summary>
    Unsupported,
    /// <summary>Anúncio em andamento (primeira vez ou depois de um erro).</summary>
    Updating,
    /// <summary>O download está parado.</summary>
    Stopped,
}

/// <summary>A situação de um tracker do torrent.</summary>
public sealed record TrackerInfo(
    string Url,
    TrackerState State,
    string? Message,
    int? Seeders,
    int? Leechers,
    int PeersReceived,
    DateTimeOffset? NextAnnounce);

public enum PieceState : byte
{
    Missing,
    Have,
    /// <summary>Faltando, com blocos pedidos agora.</summary>
    Downloading,
    /// <summary>Faltando, dentro da janela de streaming.</summary>
    Window,
}

/// <summary>Tudo que o painel de detalhes mostra além do <see cref="DownloadStatus"/>.</summary>
/// <param name="Pieces">Um <see cref="PieceState"/> por pedaço.</param>
/// <param name="Availability">Quantos peers conectados têm cada pedaço; vazio se parado.</param>
/// <param name="PlayerPiece">O pedaço onde o player está lendo, ou -1 sem streaming.</param>
public sealed record TorrentDetails(
    IReadOnlyList<PeerInfo> Peers,
    IReadOnlyList<TrackerInfo> Trackers,
    PieceState[] Pieces,
    int[] Availability,
    int ConnectedSeeds,
    long WastedBytes,
    TimeSpan ActiveTime,
    int PlayerPiece = -1);
