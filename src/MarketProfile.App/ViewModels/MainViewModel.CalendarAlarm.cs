using System.Globalization;
using System.Windows.Input;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core.Calendar;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Wskaźnik alarmu kalendarza w prawym górnym rogu okna: dzwonek z opisem najbliższego wydarzenia, które teraz
/// sygnalizuje (pas miga). Kliknięcie wycisza alarm tych wydarzeń; menu – wyłączenie / włączenie alarmów kalendarza.
/// </summary>
public sealed partial class MainViewModel
{
    private bool _calendarAlarmVisible;
    private bool _calendarAlarmMuted;
    private string _calendarAlarmTitle = string.Empty;
    private string _calendarAlarmCountdown = string.Empty;
    private string _calendarAlarmTooltip = string.Empty;

    /// <summary>Jest aktywny alarm (wydarzenie od wagi alarmu, którego pas teraz miga).</summary>
    public bool CalendarAlarmVisible
    {
        get => _calendarAlarmVisible;
        private set => SetProperty(ref _calendarAlarmVisible, value);
    }

    /// <summary>Wszystkie aktywne alarmy wyciszone (dzwonek przekreślony).</summary>
    public bool CalendarAlarmMuted
    {
        get => _calendarAlarmMuted;
        private set => SetProperty(ref _calendarAlarmMuted, value);
    }

    /// <summary>Krótki opis najbliższego wydarzenia, np. „CPI 08:30 ET” (+ „ +1” przy kilku naraz).</summary>
    public string CalendarAlarmTitle
    {
        get => _calendarAlarmTitle;
        private set => SetProperty(ref _calendarAlarmTitle, value);
    }

    /// <summary>Odliczanie do najbliższego wydarzenia, np. „za 4 min”.</summary>
    public string CalendarAlarmCountdown
    {
        get => _calendarAlarmCountdown;
        private set => SetProperty(ref _calendarAlarmCountdown, value);
    }

    /// <summary>Podpowiedź: pełne tytuły aktywnych wydarzeń i co robi kliknięcie.</summary>
    public string CalendarAlarmTooltip
    {
        get => _calendarAlarmTooltip;
        private set => SetProperty(ref _calendarAlarmTooltip, value);
    }

    /// <summary>Alarmy kalendarza włączone (to samo pole co w Ustawieniach „Dźwięk i komunikat przed wydarzeniem”).</summary>
    public bool CalendarAlarmsEnabled
    {
        get => _settings.Calendar.AlarmEnabled;
        set
        {
            if (value == _settings.Calendar.AlarmEnabled)
            {
                return;
            }

            _settings = _settings with { Calendar = _settings.Calendar with { AlarmEnabled = value } };
            SettingsStore.Save(_settings);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CalendarAlarmsDisabled));
            Hint(value ? "🔔 Alarmy kalendarza włączone" : "🔕 Alarmy kalendarza wyłączone (włączysz je dzwonkiem w prawym górnym rogu albo w Ustawieniach)");
            UpdateLoopSound();
            UpdateAlarmIndicator();
        }
    }

    /// <summary>Alarmy kalendarza wyłączone – w rogu mały szary dzwonek do ponownego włączenia.</summary>
    public bool CalendarAlarmsDisabled => !CalendarAlarmsEnabled;

    /// <summary>Kliknięcie dzwonka – przełącznik: wycisza alarm aktywnych wydarzeń, ponowne kliknięcie przywraca dźwięk.</summary>
    public ICommand MuteCalendarAlarmCommand => _muteCalendarAlarm ??= new AsyncRelayCommand(() =>
    {
        if (PriceLoopActive)
        {
            StopPriceAlertLoops(); // alarm poziomu w pętli – kliknięcie go kończy
        }
        else if (CalendarAlarmMuted)
        {
            UnmuteEventSound();
        }
        else
        {
            MuteEventSound();
        }

        return Task.CompletedTask;
    });

    public ICommand ToggleCalendarAlarmsCommand => _toggleCalendarAlarms ??= new AsyncRelayCommand(() =>
    {
        CalendarAlarmsEnabled = !CalendarAlarmsEnabled;
        return Task.CompletedTask;
    });

    public ICommand EnableCalendarAlarmsCommand => _enableCalendarAlarms ??= new AsyncRelayCommand(() =>
    {
        CalendarAlarmsEnabled = true;
        return Task.CompletedTask;
    });

    private ICommand? _muteCalendarAlarm, _toggleCalendarAlarms, _enableCalendarAlarms;

    /// <summary>Co sekundę (zegar kalendarza) i po wyciszeniu: stan dzwonka w rogu okna.</summary>
    private void UpdateAlarmIndicator()
    {
        if (PriceLoopActive)
        {
            ShowPriceLoopIndicator();
            return;
        }

        var now = CalendarNow;
        var active = SignalMuted
            ? []
            : ChartEvents(_settings.Calendar.AlarmMinImportance).Where(e => IsBlinking(e, now)).OrderBy(e => e.Start).ToList();

        CalendarAlarmVisible = active.Count > 0;
        if (active.Count == 0)
        {
            CalendarAlarmMuted = false;
            return;
        }

        var first = active[0];
        var et = TimeZoneInfo.ConvertTime(first.Start, UsMarketCalendar.Eastern).ToString("HH:mm", CultureInfo.InvariantCulture);
        CalendarAlarmTitle = $"{ShortTitle(first.Title)} {et} ET" + (active.Count > 1 ? $"  +{active.Count - 1}" : string.Empty);
        CalendarAlarmCountdown = Countdown(first.Start - now);
        CalendarAlarmMuted = active.All(e => _mutedLoopEvents.Contains(LoopKey(e)));
        CalendarAlarmTooltip = string.Join("\n", active.Select(e =>
                $"{e.Title} – {TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern).ToString("HH:mm", CultureInfo.InvariantCulture)} ET ({Countdown(e.Start - now)})")) +
            (CalendarAlarmMuted ? "\n\nAlarm wyciszony – kliknij, aby przywrócić dźwięk. Prawy przycisk – wyłączenie alarmów kalendarza."
                : "\n\nKliknij, aby wyciszyć alarm. Prawy przycisk – wyłączenie alarmów kalendarza.");
    }

    /// <summary>Dzwonek dla alarmu poziomu grającego w pętli: opis poziomu i czas do samoczynnego końca.</summary>
    private void ShowPriceLoopIndicator()
    {
        var loops = _priceLoops.Values.OrderByDescending(l => l.StartedUtc).ToList();
        var first = loops[0];
        var left = first.StartedUtc + PriceLoopLimit - DateTime.UtcNow;
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        CalendarAlarmVisible = true;
        CalendarAlarmMuted = false;
        CalendarAlarmTitle = first.Title + (loops.Count > 1 ? $"  +{loops.Count - 1}" : string.Empty);
        CalendarAlarmCountdown = $"stop za {(int)left.TotalMinutes}:{left.Seconds:00}";
        CalendarAlarmTooltip = "Alarm poziomu – dźwięk w pętli:\n" + string.Join("\n", loops.Select(l => l.Title)) +
                               "\n\nKliknij, aby zatrzymać alarm poziomu.";
    }
}
