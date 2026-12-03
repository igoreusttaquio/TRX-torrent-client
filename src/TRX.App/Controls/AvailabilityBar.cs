using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TRX.App.Controls;

/// <summary>Faixa com quantas cópias de cada trecho existem entre os peers conectados.</summary>
public sealed class AvailabilityBar : Control
{
    public static readonly StyledProperty<int[]?> AvailabilityProperty =
        AvaloniaProperty.Register<AvailabilityBar, int[]?>(nameof(Availability));

    private static readonly IBrush Orphan = new SolidColorBrush(Color.Parse("#FF8A70"));
    private static readonly IBrush Empty = new SolidColorBrush(Color.Parse("#1C2532"));
    private static readonly IBrush OnlyYou = new SolidColorBrush(Color.Parse("#3A4656"));

    static AvailabilityBar() => AffectsRender<AvailabilityBar>(AvailabilityProperty);

    public int[]? Availability { get => GetValue(AvailabilityProperty); set => SetValue(AvailabilityProperty, value); }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        using var clip = context.PushClip(new RoundedRect(bounds, 4));
        if (Availability is not { Length: > 0 } copies)
        {
            context.DrawRectangle(Empty, null, bounds);
            return;
        }

        var buckets = Math.Min(copies.Length, Math.Max(1, (int)(Bounds.Width / 4)));
        var peak = 1;
        foreach (var c in copies)
            peak = Math.Max(peak, c);
        var width = Bounds.Width / buckets;
        for (var b = 0; b < buckets; b++)
        {
            var first = (int)((long)b * copies.Length / buckets);
            var last = Math.Max(first + 1, (int)((long)(b + 1) * copies.Length / buckets));
            // Mostra o pior pedaço que falta no trecho: é ele que pode travar o download.
            // -1 = pedaço que você já tem e nenhum peer conectado tem.
            var min = int.MaxValue;
            for (var i = first; i < last; i++)
                if (copies[i] >= 0)
                    min = Math.Min(min, copies[i]);
            var brush = min == int.MaxValue ? OnlyYou : min == 0 ? Orphan : Shade((double)min / peak);
            context.DrawRectangle(brush, null, new Rect(b * width, 0, width + 0.5, Bounds.Height));
        }
    }

    private static IBrush Shade(double t)
        => new SolidColorBrush(HslColor.ToRgb(173, 0.70, 0.22 + 0.38 * Math.Clamp(t, 0, 1)));
}
