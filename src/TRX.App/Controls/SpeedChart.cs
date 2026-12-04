using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TRX.App.ViewModels;

namespace TRX.App.Controls;

/// <summary>Gráfico de download e upload com linhas de grade e escala em bytes por segundo.</summary>
public sealed class SpeedChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> DownloadProperty =
        AvaloniaProperty.Register<SpeedChart, IReadOnlyList<double>?>(nameof(Download));

    public static readonly StyledProperty<IReadOnlyList<double>?> UploadProperty =
        AvaloniaProperty.Register<SpeedChart, IReadOnlyList<double>?>(nameof(Upload));

    private static readonly IBrush Down = new SolidColorBrush(Color.Parse("#14C8B4"));
    private static readonly IBrush Up = new SolidColorBrush(Color.Parse("#FF6B4A"));
    private static readonly Typeface Font = new("Inter, Segoe UI, sans-serif");

    private IBrush _label = Brushes.Gray;

    static SpeedChart() => AffectsRender<SpeedChart>(DownloadProperty, UploadProperty);

    public SpeedChart() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public IReadOnlyList<double>? Download { get => GetValue(DownloadProperty); set => SetValue(DownloadProperty, value); }
    public IReadOnlyList<double>? Upload { get => GetValue(UploadProperty); set => SetValue(UploadProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        var max = Math.Max(NiceMax(Peak(Download)), NiceMax(Peak(Upload)));
        var grid = ThemeBrush.Find(this, "TrxLineBrush", Brushes.DimGray);
        _label = ThemeBrush.Find(this, "TrxMutedBrush", Brushes.Gray);

        for (var i = 1; i <= 3; i++)
        {
            var y = Math.Round(size.Height * i / 4) + 0.5;
            context.DrawLine(new Pen(grid, 1), new Point(0, y), new Point(size.Width, y));
        }

        if (Download is { Count: > 1 } down)
            Chart.DrawSeries(context, down, size, max, Down, area: true, thickness: 2);
        if (Upload is { Count: > 1 } up)
            Chart.DrawSeries(context, up, size, max, Up, area: false, thickness: 2);

        DrawText(context, Format.Speed(max), new Point(10, 6));
        DrawText(context, Format.Speed(max / 2), new Point(10, size.Height / 2 + 4));
        var now = Text("agora");
        context.DrawText(now, new Point(size.Width - now.Width - 10, size.Height - now.Height - 6));
    }

    private void DrawText(DrawingContext context, string text, Point at) => context.DrawText(Text(text), at);

    private FormattedText Text(string text)
        => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 10.5, _label);

    private static double Peak(IReadOnlyList<double>? values)
    {
        var max = 0.0;
        if (values is not null)
            foreach (var v in values)
                max = Math.Max(max, v);
        return max;
    }

    /// <summary>Arredonda o topo da escala para 1, 2 ou 5 × 10^n (mínimo 64 KB/s).</summary>
    private static double NiceMax(double peak)
    {
        peak = Math.Max(peak * 1.1, 64 * 1024);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        foreach (var step in new[] { 1.0, 2, 5, 10 })
            if (step * magnitude >= peak)
                return step * magnitude;
        return 10 * magnitude;
    }
}
