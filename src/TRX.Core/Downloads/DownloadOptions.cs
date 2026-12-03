namespace TRX.Core.Downloads;

public sealed record DownloadOptions
{
    /// <summary>Máximo de peers conectados ao mesmo tempo.</summary>
    public int MaxPeers { get; init; } = 40;

    /// <summary>
    /// Pedidos de bloco em aberto por peer. Com poucos pedidos a conexão fica ociosa
    /// esperando a ida e volta: 5 x 16 KiB a 100 ms de latência dá só 800 KiB/s por peer.
    /// 64 deixa 1 MiB em trânsito, o bastante para conexões rápidas e distantes.
    /// </summary>
    public int MaxPendingRequests { get; init; } = 64;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Peer com pedidos em aberto que não manda nada nesse tempo é desconectado.</summary>
    public TimeSpan SnubTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Peer sem nenhuma mensagem nesse tempo é desconectado (o keep-alive é a cada 2 min).</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Espera antes de tentar de novo um peer que caiu.</summary>
    public TimeSpan PeerRetryDelay { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Porta anunciada ao tracker. Ainda não aceitamos conexões (isso entra com o upload).</summary>
    public int Port { get; init; } = 6881;

    /// <summary>Desligado nos testes, que entregam os peers direto.</summary>
    public bool UseTrackers { get; init; } = true;
}
