using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TRX.App.Controls;

/// <summary>Mini-gráfico de linha (velocidade recente). Troque a lista inteira para redesenhar.</summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IReadOnlyList<double>?> SecondValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(SecondValues));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke), Brushes.Teal);

    public static readonly StyledProperty<IBrush?> SecondStrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(SecondStroke));

    public static readonly StyledProperty<bool> ShowAreaProperty =
        AvaloniaProperty.Register<Sparkline, bool>(nameof(ShowArea));

    static Sparkline()
        => AffectsRender<Sparkline>(ValuesProperty, SecondValuesProperty, StrokeProperty, SecondStrokeProperty, ShowAreaProperty);

    public IReadOnlyList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public IReadOnlyList<double>? SecondValues { get => GetValue(SecondValuesProperty); set => SetValue(SecondValuesProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? SecondStroke { get => GetValue(SecondStrokeProperty); set => SetValue(SecondStrokeProperty, value); }
    public bool ShowArea { get => GetValue(ShowAreaProperty); set => SetValue(ShowAreaProperty, value); }

    public override void Render(DrawingContext context)
    {
        var max = Math.Max(Max(Values), Max(SecondValues));
        if (max <= 0)
            max = 1;
        max *= 1.1;
        if (Values is { Count: > 1 } values && Stroke is { } stroke)
            Chart.DrawSeries(context, values, Bounds.Size, max, stroke, ShowArea);
        if (SecondValues is { Count: > 1 } second && SecondStroke is { } secondStroke)
            Chart.DrawSeries(context, second, Bounds.Size, max, secondStroke, area: false);
    }

    private static double Max(IReadOnlyList<double>? values)
    {
        var max = 0.0;
        if (values is not null)
            foreach (var v in values)
                max = Math.Max(max, v);
        return max;
    }
}

internal static class Chart
{
    public static void DrawSeries(DrawingContext context, IReadOnlyList<double> values, Size size, double max,
        IBrush stroke, bool area, double thickness = 1.6)
    {
        var step = size.Width / (values.Count - 1);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(Point(0), false);
            for (var i = 1; i < values.Count; i++)
                g.LineTo(Point(i));
            g.EndFigure(false);
        }
        if (area)
        {
            var fill = new StreamGeometry();
            using (var g = fill.Open())
            {
                g.BeginFigure(new Point(0, size.Height), true);
                for (var i = 0; i < values.Count; i++)
                    g.LineTo(Point(i));
                g.LineTo(new Point(size.Width, size.Height));
                g.EndFigure(true);
            }
            var color = stroke is ISolidColorBrush solid ? solid.Color : Colors.Teal;
            context.DrawGeometry(new SolidColorBrush(color, 0.16), null, fill);
        }
        context.DrawGeometry(null, new Pen(stroke, thickness, lineJoin: PenLineJoin.Round), geometry);

        Point Point(int i) => new(i * step, size.Height - 1 - Math.Min(values[i], max) / max * (size.Height - 3));
    }
}
