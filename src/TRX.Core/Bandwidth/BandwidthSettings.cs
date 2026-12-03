namespace TRX.Core.Bandwidth;

/// <summary>
/// Limites de velocidade em KiB/s (0 = sem limite) e um modo alternativo,
/// que vale num horário (por exemplo, à noite livre e de dia devagar) ou quando ligado à mão.
/// </summary>
public sealed record BandwidthSettings
{
    public int DownloadKiB { get; init; }
    public int UploadKiB { get; init; }

    public int AltDownloadKiB { get; init; } = 512;
    public int AltUploadKiB { get; init; } = 128;

    /// <summary>Liga o modo alternativo sozinho no horário abaixo.</summary>
    public bool ScheduleEnabled { get; init; }

    /// <summary>Ligado à mão: vale até desligar, sem olhar o horário.</summary>
    public bool AltManual { get; init; }

    /// <summary>Início e fim em minutos desde a meia-noite. Se o fim é antes do início, passa da meia-noite.</summary>
    public int StartMinute { get; init; } = 8 * 60;
    public int EndMinute { get; init; } = 18 * 60;

    /// <summary>Dias em que o horário vale (o dia em que o período começa).</summary>
    public DaysOfWeek Days { get; init; } = DaysOfWeek.Weekdays;

    /// <summary>O modo alternativo está valendo nesse momento (hora local)?</summary>
    public bool IsAltActive(DateTime local)
    {
        if (AltManual)
            return true;
        if (!ScheduleEnabled || StartMinute == EndMinute)
            return false;
        var minute = local.Hour * 60 + local.Minute;
        if (StartMinute < EndMinute)
            return Has(local.DayOfWeek) && minute >= StartMinute && minute < EndMinute;
        // Passa da meia-noite: antes do fim conta como o período que começou ontem.
        return minute >= StartMinute ? Has(local.DayOfWeek)
            : minute < EndMinute && Has(local.AddDays(-1).DayOfWeek);
    }

    /// <summary>Limites em bytes por segundo nesse momento.</summary>
    public (long Download, long Upload, bool Alt) LimitsAt(DateTime local)
    {
        var alt = IsAltActive(local);
        return alt
            ? (AltDownloadKiB * 1024L, AltUploadKiB * 1024L, true)
            : (DownloadKiB * 1024L, UploadKiB * 1024L, false);
    }

    /// <summary>Próxima vez em que o modo muda sozinho (para mostrar "até 18:00"), ou null.</summary>
    public DateTime? NextChange(DateTime local)
    {
        if (AltManual || !ScheduleEnabled || StartMinute == EndMinute)
            return null;
        var current = IsAltActive(local);
        var time = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Kind);
        for (var i = 1; i <= 8 * 24 * 60; i++)
        {
            var next = time.AddMinutes(i);
            if (IsAltActive(next) != current)
                return next;
        }
        return null;
    }

    private bool Has(DayOfWeek day) => (Days & (DaysOfWeek)(1 << (int)day)) != 0;
}

[Flags]
public enum DaysOfWeek
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    Weekend = Saturday | Sunday,
    All = Weekdays | Weekend,
}
