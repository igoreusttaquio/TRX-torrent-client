using System.Buffers.Binary;
using System.Net;
using TRX.Core.Bencode;

namespace TRX.Core.Trackers;

/// <summary>Lê a resposta bencode de um tracker HTTP, em formato compacto (BEP 23) ou não.</summary>
public static class TrackerResponseParser
{
    public static TrackerAnnounceResponse Parse(ReadOnlyMemory<byte> body)
    {
        BDictionary root;
        try
        {
            root = BencodeDecoder.DecodeDictionary(body);
        }
        catch (BencodeException e)
        {
            throw new TrackerException("O tracker devolveu uma resposta que não é bencode.", e);
        }

        if (root.Get<BString>("failure reason") is { } failure)
            throw new TrackerException($"O tracker recusou o anúncio: {failure.Text}");

        var interval = root.Get<BInteger>("interval")?.Value
                       ?? throw new TrackerException("A resposta do tracker não tem 'interval'.");

        var peers = new List<IPEndPoint>();
        switch (root.GetValueOrDefault("peers"))
        {
            case BString compact:
                ReadCompact(compact.Span, IPAddressLength.V4, peers);
                break;
            case BList list:
                ReadDictionaries(list, peers);
                break;
        }
        if (root.Get<BString>("peers6") is { } compact6)
            ReadCompact(compact6.Span, IPAddressLength.V6, peers);

        return new TrackerAnnounceResponse(
            Seconds(interval),
            root.Get<BInteger>("min interval")?.Value is { } min ? Seconds(min) : null,
            ToInt(root.Get<BInteger>("complete")),
            ToInt(root.Get<BInteger>("incomplete")),
            peers.Distinct().ToList(),
            root.Get<BString>("tracker id")?.Text,
            root.Get<BString>("warning message")?.Text);
    }

    private static class IPAddressLength
    {
        public const int V4 = 4;
        public const int V6 = 16;
    }

    private static void ReadCompact(ReadOnlySpan<byte> data, int addressLength, List<IPEndPoint> peers)
    {
        var entryLength = addressLength + 2;
        if (data.Length % entryLength != 0)
            throw new TrackerException($"Lista compacta de peers com tamanho inválido ({data.Length} bytes).");

        for (var i = 0; i < data.Length; i += entryLength)
        {
            var address = new IPAddress(data.Slice(i, addressLength));
            var port = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(i + addressLength, 2));
            if (port != 0)
                peers.Add(new IPEndPoint(address, port));
        }
    }

    private static void ReadDictionaries(BList list, List<IPEndPoint> peers)
    {
        foreach (var item in list.OfType<BDictionary>())
        {
            if (item.Get<BString>("ip")?.Text is { } ip
                && IPAddress.TryParse(ip, out var address)
                && item.Get<BInteger>("port")?.Value is > 0 and <= ushort.MaxValue and var port)
                peers.Add(new IPEndPoint(address, (int)port));
        }
    }

    private static TimeSpan Seconds(long value) => TimeSpan.FromSeconds(Math.Clamp(value, 0, int.MaxValue));

    private static int? ToInt(BInteger? value) => value is null ? null : (int)Math.Clamp(value.Value, 0, int.MaxValue);
}
