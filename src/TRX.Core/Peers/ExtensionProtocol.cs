using System.Text;
using TRX.Core.Bencode;

namespace TRX.Core.Peers;

/// <summary>O handshake de extensões que o peer mandou (BEP 10).</summary>
/// <param name="UtMetadataId">Id que o peer usa para ut_metadata, ou null se ele não suporta.</param>
/// <param name="MetadataSize">Tamanho do dicionário info, se o peer o tem.</param>
public sealed record ExtensionHandshake(byte? UtMetadataId, int? MetadataSize, string? Client, int? ListenPort);

public enum MetadataMessageType
{
    Request = 0,
    Data = 1,
    Reject = 2,
}

/// <summary>Uma mensagem ut_metadata (BEP 9). Em <see cref="MetadataMessageType.Data"/>, <see cref="Data"/> tem o bloco.</summary>
public sealed record MetadataMessage(MetadataMessageType Type, int Piece, int? TotalSize, ReadOnlyMemory<byte> Data);

/// <summary>Protocolo de extensões (BEP 10) e troca de metadados (BEP 9, ut_metadata).</summary>
public static class ExtensionProtocol
{
    public const byte HandshakeId = 0;

    /// <summary>O id que o TRX pede para receber mensagens ut_metadata.</summary>
    public const byte LocalUtMetadataId = 1;

    /// <summary>Os metadados viajam em blocos de 16 KiB.</summary>
    public const int MetadataBlockSize = 16 * 1024;

    /// <summary>Maior dicionário info aceito (torrents enormes ficam perto de alguns MB).</summary>
    public const int MaxMetadataSize = 16 * 1024 * 1024;

    public static ExtendedMessage CreateHandshake(int? metadataSize, int? listenPort)
    {
        var dictionary = new BDictionary
        {
            ["m"] = new BDictionary { ["ut_metadata"] = new BInteger(LocalUtMetadataId) },
            ["v"] = new BString("TRX 0.1"),
            ["reqq"] = new BInteger(250),
        };
        if (metadataSize is { } size)
            dictionary["metadata_size"] = new BInteger(size);
        if (listenPort is > 0 and <= 65535)
            dictionary["p"] = new BInteger(listenPort.Value);
        return new ExtendedMessage(HandshakeId, BencodeEncoder.Encode(dictionary));
    }

    public static ExtensionHandshake ParseHandshake(ReadOnlyMemory<byte> payload)
    {
        BDictionary dictionary;
        try
        {
            dictionary = BencodeDecoder.DecodeLenient(payload, out _) as BDictionary
                         ?? throw new PeerProtocolException("Handshake de extensões não é um dicionário.");
        }
        catch (BencodeException e)
        {
            throw new PeerProtocolException("Handshake de extensões inválido: " + e.Message);
        }

        byte? utMetadata = dictionary.Get<BDictionary>("m")?.Get<BInteger>("ut_metadata")?.Value is { } id and > 0 and <= 255
            ? (byte)id
            : null;
        int? size = dictionary.Get<BInteger>("metadata_size")?.Value is { } s and > 0 and <= MaxMetadataSize ? (int)s : null;
        int? port = dictionary.Get<BInteger>("p")?.Value is { } p and > 0 and <= 65535 ? (int)p : null;
        var client = dictionary.Get<BString>("v")?.Text;
        return new ExtensionHandshake(utMetadata, size, client, port);
    }

    public static ExtendedMessage CreateMetadataRequest(byte remoteId, int piece)
        => Metadata(remoteId, MetadataMessageType.Request, piece, null, default);

    public static ExtendedMessage CreateMetadataReject(byte remoteId, int piece)
        => Metadata(remoteId, MetadataMessageType.Reject, piece, null, default);

    public static ExtendedMessage CreateMetadataData(byte remoteId, int piece, int totalSize, ReadOnlySpan<byte> data)
        => Metadata(remoteId, MetadataMessageType.Data, piece, totalSize, data);

    public static MetadataMessage ParseMetadata(ReadOnlyMemory<byte> payload)
    {
        BDictionary dictionary;
        int consumed;
        try
        {
            dictionary = BencodeDecoder.DecodeLenient(payload, out consumed) as BDictionary
                         ?? throw new PeerProtocolException("Mensagem ut_metadata não é um dicionário.");
        }
        catch (BencodeException e)
        {
            throw new PeerProtocolException("Mensagem ut_metadata inválida: " + e.Message);
        }

        var type = dictionary.Get<BInteger>("msg_type")?.Value;
        var piece = dictionary.Get<BInteger>("piece")?.Value;
        if (type is not (0 or 1 or 2) || piece is not { } index || index < 0 || index > MaxMetadataSize / MetadataBlockSize)
            throw new PeerProtocolException("Mensagem ut_metadata sem tipo ou pedaço válido.");
        int? total = dictionary.Get<BInteger>("total_size")?.Value is { } t and > 0 and <= MaxMetadataSize ? (int)t : null;
        return new MetadataMessage((MetadataMessageType)type, (int)index, total, payload[consumed..]);
    }

    public static int BlockCount(int metadataSize) => (metadataSize + MetadataBlockSize - 1) / MetadataBlockSize;

    private static ExtendedMessage Metadata(byte remoteId, MetadataMessageType type, int piece, int? totalSize, ReadOnlySpan<byte> data)
    {
        var dictionary = new BDictionary
        {
            ["msg_type"] = new BInteger((int)type),
            ["piece"] = new BInteger(piece),
        };
        if (totalSize is { } total)
            dictionary["total_size"] = new BInteger(total);
        var header = BencodeEncoder.Encode(dictionary);
        var payload = new byte[header.Length + data.Length];
        header.CopyTo(payload, 0);
        data.CopyTo(payload.AsSpan(header.Length));
        return new ExtendedMessage(remoteId, payload);
    }
}
