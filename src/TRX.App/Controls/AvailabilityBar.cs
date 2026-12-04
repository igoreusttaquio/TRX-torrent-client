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

    static AvailabilityBar() => AffectsRender<AvailabilityBar>(AvailabilityProperty);

    public AvailabilityBar() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public int[]? Availability { get => GetValue(AvailabilityProperty); set => SetValue(AvailabilityProperty, value); }

    public override void Render(DrawingContext context)
    {
        var orphan = ThemeBrush.Find(this, "HealthRiskBrush", Brushes.OrangeRed);
        var empty = ThemeBrush.Find(this, "TrxLineBrush", Brushes.DimGray);
        var onlyYou = ThemeBrush.Find(this, "TrxOnlyYouBrush", Brushes.Gray);
        var light = ThemeBrush.IsLight(this);
        var bounds = new Rect(Bounds.Size);
        using var clip = context.PushClip(new RoundedRect(bounds, 4));
        if (Availability is not { Length: > 0 } copies)
        {
            context.DrawRectangle(empty, null, bounds);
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
            var brush = min == int.MaxValue ? onlyYou : min == 0 ? orphan : Shade((double)min / peak, light);
            context.DrawRectangle(brush, null, new Rect(b * width, 0, width + 0.5, Bounds.Height));
        }
    }

    /// <summary>Mais cópias, cor mais forte: no escuro clareia, no claro escurece.</summary>
    private static IBrush Shade(double t, bool light)
    {
        t = Math.Clamp(t, 0, 1);
        return new SolidColorBrush(HslColor.ToRgb(173, 0.70, light ? 0.86 - 0.46 * t : 0.22 + 0.38 * t));
    }
}
