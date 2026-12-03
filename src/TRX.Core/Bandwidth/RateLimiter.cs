using System.Diagnostics;

namespace TRX.Core.Bandwidth;

/// <summary>
/// Balde de fichas compartilhado por todas as conexões: quem passa do limite espera.
/// O saldo pode ficar negativo (um bloco grande passa e a dívida é paga com espera),
/// o que mantém a média certa sem quebrar blocos.
/// </summary>
public sealed class RateLimiter
{
    private readonly object _gate = new();
    private long _bytesPerSecond;
    private double _tokens;
    private long _lastTicks = Stopwatch.GetTimestamp();

    /// <summary>Limite em bytes por segundo; 0 é sem limite.</summary>
    public long BytesPerSecond
    {
        get => Volatile.Read(ref _bytesPerSecond);
        set
        {
            lock (_gate)
            {
                _bytesPerSecond = Math.Max(0, value);
                _tokens = Math.Min(_tokens, _bytesPerSecond);
            }
        }
    }

    public bool IsLimited => BytesPerSecond > 0;

    /// <summary>Gasta <paramref name="bytes"/>; espera se o balde ficou devendo.</summary>
    public async ValueTask ConsumeAsync(int bytes, CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_gate)
        {
            var rate = _bytesPerSecond;
            if (rate <= 0)
                return;
            var now = Stopwatch.GetTimestamp();
            _tokens = Math.Min(rate, _tokens + Stopwatch.GetElapsedTime(_lastTicks, now).TotalSeconds * rate);
            _lastTicks = now;
            _tokens -= bytes;
            if (_tokens >= 0)
                return;
            wait = TimeSpan.FromSeconds(-_tokens / rate);
        }
        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Os dois limites globais do app: recebimento e envio.</summary>
public sealed class TransferLimits
{
    public RateLimiter Download { get; } = new();
    public RateLimiter Upload { get; } = new();
}
