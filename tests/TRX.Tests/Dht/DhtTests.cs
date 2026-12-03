using System.Net;
using TRX.Core.Dht;
using TRX.Core.Torrents;

namespace TRX.Tests.Dht;

public class DhtTests
{
    [Fact]
    public void Prefixo_comum_e_distancia_xor()
    {
        var a = new NodeId(new byte[20]);
        var b = new byte[20];
        b[0] = 0x10; // difere no bit 3
        Assert.Equal(3, a.CommonPrefix(new NodeId(b)));
        Assert.Equal(160, a.CommonPrefix(a));

        var near = new byte[20];
        near[19] = 1;
        Assert.True(NodeId.CompareDistance(new NodeId(near), new NodeId(b), a) < 0);

        for (var prefix = 0; prefix < 20; prefix++)
            Assert.Equal(prefix, a.CommonPrefix(a.RandomInBucket(prefix)));
    }

    [Fact]
    public void Bucket_cheio_recusa_novos_enquanto_os_antigos_respondem()
    {
        var self = new NodeId(new byte[20]);
        var table = new RoutingTable(self);
        // Todos com o primeiro bit 1: caem no bucket 0.
        for (var i = 0; i < RoutingTable.BucketSize; i++)
            Assert.True(table.Seen(Id(0x80, (byte)i), new IPEndPoint(IPAddress.Loopback, 1000 + i)));
        Assert.False(table.Seen(Id(0x80, 99), new IPEndPoint(IPAddress.Loopback, 2000)));

        // Um nó que falha várias vezes sai da tabela e abre espaço.
        for (var i = 0; i < 4; i++)
            table.Failed(new IPEndPoint(IPAddress.Loopback, 1000));
        Assert.True(table.Seen(Id(0x80, 99), new IPEndPoint(IPAddress.Loopback, 2000)));
        Assert.Equal(RoutingTable.BucketSize, table.Count);
    }

    [Fact]
    public void Nos_compactos_vao_e_voltam()
    {
        var contact = new DhtContact(Id(0x42, 7), new IPEndPoint(IPAddress.Parse("203.0.113.9"), 6881));
        var bytes = Compact.EncodeNodes([contact]);
        Assert.Equal(26, bytes.Length);
        var (id, endPoint) = Assert.Single(Compact.DecodeNodes(bytes));
        Assert.Equal(contact.Id, id);
        Assert.Equal(contact.EndPoint, endPoint);
    }

    [Fact]
    public async Task Um_no_anuncia_e_outro_acha_o_peer()
    {
        var hash = InfoHash.FromHex("0123456789abcdef0123456789abcdef01234567");
        await using var router = new DhtNode(0, bootstrap: [], loopbackOnly: true);
        router.Start();
        var routerEndPoint = new IPEndPoint(IPAddress.Loopback, router.Port);

        await using var seeder = new DhtNode(0, bootstrap: [routerEndPoint], loopbackOnly: true);
        await using var leecher = new DhtNode(0, bootstrap: [routerEndPoint], loopbackOnly: true);
        seeder.Start();
        leecher.Start();

        var none = await seeder.FindPeersAsync(hash, announcePort: 51413, CancellationToken.None);
        Assert.Empty(none);

        var found = await leecher.FindPeersAsync(hash, announcePort: null, CancellationToken.None);
        Assert.Contains(new IPEndPoint(IPAddress.Loopback, 51413), found);
        Assert.True(leecher.NodeCount >= 1);
    }

    [Fact]
    public async Task Guarda_id_e_nos_entre_execucoes()
    {
        using var dir = new Support.TempDirectory();
        var state = Path.Combine(dir.Path, "dht.dat");
        await using var router = new DhtNode(0, bootstrap: [], loopbackOnly: true);
        router.Start();

        NodeId first;
        await using (var node = new DhtNode(0, bootstrap: [new IPEndPoint(IPAddress.Loopback, router.Port)], stateFile: state, loopbackOnly: true))
        {
            node.Start();
            first = node.Id;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (node.NodeCount == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
        }

        await using var again = new DhtNode(0, bootstrap: [], stateFile: state, loopbackOnly: true);
        Assert.Equal(first, again.Id);
    }

    private static NodeId Id(byte first, byte last)
    {
        var bytes = new byte[20];
        bytes[0] = first;
        bytes[19] = last;
        return new NodeId(bytes);
    }
}
