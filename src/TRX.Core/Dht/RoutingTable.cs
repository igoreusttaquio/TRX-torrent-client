using System.Net;

namespace TRX.Core.Dht;

/// <summary>Um nó conhecido do DHT.</summary>
public sealed class DhtContact(NodeId id, IPEndPoint endPoint)
{
    public NodeId Id { get; } = id;
    public IPEndPoint EndPoint { get; } = endPoint;
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.UtcNow;
    public int Failures { get; set; }

    /// <summary>Respondeu nos últimos 15 minutos e não falhou seguido.</summary>
    public bool IsGood => Failures < 2 && DateTimeOffset.UtcNow - LastSeen < TimeSpan.FromMinutes(15);
}

/// <summary>
/// Tabela de roteamento do DHT: 160 buckets pelo tamanho do prefixo em comum com o nosso id,
/// cada um com até <see cref="BucketSize"/> nós. Nós que falham dão lugar aos novos.
/// </summary>
public sealed class RoutingTable(NodeId self)
{
    public const int BucketSize = 8;

    private readonly List<DhtContact>[] _buckets = Enumerable.Range(0, NodeId.Length * 8 + 1).Select(_ => new List<DhtContact>()).ToArray();
    private readonly object _gate = new();

    public NodeId Self { get; } = self;

    public int Count
    {
        get
        {
            lock (_gate)
                return _buckets.Sum(b => b.Count);
        }
    }

    /// <summary>Registra um nó que respondeu (ou nos consultou). Devolve false se o bucket estava cheio de nós bons.</summary>
    public bool Seen(NodeId id, IPEndPoint endPoint)
    {
        if (id.Equals(Self))
            return false;
        lock (_gate)
        {
            var bucket = _buckets[Self.CommonPrefix(id)];
            var existing = bucket.FindIndex(c => c.Id.Equals(id));
            if (existing >= 0)
            {
                var contact = bucket[existing];
                if (!contact.EndPoint.Equals(endPoint))
                {
                    // Mesmo id em outro endereço: mantém o antigo enquanto ele responde.
                    if (contact.IsGood)
                        return false;
                    bucket[existing] = new DhtContact(id, endPoint);
                    return true;
                }
                contact.LastSeen = DateTimeOffset.UtcNow;
                contact.Failures = 0;
                bucket.RemoveAt(existing);
                bucket.Add(contact); // mais recente no fim
                return true;
            }
            if (bucket.Count < BucketSize)
            {
                bucket.Add(new DhtContact(id, endPoint));
                return true;
            }
            var bad = bucket.FindIndex(c => !c.IsGood);
            if (bad < 0)
                return false;
            bucket.RemoveAt(bad);
            bucket.Add(new DhtContact(id, endPoint));
            return true;
        }
    }

    /// <summary>Um nó não respondeu: depois de algumas falhas ele pode ser trocado.</summary>
    public void Failed(IPEndPoint endPoint)
    {
        lock (_gate)
        {
            foreach (var bucket in _buckets)
            {
                var index = bucket.FindIndex(c => c.EndPoint.Equals(endPoint));
                if (index < 0)
                    continue;
                if (++bucket[index].Failures >= 4)
                    bucket.RemoveAt(index);
                return;
            }
        }
    }

    /// <summary>Os <paramref name="count"/> nós conhecidos mais perto de <paramref name="target"/>.</summary>
    public List<DhtContact> Closest(NodeId target, int count = BucketSize)
    {
        lock (_gate)
        {
            var all = _buckets.SelectMany(b => b).Where(c => c.Failures < 3).ToList();
            all.Sort((a, b) => NodeId.CompareDistance(a.Id, b.Id, target));
            return all.Take(count).ToList();
        }
    }

    public List<DhtContact> All()
    {
        lock (_gate)
            return _buckets.SelectMany(b => b).ToList();
    }

    /// <summary>Buckets com pouca gente, para buscar nós nessas regiões.</summary>
    public List<int> SparseBuckets(int maxPrefix)
    {
        lock (_gate)
            return Enumerable.Range(0, Math.Min(maxPrefix, _buckets.Length)).Where(i => _buckets[i].Count < BucketSize / 2).ToList();
    }
}
