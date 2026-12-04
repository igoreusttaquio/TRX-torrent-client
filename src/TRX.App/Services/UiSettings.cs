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

/// <summary>
/// Preferências da interface (tema e player), salvas em <c>ui.json</c> na pasta de dados.
/// Ficam fora do Core: não mudam nada nos downloads.
/// </summary>
public static class UiSettings
{
    private static string FilePath => Path.Combine(App.DataDirectory, "ui.json");
    private static Saved _saved = new();

    public static ThemeMode Theme => Enum.TryParse<ThemeMode>(_saved.Theme, true, out var mode) ? mode : ThemeMode.System;

    /// <summary>O player abre maximizado (lembra como foi deixado da última vez).</summary>
    public static bool PlayerMaximized { get => _saved.PlayerMaximized; set { _saved.PlayerMaximized = value; Save(); } }

    /// <summary>Filtro de nitidez do VLC ligado.</summary>
    public static bool PlayerSharpen { get => _saved.PlayerSharpen; set { _saved.PlayerSharpen = value; Save(); } }

    /// <summary>Vídeo preenche a janela (corta as bordas) em vez de caber inteiro.</summary>
    public static bool PlayerFill { get => _saved.PlayerFill; set { _saved.PlayerFill = value; Save(); } }

    /// <summary>Fechar a janela manda o TRX para a bandeja (os downloads continuam). Sair é pelo menu da bandeja.</summary>
    public static bool CloseToTray { get => _saved.CloseToTray; set { _saved.CloseToTray = value; Save(); } }

    /// <summary>Já avisamos uma vez que o TRX continua rodando na bandeja.</summary>
    public static bool TrayNoticeShown { get => _saved.TrayNoticeShown; set { _saved.TrayNoticeShown = value; Save(); } }

    /// <summary>Lê as preferências e aplica o tema. Chamado na abertura, antes da janela aparecer.</summary>
    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { } saved)
                _saved = saved;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        ApplyTheme(Theme);
    }

    public static void SetTheme(ThemeMode mode)
    {
        _saved.Theme = mode.ToString();
        ApplyTheme(mode);
        Save();
    }

    private static void ApplyTheme(ThemeMode mode)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_saved));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class Saved
    {
        public string Theme { get; set; } = "System";
        public bool PlayerMaximized { get; set; }
        public bool PlayerSharpen { get; set; }
        public bool PlayerFill { get; set; }
        public bool CloseToTray { get; set; } = true;
        public bool TrayNoticeShown { get; set; }
    }
}
