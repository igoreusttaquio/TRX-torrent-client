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
        while (value >= 1024 && unit < Units.Length - 1)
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
}
