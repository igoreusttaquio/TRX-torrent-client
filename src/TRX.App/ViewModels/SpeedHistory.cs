using System;

namespace TRX.App.ViewModels;

/// <summary>As últimas N amostras de velocidade (uma por segundo), para os gráficos.</summary>
public sealed class SpeedHistory(int capacity)
{
    private readonly double[] _values = new double[capacity];
    private int _next;
    private int _count;

    public void Push(double value)
    {
        _values[_next] = value;
        _next = (_next + 1) % _values.Length;
        _count = Math.Min(_count + 1, _values.Length);
    }

    /// <summary>As últimas <paramref name="count"/> amostras, da mais antiga à mais nova. Completa com zeros no começo.</summary>
    public double[] Last(int count)
    {
        count = Math.Min(count, _values.Length);
        var result = new double[count];
        for (var i = 0; i < count; i++)
        {
            var age = count - i; // 1 = a mais nova
            if (age <= _count)
                result[i] = _values[((_next - age) % _values.Length + _values.Length) % _values.Length];
        }
        return result;
    }
}
