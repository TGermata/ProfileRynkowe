using System.Globalization;
using System.Windows.Media;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core.Calendar;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Kalendarz na wykresie TPO (pas zbliżającego się wydarzenia, minione w ich profilach), alarm przed wydarzeniem
/// i wydarzenia dnia w karcie „Otwarcie”. „Teraz” – czas symulacji albo zegar (<see cref="CalendarNow"/>).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Ile dni wstecz pokazywać minione wydarzenia na wykresie (dalej – profile i tak rzadko wczytane).</summary>
    private const int PastBandDays = 60;

    private EventBandOverlay _eventBands = EventBandOverlay.Empty;
    private DateTimeOffset? _lastAlarmCheck;
    private readonly HashSet<string> _alarmedEvents = [];

    /// <summary>Wydarzenia kalendarza na wykresie TPO.</summary>
    public EventBandOverlay EventBands
    {
        get => _eventBands;
        private set => SetProperty(ref _eventBands, value);
    }

    /// <summary>Menu „Wyświetlanie”: wydarzenia kalendarza na wykresie TPO.</summary>
    public bool ShowCalendarOnChart
    {
        get => _settings.Calendar.ShowOnChart;
        set
        {
            if (value != _settings.Calendar.ShowOnChart)
            {
                _settings = _settings with { Calendar = _settings.Calendar with { ShowOnChart = value } };
                SettingsStore.Save(_settings);
                OnPropertyChanged();
                UpdateEventBands();
            }
        }
    }

    partial void OnCalendarEventsChanged()
    {
        UpdateEventBands();
        UpdateOpeningCard(_profileStats); // wydarzenia dnia w karcie „Otwarcie”
    }

    /// <summary>Co sekundę (zegar kalendarza): pasy na wykresie i alarm.</summary>
    private void OnCalendarChartTimer()
    {
        UpdateLoopSound();
        UpdateEventBands();
        CheckCalendarAlarm();
    }

    /// <summary>
    /// Sygnalizacja (miganie, dźwięk) wyciszona: alarm wyłączony, w symulacji bez „także w symulacji”, podczas przewijania
    /// albo w podglądzie przed ▶.
    /// </summary>
    private bool SignalMuted
    {
        get
        {
            var c = _settings.Calendar;
            return !c.AlarmEnabled || IsSimulationMode && (!c.AlarmInSimulation || _simNavigating || _viewCutoff is not null || SimFeed is null);
        }
    }

    /// <summary>Czy pas wydarzenia teraz miga: od „miga od (min przed)” do chwili wydarzenia, wydarzenia od wagi sygnalizacji.</summary>
    private bool IsBlinking(MarketEvent e, DateTimeOffset now)
    {
        var c = _settings.Calendar;
        var blinkBefore = TimeSpan.FromMinutes(Math.Clamp(c.BlinkMinutesBefore, 1, 240));
        return c.BlinkEnabled && e.Importance >= c.AlarmMinImportance && now < e.Start && now >= e.Start - blinkBefore;
    }

    // =====================================================================
    // Dźwięk w kółko podczas migania
    // =====================================================================

    private DateTime _nextLoopSound = DateTime.MinValue;
    private bool _eventSoundLooping;
    private readonly HashSet<string> _mutedLoopEvents = [];

    private static string LoopKey(MarketEvent e) => $"{e.Id}|{e.Start.ToUnixTimeSeconds()}";

    /// <summary>
    /// Opcja „dźwięk w kółko”: dopóki pas wydarzenia miga, wybrany dźwięk gra co N sekund (w symulacji – tylko w trakcie
    /// odtwarzania). Kończy się sam z chwilą wydarzenia; wyciszenie – z menu podręcznego wykresu.
    /// </summary>
    private void UpdateLoopSound()
    {
        var c = _settings.Calendar;
        var now = CalendarNow;
        var active = c.LoopSoundWhileBlinking && !SignalMuted && (!IsSimulationMode || IsSimPlaying) &&
                     ChartEvents(c.AlarmMinImportance).Any(e => IsBlinking(e, now) && !_mutedLoopEvents.Contains(LoopKey(e)));
        _eventSoundLooping = active;
        if (!active)
        {
            _nextLoopSound = DateTime.MinValue;
            return;
        }

        if (DateTime.UtcNow >= _nextLoopSound)
        {
            AlertSoundPlayer.Play(c.AlarmSound);
            _nextLoopSound = DateTime.UtcNow.AddSeconds(Math.Clamp(c.LoopIntervalSeconds, 1, 60));
        }
    }

    /// <summary>Menu wykresu „🔕 Wycisz sygnał wydarzenia” – do następnego wydarzenia.</summary>
    public void MuteEventSound()
    {
        var now = CalendarNow;
        var muted = ChartEvents(_settings.Calendar.AlarmMinImportance).Where(e => IsBlinking(e, now)).ToList();
        foreach (var e in muted)
        {
            _mutedLoopEvents.Add(LoopKey(e));
        }

        _eventSoundLooping = false;
        UpdateEventBands();
        Hint(muted.Count == 0 ? "Brak sygnału do wyciszenia" : $"🔕 Wyciszono sygnał: {string.Join(", ", muted.Select(e => ShortTitle(e.Title)))}");
    }

    /// <summary>Wydarzenia widoczne na wykresie / w karcie: bez ukrytych i całodniowych, od wagi z ustawień.</summary>
    private IEnumerable<MarketEvent> ChartEvents(int minImportance) =>
        _calendarEvents.Where(e => !e.Hidden && !e.AllDay && e.Importance >= minImportance);

    private void UpdateEventBands()
    {
        var c = _settings.Calendar;
        if (!c.ShowOnChart || _calendarEvents.Count == 0)
        {
            SetEventBands(EventBandOverlay.Empty);
            return;
        }

        var now = CalendarNow;
        var profileSettings = _builder?.Settings ?? _settings.ToProfileSettings();
        var zone = profileSettings.TimeZone;
        var before = TimeSpan.FromMinutes(Math.Clamp(c.ShowMinutesBefore, 1, 1440));
        var after = TimeSpan.FromMinutes(Math.Clamp(c.ShowMinutesAfter, 0, 240));
        var upcoming = new List<EventBand>();
        var past = new List<EventBand>();
        foreach (var e in ChartEvents(c.ChartMinImportance))
        {
            var local = TimeZoneInfo.ConvertTime(e.Start, zone).DateTime;
            var et = TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern);
            if (e.Start > now - after && e.Start <= now + before)
            {
                var blink = IsBlinking(e, now);
                upcoming.Add(new EventBand(local, $"{ShortTitle(e.Title)} {et:HH:mm} ET · {Countdown(e.Start - now)}", blink, e.Importance));
            }
            else if (c.ShowPast && e.Start <= now - after && e.Start >= now.AddDays(-PastBandDays))
            {
                past.Add(new EventBand(local, $"{ShortTitle(e.Title)} {et:HH:mm}", Importance: e.Importance));
            }
        }

        if (upcoming.Count == 0 && past.Count == 0)
        {
            SetEventBands(EventBandOverlay.Empty);
            return;
        }

        SetEventBands(new EventBandOverlay(upcoming, past,
            Frozen(ColorUtil.ToBrush(c.BandColor, Math.Clamp(c.BandOpacity, 5, 100), "#FF9800")),
            Frozen(ColorUtil.ToBrush(c.BandColor, Math.Clamp(c.PastBandOpacity, 0, 100), "#FF9800")),
            Frozen(ColorUtil.ToBrush(c.BandColor, 100, "#FF9800")),
            Math.Clamp(c.BandWidth, 6, 200),
            profileSettings.TpoPeriod,
            // Faza „zapalona” migania: ten sam kolor, wyraźnie mocniej kryjący.
            Frozen(ColorUtil.ToBrush(c.BandColor, Math.Clamp((int)(c.BandOpacity * 2.5), 30, 85), "#FF9800")),
            Math.Clamp(c.BlinkIntervalMs, 150, 2000),
            _eventSoundLooping));
    }

    private void SetEventBands(EventBandOverlay overlay)
    {
        if (!overlay.SameAs(_eventBands))
        {
            EventBands = overlay;
        }
    }

    /// <summary>Krótki opis na wykres: nazwa do pierwszego „ – ” (np. „CPI – inflacja konsumencka” → „CPI”).</summary>
    private static string ShortTitle(string title)
    {
        var dash = title.IndexOf(" – ", StringComparison.Ordinal);
        var text = dash > 0 ? title[..dash] : title;
        return text.Length > 40 ? text[..40] + "…" : text;
    }

    // =====================================================================
    // Alarm
    // =====================================================================

    private void CheckCalendarAlarm()
    {
        var c = _settings.Calendar;
        var now = CalendarNow;
        var muted = SignalMuted;
        var last = _lastAlarmCheck;
        _lastAlarmCheck = now;
        if (last is { } back && now < back)
        {
            // Cofnięcie czasu (symulacja): wydarzenia po nowym czasie mogą znowu zaalarmować i znowu grać w kółko.
            _alarmedEvents.RemoveWhere(k => long.TryParse(k.Split('|')[1], out var start) && start > now.ToUnixTimeSeconds());
            _mutedLoopEvents.RemoveWhere(k => long.TryParse(k.Split('|')[1], out var start) && start > now.ToUnixTimeSeconds());
        }

        if (muted || last is not { } previous || now <= previous)
        {
            return; // wyciszony, pierwszy pomiar albo czas cofnięty (symulacja) – tylko punkt odniesienia
        }

        // Na żywo po dłuższej przerwie (uśpienie komputera) nie gramy zaległych alarmów.
        if (!IsSimulationMode && now - previous > TimeSpan.FromMinutes(5))
        {
            return;
        }

        // Każdy czas z listy (np. 15 i 5 min przed) – osobne ostrzeżenie; przy kilku naraz – jedno, najbliższe.
        var due = new List<(MarketEvent Event, int Minutes)>();
        foreach (var minutes in c.EffectiveLeadMinutes.Distinct())
        {
            var lead = TimeSpan.FromMinutes(Math.Clamp(minutes, 0, 240));
            due.AddRange(ChartEvents(c.AlarmMinImportance)
                .Where(e => e.Start - lead > previous && e.Start - lead <= now &&
                            _alarmedEvents.Add($"{e.Id}|{e.Start.ToUnixTimeSeconds()}|{minutes}"))
                .Select(e => (e, minutes)));
        }

        if (due.Count == 0)
        {
            return;
        }

        var nearest = due.Min(d => d.Minutes);
        var text = string.Join(", ", due.Where(d => d.Minutes == nearest).Select(d =>
            $"{d.Event.Title} {TimeZoneInfo.ConvertTime(d.Event.Start, UsMarketCalendar.Eastern).ToString("HH:mm", CultureInfo.InvariantCulture)} ET"));
        var message = nearest > 0 ? $"⏰ Za {nearest} min: {text}" : $"⏰ Teraz: {text}";
        if (!AlertSoundPlayer.Play(c.AlarmSound))
        {
            message += $"   (nie znaleziono pliku dźwięku {AlertSoundPlayer.Describe(c.AlarmSound)} – zagrał dźwięk systemowy)";
        }

        Hint(message);
    }

    // =====================================================================
    // Karta „Otwarcie”
    // =====================================================================

    /// <summary>Wydarzenia dnia handlowego profilu (od wagi z ustawień) i święto / krótka sesja następnego dnia.</summary>
    private IEnumerable<OpeningCardLine> CalendarOpeningLines(DateOnly tradingDate)
    {
        var c = _settings.Calendar;
        DateOnly EtDate(MarketEvent e) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern).DateTime);

        var today = _calendarEvents
            .Where(e => !e.Hidden && EtDate(e) == tradingDate && (e.Importance >= c.ChartMinImportance ||
                                                                 e.Category is MarketEventCategory.Holiday or MarketEventCategory.EarlyClose))
            .ToList();
        if (today.Count > 0)
        {
            var text = string.Join(", ", today.Select(e => e.AllDay
                ? $"{e.Title} {e.Stars}"
                : $"{TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern):HH:mm} {ShortTitle(e.Title)} {e.Stars}"));
            yield return new OpeningCardLine("Wydarzenia", text, "⚑", Frozen(ColorUtil.ToBrush(c.BandColor, 100, "#FF9800")));
        }

        // Następny dzień roboczy (pn–pt): święto albo sesja skrócona – ostrzeżenie.
        var next = tradingDate.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            next = next.AddDays(1);
        }

        var nextSpecial = _calendarEvents.FirstOrDefault(e => !e.Hidden && EtDate(e) == next &&
                                                              e.Category is MarketEventCategory.Holiday or MarketEventCategory.EarlyClose);
        if (nextSpecial is not null)
        {
            yield return new OpeningCardLine(next == tradingDate.AddDays(1) ? "Jutro" : next.ToString("dddd", Polish),
                nextSpecial.Title, IsDim: true);
        }
    }
}
