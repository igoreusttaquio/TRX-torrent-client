using TRX.Core.Downloads;
using TRX.Core.Peers;
using TRX.Tests.Support;

namespace TRX.Tests.Downloads;

public class StreamingTests
{
    private const int PieceLength = 32 * 1024;

    private static readonly DownloadOptions Options = new()
    {
        UseTrackers = false,
        PeerRetryDelay = TimeSpan.FromMilliseconds(200),
        MaxPendingRequests = 4, // poucos pedidos: a ordem fica visível no seeder
    };

    // Um "vídeo" de 2 MB (64 pedaços) depois de um arquivo pequeno.
    private static TestTorrent Torrent() => TestTorrent.Create(PieceLength,
        ("capa.jpg", 50_000), ("filme.mp4", 2_000_000));

    private sealed class Fixture : IDisposable
    {
        public TempDirectory Root { get; } = new();
        public string Data => Path.Combine(Root.Path, "dados");
        public string Downloads => Path.Combine(Root.Path, "baixados");
        public DownloadManager CreateManager() => new(Data, null, Options) { DefaultDownloadDirectory = Downloads };
        public void Dispose() => Root.Dispose();
    }

    [Fact]
    public void Janela_de_prioridade_vem_antes_do_mais_raro_e_em_ordem()
    {
        var torrent = TestTorrent.Create(16 * 1024, ("f.bin", 10 * 16 * 1024));
        var picker = new PiecePicker(torrent.Metainfo, new Bitfield(10));
        var peer = new Bitfield(10);
        peer.SetAll();
        picker.AddPeer(peer);
        var rare = new Bitfield(10);
        for (var i = 0; i < 5; i++) rare[i] = true;
        picker.AddPeer(rare); // os pedaços 5 a 9 ficam mais raros

        picker.SetPriorityWindow(2, 3);
        var pending = new HashSet<BlockRequest>();
        var order = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var block = picker.Pick(peer, pending)!.Value;
            pending.Add(block);
            order.Add(block.Piece);
        }
        Assert.Equal([2, 3, 4], order);

        // Janela ainda incompleta: nada fora dela, toda a banda vai para o player.
        Assert.Null(picker.Pick(peer, pending));

        picker.ClearPriorityWindow();
        Assert.InRange(picker.Pick(peer, pending)!.Value.Piece, 5, 9); // volta ao mais raro
    }

    [Fact]
    public async Task Janela_nao_passa_do_fim_do_arquivo()
    {
        // O vídeo vem antes de outro arquivo grande: pular para o fim do vídeo
        // não pode puxar o arquivo seguinte.
        var torrent = TestTorrent.Create(PieceLength, ("filme.avi", 600_000), ("extra.mp4", 2_000_000));
        using var f = new Fixture();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(20));
        await using var manager = f.CreateManager();
        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path), start: false);
        download.AddPeers([seeder.EndPoint]);

        await using var stream = download.OpenFileStream(0);
        stream.Seek(-1_000, SeekOrigin.End);
        await stream.ReadExactlyAsync(new byte[1_000]);

        // O fim do vídeo está no pedaço 18. Os 2 blocos dele vêm primeiro; o pedaço 19 (só do
        // arquivo seguinte) não pode vir logo atrás, como viria com a janela sem limite.
        var lastVideoPiece = (600_000 - 1) / PieceLength;
        var first = seeder.Log.Take(4).Select(r => r.PieceIndex).ToList();
        Assert.Equal([lastVideoPiece, lastVideoPiece], first.Take(2));
        Assert.DoesNotContain(lastVideoPiece + 1, first);
    }

    [Fact]
    public void Primeiro_pedaco_da_janela_pode_ser_pedido_a_dois_peers()
    {
        var torrent = TestTorrent.Create(16 * 1024, ("f.bin", 10 * 16 * 1024));
        var picker = new PiecePicker(torrent.Metainfo, new Bitfield(10));
        var a = new Bitfield(10);
        var b = new Bitfield(10);
        a[0] = true;
        b[0] = true;
        picker.SetPriorityWindow(0, 4);

        var first = picker.Pick(a, new HashSet<BlockRequest>())!.Value;
        Assert.Equal(first, picker.Pick(b, new HashSet<BlockRequest>()));
    }

    [Fact]
    public async Task Le_o_arquivo_inteiro_enquanto_baixa()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(2));
        await using var manager = f.CreateManager();
        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path), start: false);
        download.AddPeers([seeder.EndPoint]);

        var file = torrent.Metainfo.Files[1];
        await using var stream = download.OpenFileStream(1);
        using var copy = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await stream.CopyToAsync(copy, 64 * 1024, timeout.Token);

        Assert.Equal(torrent.Files[1].Data, copy.ToArray());
    }

    [Fact]
    public async Task Comeca_a_entregar_bytes_com_pouco_baixado_e_na_ordem_do_arquivo()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(20));
        await using var manager = f.CreateManager();
        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path), start: false);
        download.AddPeers([seeder.EndPoint]);

        var file = torrent.Metainfo.Files[1];
        await using var stream = download.OpenFileStream(1);
        var buffer = new byte[64 * 1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await stream.ReadExactlyAsync(buffer, timeout.Token);

        Assert.Equal(torrent.Files[1].Data[..buffer.Length], buffer);
        Assert.True(download.GetStatus().Progress < 0.10, $"Já tinha {download.GetStatus().Progress:P0} baixado.");

        // Os primeiros 8 pedidos (2 blocos por pedaço) foram o começo do filme, em ordem.
        // O pedaço 1 tem o fim da capa e o início do filme; o 0 nem foi pedido.
        var firstPieces = seeder.Log.Take(8).Select(r => r.PieceIndex).Distinct().ToList();
        Assert.Equal([1, 2, 3, 4], firstPieces);
    }

    [Fact]
    public async Task Pular_para_o_fim_prioriza_o_fim()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(20));
        await using var manager = f.CreateManager();
        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path), start: false);
        download.AddPeers([seeder.EndPoint]);

        var file = torrent.Metainfo.Files[1];
        await using var stream = download.OpenFileStream(1);
        stream.Seek(-10_000, SeekOrigin.End); // como um player procurando o índice no fim do MP4
        var tail = new byte[10_000];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await stream.ReadExactlyAsync(tail, timeout.Token);

        Assert.Equal(torrent.Files[1].Data[^10_000..], tail);
        Assert.True(download.GetStatus().Progress < 0.5, "Baixou o arquivo quase todo para ler o fim.");
        Assert.Equal(0, stream.Read(new byte[10], 0, 10)); // fim do arquivo
    }

    [Fact]
    public async Task Continua_depois_de_pausar_e_retomar()
    {
        using var f = new Fixture();
        var torrent = Torrent();
        await using var seeder = new TestSeeder(torrent, delay: TimeSpan.FromMilliseconds(5));
        await using var manager = f.CreateManager();
        var download = await manager.AddAsync(torrent.SaveTo(f.Root.Path), start: false);
        download.AddPeers([seeder.EndPoint]);

        var file = torrent.Metainfo.Files[1];
        await using var stream = download.OpenFileStream(1);
        var first = new byte[100_000];
        await stream.ReadExactlyAsync(first);

        await manager.PauseAsync(download); // a próxima leitura retoma sozinha
        var rest = new byte[file.Length - first.Length];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await stream.ReadExactlyAsync(rest, timeout.Token);

        Assert.Equal(torrent.Files[1].Data, first.Concat(rest).ToArray());
    }
}
