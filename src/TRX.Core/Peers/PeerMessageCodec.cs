using System.Buffers.Binary;

namespace TRX.Core.Peers;

/// <summary>Lê e escreve mensagens no formato &lt;tamanho de 4 bytes&gt;&lt;id&gt;&lt;dados&gt;.</summary>
public static class PeerMessageCodec
{
    /// <summary>Maior mensagem aceita: um bloco de 128 KiB com folga, ou um bitfield grande.</summary>
    public const int MaxMessageLength = 1 << 20;

    public static byte[] Encode(PeerMessage message)
    {
        switch (message)
        {
            case KeepAliveMessage:
                return new byte[4];
            case ChokeMessage:
                return Simple(PeerMessageId.Choke);
            case UnchokeMessage:
                return Simple(PeerMessageId.Unchoke);
            case InterestedMessage:
                return Simple(PeerMessageId.Interested);
            case NotInterestedMessage:
                return Simple(PeerMessageId.NotInterested);
            case HaveMessage have:
            {
                var bytes = Frame(PeerMessageId.Have, 4);
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(5), have.PieceIndex);
                return bytes;
            }
            case BitfieldMessage bitfield:
            {
                var bytes = Frame(PeerMessageId.Bitfield, bitfield.Bytes.Length);
                bitfield.Bytes.CopyTo(bytes, 5);
                return bytes;
            }
            case RequestMessage request:
                return Triple(PeerMessageId.Request, request.PieceIndex, request.Begin, request.Length);
            case CancelMessage cancel:
                return Triple(PeerMessageId.Cancel, cancel.PieceIndex, cancel.Begin, cancel.Length);
            case PieceMessage piece:
            {
                var bytes = Frame(PeerMessageId.Piece, 8 + piece.Block.Length);
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(5), piece.PieceIndex);
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(9), piece.Begin);
                piece.Block.Span.CopyTo(bytes.AsSpan(13));
                return bytes;
            }
            case PortMessage port:
            {
                var bytes = Frame(PeerMessageId.Port, 2);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(5), port.Port);
                return bytes;
            }
            case ExtendedMessage extended:
            {
                var bytes = Frame(PeerMessageId.Extended, 1 + extended.Payload.Length);
                bytes[5] = extended.ExtendedId;
                extended.Payload.Span.CopyTo(bytes.AsSpan(6));
                return bytes;
            }
            default:
                throw new ArgumentException($"Mensagem não pode ser enviada: {message.GetType().Name}", nameof(message));
        }
    }

    /// <summary>Lê uma mensagem do fluxo. Devolve null se o peer fechou a conexão entre mensagens.</summary>
    public static async Task<PeerMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(stream, header, cancellationToken).ConfigureAwait(false))
            return null;

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length == 0)
            return PeerMessage.KeepAlive;
        if (length < 0 || length > MaxMessageLength)
            throw new PeerProtocolException($"Mensagem com tamanho inválido: {length} bytes.");

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return Decode(body);
    }

    /// <summary>Interpreta o corpo de uma mensagem (id + dados, sem o tamanho).</summary>
    public static PeerMessage Decode(byte[] body)
    {
        var payload = body.AsSpan(1);
        var id = body[0];
        return (PeerMessageId)id switch
        {
            PeerMessageId.Choke => Empty(payload, PeerMessage.Choke),
            PeerMessageId.Unchoke => Empty(payload, PeerMessage.Unchoke),
            PeerMessageId.Interested => Empty(payload, PeerMessage.Interested),
            PeerMessageId.NotInterested => Empty(payload, PeerMessage.NotInterested),
            PeerMessageId.Have => new HaveMessage(ReadInt(Fixed(payload, 4, "have"), 0)),
            PeerMessageId.Bitfield => new BitfieldMessage(payload.ToArray()),
            PeerMessageId.Request => ReadTriple(Fixed(payload, 12, "request"), (i, b, l) => new RequestMessage(i, b, l)),
            PeerMessageId.Cancel => ReadTriple(Fixed(payload, 12, "cancel"), (i, b, l) => new CancelMessage(i, b, l)),
            PeerMessageId.Piece when payload.Length >= 8 => new PieceMessage(
                ReadInt(payload, 0), ReadInt(payload, 4), body.AsMemory(9)),
            PeerMessageId.Piece => throw new PeerProtocolException("Mensagem piece curta demais."),
            PeerMessageId.Port => new PortMessage(BinaryPrimitives.ReadUInt16BigEndian(Fixed(payload, 2, "port"))),
            PeerMessageId.Extended when payload.Length >= 1 => new ExtendedMessage(payload[0], body.AsMemory(2)),
            PeerMessageId.Extended => throw new PeerProtocolException("Mensagem de extensão vazia."),
            _ => new UnknownMessage(id),
        };
    }

    private static byte[] Simple(PeerMessageId id) => Frame(id, 0);

    private static byte[] Frame(PeerMessageId id, int payloadLength)
    {
        var bytes = new byte[5 + payloadLength];
        BinaryPrimitives.WriteInt32BigEndian(bytes, 1 + payloadLength);
        bytes[4] = (byte)id;
        return bytes;
    }

    private static byte[] Triple(PeerMessageId id, int a, int b, int c)
    {
        var bytes = Frame(id, 12);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(5), a);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(9), b);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(13), c);
        return bytes;
    }

    private static PeerMessage Empty(ReadOnlySpan<byte> payload, PeerMessage message)
        => payload.IsEmpty ? message : throw new PeerProtocolException("Mensagem sem dados veio com dados.");

    private static ReadOnlySpan<byte> Fixed(ReadOnlySpan<byte> payload, int length, string name)
        => payload.Length == length ? payload : throw new PeerProtocolException($"Mensagem {name} com tamanho errado.");

    private static int ReadInt(ReadOnlySpan<byte> payload, int offset)
        => BinaryPrimitives.ReadInt32BigEndian(payload[offset..]);

    private static T ReadTriple<T>(ReadOnlySpan<byte> payload, Func<int, int, int, T> create)
        => create(ReadInt(payload, 0), ReadInt(payload, 4), ReadInt(payload, 8));

    internal static async Task<bool> ReadExactlyOrEndAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        if (read == 0)
            return false;
        if (read < buffer.Length)
            throw new EndOfStreamException("O peer fechou a conexão no meio de uma mensagem.");
        return true;
    }
}
