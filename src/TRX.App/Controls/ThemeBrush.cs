using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace TRX.App.Controls;

/// <summary>Busca um pincel da paleta no tema atual do controle (claro ou escuro).</summary>
internal static class ThemeBrush
{
    public static IBrush Find(Control control, string key, IBrush fallback)
        => control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    public static Color Color(Control control, string key, Color fallback)
        => Find(control, key, new SolidColorBrush(fallback)) is ISolidColorBrush solid ? solid.Color : fallback;

    public static bool IsLight(Control control) => control.ActualThemeVariant == ThemeVariant.Light;
}
