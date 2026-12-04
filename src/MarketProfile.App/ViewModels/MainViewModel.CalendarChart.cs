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
                UpdateCandleEventMarkers();
            }
        }
    }

    /// <summary>Przycisk „⚑ Wydarzenia” na paskach wykresów świecowych (D/W/M i SPX 30 min).</summary>
    public bool ShowCalendarOnCandles
    {
        get => _settings.Calendar.ShowOnCandleChart;
        set
        {
            if (value != _settings.Calendar.ShowOnCandleChart)
            {
                _settings = _settings with { Calendar = _settings.Calendar with { ShowOnCandleChart = value } };
                SettingsStore.Save(_settings);
                OnPropertyChanged();
                UpdateCandleEventMarkers();
            }
        }
    }

    partial void OnCalendarEventsChanged()
    {
        UpdateFilterSources();
        UpdateEventBands();
        UpdateCandleEventMarkers();
        UpdateOpeningCard(_profileStats); // wydarzenia dnia w karcie „Otwarcie”
    }

    /// <summary>Co sekundę (zegar kalendarza): pasy na wykresie i alarm.</summary>
    private void OnCalendarChartTimer()
    {
        UpdateLoopSound();
        UpdatePriceAlertLoops();
        UpdateEventBands();
        CheckCalendarAlarm();
        UpdateAlarmIndicator();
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
        UpdateAlarmIndicator();
        Hint(muted.Count == 0 ? "Brak sygnału do wyciszenia" : $"🔕 Wyciszono sygnał: {string.Join(", ", muted.Select(e => ShortTitle(e.Title)))}");
    }

    /// <summary>Dzwonek w rogu okna, drugie kliknięcie: przywraca dźwięk wyciszonych aktywnych (migających) wydarzeń.</summary>
    public void UnmuteEventSound()
    {
        var now = CalendarNow;
        var restored = ChartEvents(_settings.Calendar.AlarmMinImportance)
            .Where(e => IsBlinking(e, now) && _mutedLoopEvents.Remove(LoopKey(e)))
            .ToList();

        UpdateLoopSound();
        UpdateEventBands();
        UpdateAlarmIndicator();
        Hint(restored.Count == 0 ? "Brak wyciszonego sygnału" : $"🔔 Przywrócono sygnał: {string.Join(", ", restored.Select(e => ShortTitle(e.Title)))}");
    }

    /// <summary>
    /// Czy wydarzenie jest na wykresach: wybór użytkownika z zakładki Kalendarz (pole „Na wykresie”), a bez wyboru –
    /// waga od progu z ustawień. Ukryte – nigdy.
    /// </summary>
    private bool IsOnChart(MarketEvent e) => !e.Hidden && (e.OnChart ?? e.Importance >= _settings.Calendar.ChartMinImportance);

    /// <summary>Wydarzenia z godziną na wykresie TPO (pasy; alarm – od podanej wagi). Całodniowe – etykiety dnia.</summary>
    private IEnumerable<MarketEvent> ChartEvents(int minImportance = 0) =>
        _calendarEvents.Where(e => !e.AllDay && IsOnChart(e) && TpoEventFilter.Accepts(e) && e.Importance >= minImportance);

    // =====================================================================
    // Filtry wydarzeń poszczególnych wykresów (przycisk „▾ Filtr”)
    // =====================================================================

    private ChartEventFilterViewModel? _tpoEventFilter, _candleEventFilter, _broadEventFilter;

    /// <summary>Filtr wydarzeń wykresu TPO (pasy, etykiety dnia, miganie i alarm).</summary>
    public ChartEventFilterViewModel TpoEventFilter => _tpoEventFilter ??= new("wykres TPO", _settings.Calendar.TpoFilter,
        f => SaveChartFilter(c => c with { TpoFilter = f }));

    /// <summary>Filtr wydarzeń wykresu świecowego D/W/M.</summary>
    public ChartEventFilterViewModel CandleEventFilter => _candleEventFilter ??= new("wykres D/W/M", _settings.Calendar.CandleFilter,
        f => SaveChartFilter(c => c with { CandleFilter = f }));

    /// <summary>Filtr wydarzeń wykresu SPX 30 min.</summary>
    public ChartEventFilterViewModel BroadEventFilter => _broadEventFilter ??= new("SPX 30 min", _settings.Calendar.BroadFilter,
        f => SaveChartFilter(c => c with { BroadFilter = f }));

    private void SaveChartFilter(Func<CalendarSettings, CalendarSettings> update)
    {
        _settings = _settings with { Calendar = update(_settings.Calendar) };
        SettingsStore.Save(_settings);
        UpdateEventBands();
        UpdateCandleEventMarkers();
    }

    /// <summary>Listy źródeł w filtrach – po wczytaniu kalendarza.</summary>
    private void UpdateFilterSources()
    {
        var groups = _calendarEvents.Select(e => CalendarSync.SourceGroup(e.Source)).Distinct().ToList();
        foreach (var filter in new[] { TpoEventFilter, CandleEventFilter, BroadEventFilter })
        {
            filter.UpdateSources(groups, _settings.Calendar);
        }
    }

    private void UpdateEventBands()
    {
        var c = _settings.Calendar;
        if (!c.ShowOnChart || _calendarEvents.Count == 0)
        {
            SetEventBands(EventBandOverlay.Empty);
            return;
        }

        var now = CalendarNow;
        var dayLabels = DayEventLabels(now);
        var profileSettings = _builder?.Settings ?? _settings.ToProfileSettings();
        var zone = profileSettings.TimeZone;
        var before = TimeSpan.FromMinutes(Math.Clamp(c.ShowMinutesBefore, 1, 1440));
        var after = TimeSpan.FromMinutes(Math.Clamp(c.ShowMinutesAfter, 0, 240));
        var upcoming = new List<EventBand>();
        var past = new List<EventBand>();
        foreach (var e in ChartEvents())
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

        if (upcoming.Count == 0 && past.Count == 0 && dayLabels.Count == 0)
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
            _eventSoundLooping,
            dayLabels,
            // Szczególnie ważne (★★★★) – te same krycia, własny kolor.
            new SpecialEventBrushes(
                Frozen(ColorUtil.ToBrush(c.SpecialColor, Math.Clamp(c.BandOpacity, 5, 100), "#FF4081")),
                Frozen(ColorUtil.ToBrush(c.SpecialColor, Math.Clamp(c.PastBandOpacity, 0, 100), "#FF4081")),
                Frozen(ColorUtil.ToBrush(c.SpecialColor, Math.Clamp((int)(c.BandOpacity * 2.5), 30, 85), "#FF4081")),
                Frozen(ColorUtil.ToBrush(c.SpecialColor, 100, "#FF4081")))));
    }

    /// <summary>Ile dni naprzód pokazywać etykiety wydarzeń całodniowych (profil przyszłego dnia jeszcze nie istnieje).</summary>
    private const int DayLabelDaysAhead = 7;

    /// <summary>Wydarzenia całodniowe (od wagi z ustawień) – etykiety pod nagłówkiem profilu ich dnia handlowego (ET).</summary>
    private List<DayEventLabel> DayEventLabels(DateTimeOffset now) =>
        _calendarEvents
            .Where(e => e.AllDay && IsOnChart(e) && TpoEventFilter.Accepts(e) &&
                        e.Start >= now.AddDays(-PastBandDays) && e.Start <= now.AddDays(DayLabelDaysAhead))
            .Select(e => new DayEventLabel(EasternDate(e.Start), ShortTitle(e.Title), e.Importance))
            .ToList();

    private static DateOnly EasternDate(DateTimeOffset time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, UsMarketCalendar.Eastern).DateTime);

    // =====================================================================
    // Wykresy świecowe
    // =====================================================================

    private IReadOnlyList<CandleEventMarker> _candleEventMarkers = [];
    private IReadOnlyList<CandleEventMarker> _broadEventMarkers = [];
    private Brush _candleMarkerBrush = Brushes.Orange;
    private Brush _calendarSpecialBrush = Brushes.HotPink;

    /// <summary>Wydarzenia na wykresie świecowym D/W/M (filtr <see cref="CandleEventFilter"/>), puste – wyłączone.</summary>
    public IReadOnlyList<CandleEventMarker> CandleEventMarkers
    {
        get => _candleEventMarkers;
        private set => SetProperty(ref _candleEventMarkers, value);
    }

    /// <summary>Wydarzenia na wykresie SPX 30 min (filtr <see cref="BroadEventFilter"/>), puste – wyłączone.</summary>
    public IReadOnlyList<CandleEventMarker> BroadEventMarkers
    {
        get => _broadEventMarkers;
        private set => SetProperty(ref _broadEventMarkers, value);
    }

    /// <summary>Kolor znaczników wydarzeń na wykresach świecowych (kolor pasa z ustawień kalendarza).</summary>
    /// <summary>Kolor wydarzeń szczególnie ważnych (★★★★) – wykresy świecowe i lista kalendarza.</summary>
    public Brush CalendarSpecialBrush
    {
        get => _calendarSpecialBrush;
        private set => SetProperty(ref _calendarSpecialBrush, value);
    }

    public Brush CandleMarkerBrush
    {
        get => _candleMarkerBrush;
        private set => SetProperty(ref _candleMarkerBrush, value);
    }

    /// <summary>Przebudowa znaczników świec – po wczytaniu kalendarza i zmianie ustawień / filtrów (nie co sekundę).</summary>
    private void UpdateCandleEventMarkers()
    {
        var c = _settings.Calendar;
        List<CandleEventMarker> Markers(ChartEventFilterViewModel filter) => !c.ShowOnCandleChart
            ? []
            : _calendarEvents
                .Where(e => IsOnChart(e) && filter.Accepts(e))
                .Select(e => new CandleEventMarker(e.Start, EasternDate(e.Start), e.AllDay,
                    e.AllDay ? ShortTitle(e.Title) : $"{ShortTitle(e.Title)} {TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern):HH:mm} ET",
                    e.Importance))
                .ToList();

        var candle = Markers(CandleEventFilter);
        if (!candle.SequenceEqual(_candleEventMarkers))
        {
            CandleEventMarkers = candle;
        }

        var broad = Markers(BroadEventFilter);
        if (!broad.SequenceEqual(_broadEventMarkers))
        {
            BroadEventMarkers = broad;
        }

        var brush = Frozen(ColorUtil.ToBrush(c.BandColor, 100, "#FF9800"));
        if (brush.ToString() != _candleMarkerBrush.ToString())
        {
            CandleMarkerBrush = brush;
        }

        var special = Frozen(ColorUtil.ToBrush(c.SpecialColor, 100, "#FF4081"));
        if (special.ToString() != _calendarSpecialBrush.ToString())
        {
            CalendarSpecialBrush = special;
        }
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
                            !_mutedLoopEvents.Contains(LoopKey(e)) && // wyciszone dzwonkiem / z menu wykresu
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
            .Where(e => !e.Hidden && EtDate(e) == tradingDate && (IsOnChart(e) ||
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
