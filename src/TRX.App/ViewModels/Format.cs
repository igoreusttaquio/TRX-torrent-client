using System;
using System.Globalization;

namespace TRX.App.ViewModels;

/// <summary>Textos de tamanho, velocidade e tempo no formato brasileiro.</summary>
public static class Format
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1) // 1000 em diante já vira a unidade seguinte: "1,0 MB", não "1018 KB"
        {
            value /= 1024;
            unit++;
        }
        var format = unit == 0 || value >= 100 ? "0" : "0.0";
        return value.ToString(format, PtBr) + " " + Units[unit];
    }

    public static string Speed(double bytesPerSecond) => Bytes((long)bytesPerSecond) + "/s";

    public static string Percent(double fraction) => (fraction * 100).ToString("0.0", PtBr) + "%";

    public static string Remaining(TimeSpan time)
    {
        if (time.TotalSeconds < 60)
            return "menos de 1 min";
        if (time.TotalMinutes < 60)
            return $"{(int)time.TotalMinutes} min";
        if (time.TotalHours < 24)
            return $"{(int)time.TotalHours} h {time.Minutes:00} min";
        return $"{(int)time.TotalDays} dias";
    }

    /// <summary>Inteiro com separador de milhar: "15.566".</summary>
    public static string Count(long value) => value.ToString("N0", PtBr);

    public static string Ratio(double ratio) => ratio.ToString("0.00", PtBr);

    public static string Number(double value, string format = "0.0") => value.ToString(format, PtBr);

    /// <summary>"3 dez 2026, 14:02" no fuso do computador.</summary>
    public static string Date(DateTimeOffset date)
        => date.ToLocalTime().ToString("d MMM yyyy, HH:mm", PtBr).Replace(".", "");

    /// <summary>"4 min 20 s", "2 h 05 min", "3 dias".</summary>
    public static string Duration(TimeSpan time)
    {
        if (time.TotalSeconds < 60)
            return $"{(int)time.TotalSeconds} s";
        if (time.TotalMinutes < 60)
            return $"{(int)time.TotalMinutes} min {time.Seconds:00} s";
        if (time.TotalHours < 24)
            return $"{(int)time.TotalHours} h {time.Minutes:00} min";
        return $"{(int)time.TotalDays} dias";
    }

    /// <summary>Contagem regressiva curta: "27:14" ou "1:02:10".</summary>
    public static string Countdown(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }
}
