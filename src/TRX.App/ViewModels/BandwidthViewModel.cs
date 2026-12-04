using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRX.Core.Bandwidth;
using TRX.Core.Downloads;

namespace TRX.App.ViewModels;

/// <summary>Limites de velocidade e o modo lento por horário, editados no painel da barra lateral.</summary>
public partial class BandwidthViewModel : ViewModelBase
{
    private readonly DownloadManager _manager;
    private bool _loading;

    public BandwidthViewModel(DownloadManager manager)
    {
        _manager = manager;
        Days =
        [
            new DayViewModel(DaysOfWeek.Sunday, "D", "Domingo", Changed),
            new DayViewModel(DaysOfWeek.Monday, "S", "Segunda", Changed),
            new DayViewModel(DaysOfWeek.Tuesday, "T", "Terça", Changed),
            new DayViewModel(DaysOfWeek.Wednesday, "Q", "Quarta", Changed),
            new DayViewModel(DaysOfWeek.Thursday, "Q", "Quinta", Changed),
            new DayViewModel(DaysOfWeek.Friday, "S", "Sexta", Changed),
            new DayViewModel(DaysOfWeek.Saturday, "S", "Sábado", Changed),
        ];
        Load();
    }

    public IReadOnlyList<DayViewModel> Days { get; }

    // Limites normais (KB/s; 0 = sem limite).
    [ObservableProperty] public partial decimal? DownloadKiB { get; set; }
    [ObservableProperty] public partial decimal? UploadKiB { get; set; }
    // Modo lento.
    [ObservableProperty] public partial decimal? AltDownloadKiB { get; set; }
    [ObservableProperty] public partial decimal? AltUploadKiB { get; set; }
    [ObservableProperty] public partial bool ScheduleEnabled { get; set; }
    [ObservableProperty] public partial bool AltManual { get; set; }
    [ObservableProperty] public partial TimeSpan? Start { get; set; }
    [ObservableProperty] public partial TimeSpan? End { get; set; }

    // O que a barra lateral mostra.
    [ObservableProperty] public partial bool IsAltActive { get; set; }
    [ObservableProperty] public partial bool IsLimited { get; set; }
    [ObservableProperty] public partial string LimitText { get; set; } = "";
    [ObservableProperty] public partial string ModeText { get; set; } = "";
    [ObservableProperty] public partial string ScheduleText { get; set; } = "";

    partial void OnDownloadKiBChanged(decimal? value) => Changed();
    partial void OnUploadKiBChanged(decimal? value) => Changed();
    partial void OnAltDownloadKiBChanged(decimal? value) => Changed();
    partial void OnAltUploadKiBChanged(decimal? value) => Changed();
    partial void OnScheduleEnabledChanged(bool value) => Changed();
    partial void OnAltManualChanged(bool value) => Changed();
    partial void OnStartChanged(TimeSpan? value) => Changed();
    partial void OnEndChanged(TimeSpan? value) => Changed();

    /// <summary>Botão da tartaruga: liga ou desliga o modo lento na hora.</summary>
    [RelayCommand]
    private void ToggleAlt()
    {
        // Se o horário já ligou o modo lento, desligar à mão não tem como: avisa pelo texto.
        AltManual = !AltManual;
    }

    [RelayCommand]
    private void ClearLimits()
    {
        DownloadKiB = 0;
        UploadKiB = 0;
    }

    private void Load()
    {
        _loading = true;
        var s = _manager.Bandwidth;
        DownloadKiB = s.DownloadKiB;
        UploadKiB = s.UploadKiB;
        AltDownloadKiB = s.AltDownloadKiB;
        AltUploadKiB = s.AltUploadKiB;
        ScheduleEnabled = s.ScheduleEnabled;
        AltManual = s.AltManual;
        Start = TimeSpan.FromMinutes(s.StartMinute);
        End = TimeSpan.FromMinutes(s.EndMinute);
        foreach (var day in Days)
            day.IsOn = s.Days.HasFlag(day.Day);
        _loading = false;
        Refresh();
    }

    /// <summary>Recarrega da lista salva (depois que o gerenciador lê o arquivo).</summary>
    public void Reload() => Load();

    private void Changed()
    {
        if (_loading)
            return;
        _manager.Bandwidth = new BandwidthSettings
        {
            DownloadKiB = Kib(DownloadKiB),
            UploadKiB = Kib(UploadKiB),
            AltDownloadKiB = Kib(AltDownloadKiB),
            AltUploadKiB = Kib(AltUploadKiB),
            ScheduleEnabled = ScheduleEnabled,
            AltManual = AltManual,
            StartMinute = Minutes(Start),
            EndMinute = Minutes(End),
            Days = Days.Where(d => d.IsOn).Aggregate(DaysOfWeek.None, (all, d) => all | d.Day),
        };
        Refresh();
        _ = SaveAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
            await _manager.SaveAsync();
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Atualiza os textos (chamado a cada segundo: o horário pode virar).</summary>
    public void Refresh()
    {
        var settings = _manager.Bandwidth;
        var now = _manager.Clock();
        var (down, up, alt) = settings.LimitsAt(now);
        IsAltActive = alt;
        IsLimited = down > 0 || up > 0;
        LimitText = !IsLimited ? "Sem limite"
            : $"↓ {Limit(down)}   ↑ {Limit(up)}";

        var next = settings.NextChange(now);
        ModeText = alt
            ? settings.AltManual ? "Modo lento ligado" : next is { } end ? $"Modo lento até {end:HH\\:mm}" : "Modo lento pelo horário"
            : next is { } start ? $"Modo lento às {start:HH\\:mm}" + (start.Date != now.Date ? $" de {DayName(start)}" : "")
            : "Velocidade normal";

        var days = settings.Days switch
        {
            DaysOfWeek.All => "todos os dias",
            DaysOfWeek.Weekdays => "dias úteis",
            DaysOfWeek.Weekend => "fins de semana",
            DaysOfWeek.None => "nenhum dia",
            _ => string.Join(", ", Days.Where(d => d.IsOn).Select(d => d.Name[..3].ToLowerInvariant())),
        };
        ScheduleText = $"Das {Clock(settings.StartMinute)} às {Clock(settings.EndMinute)}, {days}"
                       + (settings.EndMinute < settings.StartMinute ? " (passa da meia-noite)" : "");
    }

    private static string Limit(long bytesPerSecond) => bytesPerSecond == 0 ? "livre" : Format.Speed(bytesPerSecond);
    private static int Kib(decimal? value) => (int)Math.Clamp(value ?? 0, 0, 10_000_000);
    private static int Minutes(TimeSpan? time) => (int)Math.Clamp((time ?? TimeSpan.Zero).TotalMinutes, 0, 24 * 60 - 1);
    private static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    private string DayName(DateTime date)
        => Days.First(d => d.Day == (DaysOfWeek)(1 << (int)date.DayOfWeek)).Name.ToLowerInvariant();
}

/// <summary>Um dia da semana no seletor do horário.</summary>
public partial class DayViewModel(DaysOfWeek day, string letter, string name, Action changed) : ViewModelBase
{
    public DaysOfWeek Day { get; } = day;
    public string Letter { get; } = letter;
    public string Name { get; } = name;

    [ObservableProperty] public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value) => changed();
}
