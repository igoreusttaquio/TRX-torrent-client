using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TRX.Core.Downloads;

namespace TRX.App.Controls;

/// <summary>
/// Mapa dos pedaços em quadradinhos. Se não couber um quadrado por pedaço, cada célula
/// junta vários, e a cor mostra quanto daquele trecho já chegou.
/// </summary>
public sealed class PieceMap : Control
{
    public static readonly StyledProperty<PieceState[]?> PiecesProperty =
        AvaloniaProperty.Register<PieceMap, PieceState[]?>(nameof(Pieces));

    public static readonly StyledProperty<int> PlayerPieceProperty =
        AvaloniaProperty.Register<PieceMap, int>(nameof(PlayerPiece), -1);

    private const double Gap = 2;
    private static readonly Color Have = Color.Parse("#14C8B4");
    private Color _missing;
    private IBrush _window = Brushes.Transparent;
    private IBrush _downloading = Brushes.Transparent;

    static PieceMap() => AffectsRender<PieceMap>(PiecesProperty, PlayerPieceProperty);

    public PieceMap() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    /// <summary>Pedaço onde o player lê (marcado em branco), ou -1.</summary>
    public int PlayerPiece { get => GetValue(PlayerPieceProperty); set => SetValue(PlayerPieceProperty, value); }

    public PieceState[]? Pieces { get => GetValue(PiecesProperty); set => SetValue(PiecesProperty, value); }

    /// <summary>Quantos pedaços cada célula representa no tamanho atual (1 quando cabe tudo).</summary>
    public int PiecesPerCell { get; private set; } = 1;

    public override void Render(DrawingContext context)
    {
        if (Pieces is not { Length: > 0 } pieces || Bounds.Width < 10 || Bounds.Height < 10)
            return;

        _missing = ThemeBrush.Color(this, "TrxPieceMissingBrush", Color.Parse("#253040"));
        _window = ThemeBrush.Find(this, "TrxPieceWindowBrush", Brushes.Teal);
        _downloading = ThemeBrush.Find(this, "TrxPieceActiveBrush", Brushes.Aquamarine);
        var player = ThemeBrush.Find(this, "TrxPaperBrush", Brushes.White);
        var (cell, perCell) = Layout(pieces.Length, Bounds.Width, Bounds.Height);
        PiecesPerCell = perCell;
        var columns = Math.Max(1, (int)((Bounds.Width + Gap) / (cell + Gap)));
        var cells = (pieces.Length + perCell - 1) / perCell;

        for (var c = 0; c < cells; c++)
        {
            var first = c * perCell;
            var last = Math.Min(pieces.Length, first + perCell);
            var rect = new Rect(c % columns * (cell + Gap), c / columns * (cell + Gap), cell, cell);
            var brush = PlayerPiece >= first && PlayerPiece < last ? player : BrushFor(pieces, first, last);
            context.DrawRectangle(brush, null, rect, 2, 2);
        }
    }

    private IBrush BrushFor(PieceState[] pieces, int first, int last)
    {
        var have = 0;
        var window = false;
        var downloading = false;
        for (var i = first; i < last; i++)
        {
            switch (pieces[i])
            {
                case PieceState.Have:
                    have++;
                    break;
                case PieceState.Downloading:
                    downloading = true;
                    break;
                case PieceState.Window:
                    window = true;
                    break;
            }
        }
        if (downloading)
            return _downloading;
        if (have == last - first)
            return new SolidColorBrush(Have);
        if (window)
            return _window;
        var missing = _missing;
        if (have == 0)
            return new SolidColorBrush(missing);
        var t = (double)have / (last - first); // trecho em parte baixado: mistura as cores
        return new SolidColorBrush(Color.FromRgb(
            (byte)(missing.R + (Have.R - missing.R) * t),
            (byte)(missing.G + (Have.G - missing.G) * t),
            (byte)(missing.B + (Have.B - missing.B) * t)));
    }

    /// <summary>O maior quadrado (de 10 a 5 px) que cabe; abaixo disso, junta pedaços por célula.</summary>
    private static (double Cell, int PerCell) Layout(int count, double width, double height)
    {
        for (var cell = 10.0; cell >= 5; cell--)
        {
            var columns = Math.Max(1, (int)((width + Gap) / (cell + Gap)));
            var rows = (int)((height + Gap) / (cell + Gap));
            if ((long)columns * rows >= count)
                return (cell, 1);
        }
        var smallColumns = Math.Max(1, (int)((width + Gap) / (5 + Gap)));
        var smallRows = Math.Max(1, (int)((height + Gap) / (5 + Gap)));
        return (5, (int)Math.Ceiling((double)count / (smallColumns * smallRows)));
    }
}
