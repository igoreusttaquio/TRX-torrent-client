namespace TRX.Core.Downloads;

public sealed partial class TorrentDownloader
{
    /// <summary>Tamanho mínimo da janela de streaming à frente do player.</summary>
    public const long StreamingWindowBytes = 16 * 1024 * 1024;

    private readonly Dictionary<int, List<TaskCompletionSource>> _pieceWaiters = [];

    /// <summary>
    /// Prioriza os pedaços a partir deste byte do torrent (posição do player), sem passar de
    /// <paramref name="limitOffset"/> (o fim do arquivo que está tocando).
    /// </summary>
    public void SetStreamingPosition(long torrentOffset, long? limitOffset = null)
    {
        var piece = (int)Math.Clamp(torrentOffset / _torrent.PieceLength, 0, _torrent.PieceCount - 1);
        var count = (int)Math.Max(4, (StreamingWindowBytes + _torrent.PieceLength - 1) / _torrent.PieceLength);
        if (limitOffset is { } limit)
        {
            var lastPiece = (int)Math.Clamp((limit - 1) / _torrent.PieceLength, piece, _torrent.PieceCount - 1);
            count = Math.Min(count, lastPiece - piece + 1);
        }
        lock (_gate)
        {
            _streamingPosition = (torrentOffset, limitOffset);
            _picker?.SetPriorityWindow(piece, count);
        }
    }

    public void ClearStreaming()
    {
        lock (_gate)
        {
            _streamingPosition = null;
            _picker?.ClearPriorityWindow();
        }
    }

    private (long Offset, long? Limit)? _streamingPosition;

    /// <summary>
    /// Termina quando o pedaço estiver conferido e gravado. Se o download parar antes,
    /// termina com <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task WaitForPieceAsync(int piece, CancellationToken cancellationToken)
    {
        TaskCompletionSource waiter;
        lock (_gate)
        {
            if (_picker?.Have[piece] == true)
                return Task.CompletedTask;
            if (_stopped)
                return Task.FromCanceled(new CancellationToken(canceled: true));
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_pieceWaiters.TryGetValue(piece, out var list))
                _pieceWaiters[piece] = list = [];
            list.Add(waiter);
        }
        return waiter.Task.WaitAsync(cancellationToken);
    }

    private bool _stopped;

    partial void OnPieceVerified(int piece)
    {
        List<TaskCompletionSource>? waiters;
        lock (_gate)
            _pieceWaiters.Remove(piece, out waiters);
        waiters?.ForEach(w => w.TrySetResult());
    }

    /// <summary>
    /// Depois da conferência do disco: aplica a prioridade pedida antes dela e libera
    /// quem esperava pedaços que já estavam no disco.
    /// </summary>
    private void ApplyStreamingPosition()
    {
        if (_streamingPosition is { } position)
            SetStreamingPosition(position.Offset, position.Limit);

        List<TaskCompletionSource> ready = [];
        lock (_gate)
        {
            foreach (var piece in _pieceWaiters.Keys.Where(p => _picker!.Have[p]).ToList())
            {
                ready.AddRange(_pieceWaiters[piece]);
                _pieceWaiters.Remove(piece);
            }
        }
        ready.ForEach(w => w.TrySetResult());
    }

    /// <summary>Ao parar, quem esperava pedaços é liberado para tentar no próximo download.</summary>
    private void CancelPieceWaiters()
    {
        List<TaskCompletionSource> all;
        lock (_gate)
        {
            _stopped = true;
            all = _pieceWaiters.Values.SelectMany(w => w).ToList();
            _pieceWaiters.Clear();
        }
        all.ForEach(w => w.TrySetCanceled());
    }
}
