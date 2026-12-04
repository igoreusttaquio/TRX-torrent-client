using System;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Styling;

namespace TRX.App.Services;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>Tema do app (seguir o sistema, claro ou escuro), salvo em <c>ui.json</c> na pasta de dados.</summary>
public static class ThemeService
{
    private static string FilePath => Path.Combine(App.DataDirectory, "ui.json");

    public static ThemeMode Current { get; private set; } = ThemeMode.System;

    /// <summary>Lê o tema salvo e aplica. Chamado na abertura, antes da janela aparecer.</summary>
    public static void LoadAndApply()
    {
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { } saved
                && Enum.TryParse<ThemeMode>(saved.Theme, ignoreCase: true, out var mode))
                Current = mode;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        Apply(Current);
    }

    public static void Set(ThemeMode mode)
    {
        Current = mode;
        Apply(mode);
        try
        {
            Directory.CreateDirectory(App.DataDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Saved { Theme = mode.ToString() }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Apply(ThemeMode mode)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
    }

    private sealed class Saved
    {
        public string Theme { get; set; } = "System";
    }
}
