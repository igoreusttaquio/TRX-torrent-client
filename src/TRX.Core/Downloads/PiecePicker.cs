using TRX.Core.Peers;
using TRX.Core.Torrents;

namespace TRX.Core.Downloads;

/// <summary>Um pedido de bloco: parte de um pedaço.</summary>
public readonly record struct BlockRequest(int Piece, int Begin, int Length);

public enum BlockResult
{
    /// <summary>Bloco que ninguém pediu, repetido ou com tamanho errado.</summary>
    Ignored,
    Accepted,
    /// <summary>O pedaço ficou completo e está pronto para conferir o SHA-1.</summary>
    PieceComplete,
}

/// <summary>
/// Decide que bloco pedir a cada peer. Prefere terminar pedaços já começados,
/// depois começa o pedaço mais raro entre os peers. Quando tudo o que falta já
/// foi pedido, entra no modo final e repete pedidos a outros peers.
/// Não é thread-safe: quem usa deve proteger com lock.
/// </summary>
public sealed class PiecePicker
{
    public const int BlockSize = 16 * 1024;

    private readonly TorrentMetainfo _torrent;
    private readonly Bitfield _have;
    private readonly int[] _availability;
    private readonly Dictionary<int, PieceProgress> _active = [];
    private int _priorityStart = -1;
    private int _priorityCount;
    private Bitfield? _wanted;

    /// <summary>Quantos pedaços do começo da janela podem ser pedidos em dobro a outro peer.</summary>
    public const int UrgentPieces = 2;

    public PiecePicker(TorrentMetainfo torrent, Bitfield have)
    {
        if (have.Length != torrent.PieceCount)
            throw new ArgumentException("O bitfield não tem o número de pedaços do torrent.", nameof(have));
        _torrent = torrent;
        _have = have;
        _availability = new int[torrent.PieceCount];
    }

    public Bitfield Have => _have;

    /// <summary>
    /// Os pedaços que importam (arquivos escolhidos), ou null para todos. Os outros não são
    /// pedidos, a não ser na janela de streaming, e não contam para terminar.
    /// </summary>
    public Bitfield? Wanted
    {
        get => _wanted;
        set
        {
            if (value is not null && value.Length != _have.Length)
                throw new ArgumentException("O bitfield não tem o número de pedaços do torrent.", nameof(value));
            _wanted = value is null || value.AllSet ? null : value.Clone();
            // Pedaços começados que deixaram de importar: larga para não ocupar a fila.
            if (_wanted is not null)
                foreach (var piece in _active.Keys.Where(p => !_wanted[p] && !InWindow(p)).ToList())
                    _active.Remove(piece);
        }
    }

    private bool IsWanted(int piece) => _wanted is null || _wanted[piece];

    private bool InWindow(int piece) => _priorityStart >= 0 && piece >= _priorityStart && piece < _priorityStart + _priorityCount;

    /// <summary>Cópia de quantos peers conectados têm cada pedaço.</summary>
    public int[] GetAvailability() => (int[])_availability.Clone();

    /// <summary>O estado de cada pedaço, para o mapa da interface.</summary>
    public PieceState[] GetPieceStates()
    {
        var states = new PieceState[_have.Length];
        for (var i = 0; i < states.Length; i++)
            states[i] = _have[i] ? PieceState.Have : PieceState.Missing;
        if (_priorityStart >= 0)
        {
            var end = Math.Min(states.Length, _priorityStart + _priorityCount);
            for (var i = _priorityStart; i < end; i++)
                if (states[i] == PieceState.Missing)
                    states[i] = PieceState.Window;
        }
        foreach (var piece in _active.Keys)
            if (states[piece] != PieceState.Have)
                states[piece] = PieceState.Downloading;
        return states;
    }

    /// <summary>Primeiro pedaço da janela de streaming (onde o player lê), ou -1.</summary>
    public int PriorityStart => _priorityStart;
    /// <summary>Todos os pedaços que importam já chegaram.</summary>
    public bool IsComplete
    {
        get
        {
            if (_wanted is null)
                return _have.AllSet;
            for (var i = 0; i < _have.Length; i++)
                if (_wanted[i] && !_have[i])
                    return false;
            return true;
        }
    }
    public int ActivePieces => _active.Count;

    public void AddPeer(Bitfield peer)
    {
        for (var i = 0; i < peer.Length; i++)
            if (peer[i])
                _availability[i]++;
    }

    public void RemovePeer(Bitfield peer)
    {
        for (var i = 0; i < peer.Length; i++)
            if (peer[i])
                _availability[i]--;
    }

    public void AddHave(int piece) => _availability[piece]++;

    /// <summary>
    /// Streaming: os pedaços de <paramref name="firstPiece"/> em diante (até <paramref name="count"/>)
    /// são pedidos em ordem, antes de qualquer outro.
    /// </summary>
    public void SetPriorityWindow(int firstPiece, int count)
    {
        _priorityStart = Math.Clamp(firstPiece, 0, Math.Max(0, _have.Length - 1));
        _priorityCount = Math.Max(1, count);
    }

    public void ClearPriorityWindow() => _priorityStart = -1;

    /// <summary>Se o peer tem algum pedaço que ainda falta.</summary>
    public bool IsInteresting(Bitfield peer)
    {
        for (var i = 0; i < peer.Length; i++)
            if (peer[i] && !_have[i] && (IsWanted(i) || InWindow(i)))
                return true;
        return false;
    }

    /// <summary>Escolhe o próximo bloco para pedir ao peer, ou null se não há nada útil.</summary>
    public BlockRequest? Pick(Bitfield peer, IReadOnlySet<BlockRequest> peerPending)
    {
        // 0. Streaming: a janela depois da posição do player, em ordem. Enquanto ela não
        //    estiver completa, nada fora dela é pedido: toda a banda vai para o que o player precisa.
        if (_priorityStart >= 0)
        {
            if (PickInWindow(peer, peerPending) is { } urgent)
                return urgent;
            if (!WindowComplete())
                return null;
        }

        // 1. Continuar um pedaço já começado.
        foreach (var (index, progress) in _active)
        {
            if (peer[index] && progress.NextUnrequested() is { } block)
                return progress.MarkRequested(block);
        }

        // 2. Começar o pedaço mais raro que o peer tem.
        var best = -1;
        for (var i = 0; i < _have.Length; i++)
        {
            if (_have[i] || !peer[i] || _active.ContainsKey(i) || !IsWanted(i))
                continue;
            if (best < 0 || _availability[i] < _availability[best])
                best = i;
        }
        if (best >= 0)
        {
            var progress = new PieceProgress(best, (int)_torrent.GetPieceSize(best));
            _active[best] = progress;
            return progress.MarkRequested(progress.NextUnrequested()!.Value);
        }

        // 3. Modo final: só quando não sobra bloco sem pedido em lugar nenhum.
        if (_active.Values.Any(p => p.NextUnrequested() is not null) || !AllMissingAreActive())
            return null;
        foreach (var (index, progress) in _active)
        {
            if (!peer[index])
                continue;
            foreach (var block in progress.Missing())
                if (!peerPending.Contains(block))
                    return progress.MarkRequested(block);
        }
        return null;
    }

    private bool WindowComplete()
    {
        var end = Math.Min(_have.Length, _priorityStart + _priorityCount);
        for (var i = _priorityStart; i < end; i++)
            if (!_have[i])
                return false;
        return true;
    }

    private BlockRequest? PickInWindow(Bitfield peer, IReadOnlySet<BlockRequest> peerPending)
    {
        var end = Math.Min(_have.Length, _priorityStart + _priorityCount);
        var missingSeen = 0;
        for (var i = _priorityStart; i < end; i++)
        {
            if (_have[i])
                continue;
            missingSeen++;
            if (!peer[i])
                continue;

            if (!_active.TryGetValue(i, out var progress))
            {
                progress = new PieceProgress(i, (int)_torrent.GetPieceSize(i));
                _active[i] = progress;
            }
            if (progress.NextUnrequested() is { } block)
                return progress.MarkRequested(block);

            // Tudo já pedido: nos primeiros pedaços que faltam, pede de novo a este peer
            // (o player está esperando e o outro peer pode ser lento).
            if (missingSeen <= UrgentPieces)
            {
                foreach (var missing in progress.Missing())
                    if (!peerPending.Contains(missing))
                        return progress.MarkRequested(missing);
            }
        }
        return null;
    }

    /// <summary>O pedido não vai mais ser atendido (peer saiu ou deu choke): outro peer pode pegá-lo.</summary>
    public void Release(BlockRequest block)
    {
        if (_active.TryGetValue(block.Piece, out var progress))
            progress.Release(block);
    }

    public BlockResult ReceiveBlock(int piece, int begin, ReadOnlySpan<byte> data)
    {
        if (!_active.TryGetValue(piece, out var progress))
            return BlockResult.Ignored;
        return progress.Receive(begin, data);
    }

    /// <summary>Os bytes do pedaço completo, para conferir e gravar.</summary>
    public ReadOnlyMemory<byte> GetPieceData(int piece) => _active[piece].Buffer;

    public void MarkVerified(int piece)
    {
        _active.Remove(piece);
        _have[piece] = true;
    }

    /// <summary>O SHA-1 não bateu: o pedaço volta a ser baixado do zero.</summary>
    public void MarkFailed(int piece) => _active.Remove(piece);

    private bool AllMissingAreActive()
    {
        if (_wanted is null)
            return _have.Length - _have.CountSet == _active.Count;
        for (var i = 0; i < _have.Length; i++)
            if (_wanted[i] && !_have[i] && !_active.ContainsKey(i))
                return false;
        return true;
    }

    private sealed class PieceProgress
    {
        private readonly bool[] _received;
        private readonly int[] _requested;
        private int _receivedCount;

        public PieceProgress(int index, int size)
        {
            Index = index;
            Buffer = new byte[size];
            var blocks = (size + BlockSize - 1) / BlockSize;
            _received = new bool[blocks];
            _requested = new int[blocks];
        }

        public int Index { get; }
        public byte[] Buffer { get; }

        public BlockRequest? NextUnrequested()
        {
            for (var b = 0; b < _received.Length; b++)
                if (!_received[b] && _requested[b] == 0)
                    return Block(b);
            return null;
        }

        public IEnumerable<BlockRequest> Missing()
        {
            for (var b = 0; b < _received.Length; b++)
                if (!_received[b])
                    yield return Block(b);
        }

        public BlockRequest MarkRequested(BlockRequest block)
        {
            _requested[block.Begin / BlockSize]++;
            return block;
        }

        public void Release(BlockRequest block)
        {
            var b = block.Begin / BlockSize;
            if (_requested[b] > 0)
                _requested[b]--;
        }

        public BlockResult Receive(int begin, ReadOnlySpan<byte> data)
        {
            if (begin < 0 || begin % BlockSize != 0 || begin >= Buffer.Length)
                return BlockResult.Ignored;
            var b = begin / BlockSize;
            if (_received[b] || data.Length != Block(b).Length)
                return BlockResult.Ignored;

            data.CopyTo(Buffer.AsSpan(begin));
            _received[b] = true;
            _receivedCount++;
            return _receivedCount == _received.Length ? BlockResult.PieceComplete : BlockResult.Accepted;
        }

        private BlockRequest Block(int b)
        {
            var begin = b * BlockSize;
            return new BlockRequest(Index, begin, Math.Min(BlockSize, Buffer.Length - begin));
        }
    }
}
