using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Calendar;
using MarketProfile.DataFeed.Calendar;
using MarketProfile.DataFeed.IB;

namespace MarketProfile.App.ViewModels;

/// <summary>Wiersz listy wydarzeń w zakładce „Kalendarz” (odliczanie odświeżane co sekundę).</summary>
public sealed class CalendarRow(MarketEvent e, string date, string timeEt, string timeLocal, string source) : ObservableObject
{
    private string _countdown = string.Empty;
    private bool _isPast;

    public MarketEvent Event { get; } = e;
    public string Date { get; } = date;
    public string TimeEt { get; } = timeEt;
    public string TimeLocal { get; } = timeLocal;
    public string Title => Event.Title;
    public string Category => Event.Category.DisplayName();
    public string Stars => Event.Stars;
    public string Source { get; } = source;
    public bool IsHidden => Event.Hidden;
    public bool IsHigh => Event.Importance >= 3;

    /// <summary>„za 2 d 4 h”, „za 12 min”, „3 h temu”.</summary>
    public string Countdown
    {
        get => _countdown;
        set => SetProperty(ref _countdown, value);
    }

    public bool IsPast
    {
        get => _isPast;
        set => SetProperty(ref _isPast, value);
    }
}

/// <summary>
/// Kalendarz wydarzeń rynku USA (zakładka „Kalendarz”): wydarzenia z bazy (<see cref="CalendarStore"/>), synchronizacja
/// źródeł w tle (reguły, FRED, ICS), filtry, własne terminy, ukrywanie i eksport do .ics. Czas „teraz” – w symulacji
/// czas symulacji, inaczej zegar.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks zakładki „Kalendarz”.</summary>
    public const int CalendarTab = 4;

    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private CalendarStore? _calendarStore;
    private IReadOnlyList<MarketEvent> _calendarEvents = [];
    private IReadOnlyList<CalendarSourceStatus> _calendarStatuses = [];
    private DispatcherTimer? _calendarTimer;
    private DateTime _nextCalendarSync = DateTime.MinValue;
    private bool _calendarSyncing;
    private int _calendarRangeIndex = 1;
    private int _calendarCategoryIndex;
    private int _calendarMinImportance = 1;
    private bool _calendarShowHidden;
    private string _nextCalendarEventText = string.Empty;
    private string _calendarStatusText = "Kalendarz: wczytywanie…";
    private CalendarRow? _selectedCalendarRow;

    /// <summary>Wiersze listy (po filtrach).</summary>
    public ObservableCollection<CalendarRow> CalendarRows { get; } = [];

    /// <summary>Zakresy listy: 0 dziś, 1 tydzień, 2 miesiąc, 3 wszystkie przyszłe, 4 ostatnie 30 dni.</summary>
    public IReadOnlyList<string> CalendarRanges { get; } = ["Dziś", "Tydzień", "Miesiąc", "Wszystkie przyszłe", "Minione (30 dni)"];

    /// <summary>Kategorie do filtra (0 = wszystkie).</summary>
    public IReadOnlyList<string> CalendarCategories { get; } =
        ["Wszystkie", .. Enum.GetValues<MarketEventCategory>().Select(c => c.DisplayName())];

    public IReadOnlyList<int> CalendarImportances { get; } = [1, 2, 3];

    public int CalendarRangeIndex
    {
        get => _calendarRangeIndex;
        set
        {
            if (SetProperty(ref _calendarRangeIndex, value))
            {
                RebuildCalendarRows();
            }
        }
    }

    public int CalendarCategoryIndex
    {
        get => _calendarCategoryIndex;
        set
        {
            if (SetProperty(ref _calendarCategoryIndex, value))
            {
                RebuildCalendarRows();
            }
        }
    }

    public int CalendarMinImportance
    {
        get => _calendarMinImportance;
        set
        {
            if (SetProperty(ref _calendarMinImportance, value))
            {
                RebuildCalendarRows();
            }
        }
    }

    public bool CalendarShowHidden
    {
        get => _calendarShowHidden;
        set
        {
            if (SetProperty(ref _calendarShowHidden, value))
            {
                RebuildCalendarRows();
            }
        }
    }

    /// <summary>Najbliższe wydarzenie z odliczaniem (pasek zakładki).</summary>
    public string NextCalendarEventText
    {
        get => _nextCalendarEventText;
        private set => SetProperty(ref _nextCalendarEventText, value);
    }

    /// <summary>Stan źródeł (ostatnia synchronizacja, liczby, błędy).</summary>
    public string CalendarStatusText
    {
        get => _calendarStatusText;
        private set => SetProperty(ref _calendarStatusText, value);
    }

    // =====================================================================
    // Edycja
    // =====================================================================

    private string _editTitle = string.Empty;
    private DateTime? _editDate;
    private string _editTime = "09:30";
    private bool _editAllDay;
    private int _editImportance = 2;
    private string _editNotes = string.Empty;
    private bool _editHidden;
    private bool _editIsUser = true;

    /// <summary>Wybrany wiersz – jego dane w panelu edycji.</summary>
    public CalendarRow? SelectedCalendarRow
    {
        get => _selectedCalendarRow;
        set
        {
            if (SetProperty(ref _selectedCalendarRow, value) && value is not null)
            {
                LoadEditor(value.Event);
            }
        }
    }

    public string EditTitle { get => _editTitle; set => SetProperty(ref _editTitle, value); }
    public DateTime? EditDate { get => _editDate; set => SetProperty(ref _editDate, value); }

    /// <summary>Godzina w ET, "HH:mm".</summary>
    public string EditTime { get => _editTime; set => SetProperty(ref _editTime, value); }

    public bool EditAllDay { get => _editAllDay; set => SetProperty(ref _editAllDay, value); }
    public int EditImportance { get => _editImportance; set => SetProperty(ref _editImportance, value); }
    public string EditNotes { get => _editNotes; set => SetProperty(ref _editNotes, value); }
    public bool EditHidden { get => _editHidden; set => SetProperty(ref _editHidden, value); }

    /// <summary>Edytowany jest własny termin (wszystkie pola) – wydarzenia ze źródeł: tylko notatka i ukrycie.</summary>
    public bool EditIsUser
    {
        get => _editIsUser;
        private set => SetProperty(ref _editIsUser, value);
    }

    /// <summary>Opis panelu edycji.</summary>
    public string EditHeader => _selectedCalendarRow is { } row
        ? row.Event.IsUser ? "Własny termin" : $"Wydarzenie ze źródła: {row.Source} – można dodać notatkę albo je ukryć"
        : "Nowy własny termin";

    public ICommand SyncCalendarCommand => _syncCalendarCommand ??= new AsyncRelayCommand(() => SyncCalendarAsync(manual: true));
    public ICommand NewCalendarEventCommand => _newCalendarEventCommand ??= new AsyncRelayCommand(() =>
    {
        SelectedCalendarRow = null;
        LoadEditor(null);
        return Task.CompletedTask;
    });
    public ICommand SaveCalendarEventCommand => _saveCalendarEventCommand ??= new AsyncRelayCommand(SaveCalendarEventAsync);
    public ICommand DeleteCalendarEventCommand => _deleteCalendarEventCommand ??= new AsyncRelayCommand(DeleteCalendarEventAsync);

    private ICommand? _syncCalendarCommand;
    private ICommand? _newCalendarEventCommand;
    private ICommand? _saveCalendarEventCommand;
    private ICommand? _deleteCalendarEventCommand;

    private void LoadEditor(MarketEvent? e)
    {
        var start = e is null ? CalendarNow : TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern);
        var eastern = TimeZoneInfo.ConvertTime(start, UsMarketCalendar.Eastern);
        EditTitle = e?.Title ?? string.Empty;
        EditDate = eastern.Date;
        EditTime = e is null ? "09:30" : eastern.ToString("HH:mm", CultureInfo.InvariantCulture);
        EditAllDay = e?.AllDay ?? false;
        EditImportance = e?.Importance ?? 2;
        EditNotes = e?.Notes ?? string.Empty;
        EditHidden = e?.Hidden ?? false;
        EditIsUser = e is null || e.IsUser;
        OnPropertyChanged(nameof(EditHeader));
    }

    private async Task SaveCalendarEventAsync()
    {
        var store = GetCalendarStore();
        if (_selectedCalendarRow is { Event.IsUser: false } source)
        {
            await Task.Run(() => store.SetUserFields(source.Event.Id, EditHidden, EditNotes.Trim()));
            Hint(EditHidden ? "Wydarzenie ukryte" : "Zapisano notatkę wydarzenia");
            await ReloadCalendarAsync();
            return;
        }

        if (string.IsNullOrWhiteSpace(EditTitle) || EditDate is not { } date)
        {
            Hint("Własny termin: podaj nazwę i datę");
            return;
        }

        if (!EditAllDay && !TimeOnly.TryParseExact(EditTime.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            Hint("Własny termin: godzinę podaj w formacie GG:MM (czas ET – Nowy Jork)");
            return;
        }

        var (hour, minute) = EditAllDay ? (0, 0) : CalendarSync.ParseTime(EditTime);
        var id = _selectedCalendarRow?.Event.Id ?? MarketEvent.MakeId(MarketEvent.UserSource, Guid.NewGuid().ToString("N"));
        var e = new MarketEvent(id, MarketEvent.UserSource, EditTitle.Trim(), MarketEventCategory.User, Math.Clamp(EditImportance, 1, 3),
            UsMarketCalendar.AtEastern(DateOnly.FromDateTime(date), hour, minute), AllDay: EditAllDay, Notes: EditNotes.Trim(),
            Hidden: EditHidden);
        await Task.Run(() => store.Save(e));
        Hint($"Zapisano termin „{e.Title}”");
        await ReloadCalendarAsync();
    }

    private async Task DeleteCalendarEventAsync()
    {
        if (_selectedCalendarRow is not { } row)
        {
            return;
        }

        var store = GetCalendarStore();
        if (row.Event.IsUser)
        {
            await Task.Run(() => store.Delete(row.Event.Id));
            Hint($"Usunięto termin „{row.Event.Title}”");
        }
        else
        {
            // Wydarzenie ze źródła wróciłoby przy synchronizacji – ukrywamy je.
            await Task.Run(() => store.SetUserFields(row.Event.Id, hidden: true, row.Event.Notes));
            Hint($"Ukryto „{row.Event.Title}” (wydarzenie ze źródła – usunięcie ukrywa je)");
        }

        SelectedCalendarRow = null;
        LoadEditor(null);
        await ReloadCalendarAsync();
    }

    /// <summary>Eksport wydarzeń z listy (po filtrach) do pliku .ics.</summary>
    public void ExportCalendar(string path)
    {
        var events = CalendarRows.Select(r => r.Event).ToList();
        File.WriteAllText(path, IcsCalendar.Export(events));
        Hint($"Wyeksportowano {events.Count} wydarzeń do {Path.GetFileName(path)}");
    }

    // =====================================================================
    // Wczytywanie i synchronizacja
    // =====================================================================

    private CalendarStore GetCalendarStore() => _calendarStore ??= new CalendarStore(GetStore().FilePath);

    private void InitializeCalendar()
    {
        _calendarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _calendarTimer.Tick += (_, _) => OnCalendarTimer();
        _calendarTimer.Start();
        RunSafely(ReloadCalendarAsync(), "Kalendarz");
    }

    /// <summary>„Teraz” kalendarza: w symulacji czas symulacji (albo koniec podglądu), inaczej zegar.</summary>
    private DateTimeOffset CalendarNow =>
        IsSimulationMode
            ? SimFeed?.CurrentTime ?? _viewCutoff ?? _previewEnd ?? DateTimeOffset.UtcNow
            : DateTimeOffset.UtcNow;

    private void OnCalendarTimer()
    {
        if (DateTime.UtcNow >= _nextCalendarSync && !_calendarSyncing)
        {
            _nextCalendarSync = DateTime.UtcNow.AddHours(Math.Clamp(_settings.Calendar.SyncHours, 1, 168));
            RunSafely(SyncCalendarAsync(manual: false), "Kalendarz");
        }

        if (IsTabShown(CalendarTab))
        {
            UpdateCalendarCountdowns();
        }

        OnCalendarChartTimer(); // pas na wykresie TPO i alarm przed wydarzeniem
    }

    /// <summary>Synchronizuje źródła i wczytuje kalendarz od nowa.</summary>
    private async Task SyncCalendarAsync(bool manual)
    {
        if (_calendarSyncing)
        {
            return;
        }

        _calendarSyncing = true;
        CalendarStatusText = "Synchronizacja kalendarza…";
        try
        {
            _calendarStatuses = await CalendarSync.SyncAllAsync(_settings.Calendar, GetCalendarStore(), WshEarningsSource());
            if (manual)
            {
                var errors = _calendarStatuses.Count(s => s.Error is not null);
                Hint(errors == 0 ? "Kalendarz zsynchronizowany" : $"Kalendarz zsynchronizowany – błędy źródeł: {errors} (szczegóły na pasku zakładki)");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Kalendarz", "synchronizacja nie powiodła się", ex);
            _calendarStatuses = [new CalendarSourceStatus("Synchronizacja", 0, ex.Message, DateTimeOffset.UtcNow)];
        }
        finally
        {
            _calendarSyncing = false;
        }

        await ReloadCalendarAsync();
    }

    /// <summary>Osobny Client ID połączenia po wyniki spółek (WSH) – nie koliduje z pozostałymi połączeniami aplikacji.</summary>
    private const int WshClientIdOffset = 20;

    /// <summary>Pobieranie wyników spółek z IB (Wall Street Horizon) – tylko gdy źródłem danych jest TWS.</summary>
    private Func<DateOnly, DateOnly, CancellationToken, Task<WshEarningsResult>>? WshEarningsSource()
    {
        if (_settings.LiveSource != MarketProfile.App.Settings.LiveSourceKind.InteractiveBrokers)
        {
            return null;
        }

        var settings = _settings;
        return async (from, to, token) =>
        {
            try
            {
                IbFeeds.Prepare(settings);
                var connection = settings.ToIbSettings();
                return await IbFeeds.GetWshEarningsAsync(connection with { ClientId = connection.ClientId + WshClientIdOffset },
                    settings.Calendar.EarningsSymbols, from, to, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new WshEarningsResult([], [$"TWS niedostępny ({ex.Message})"]);
            }
        };
    }

    /// <summary>Wczytuje wydarzenia z bazy (okno synchronizacji) i przebudowuje listę.</summary>
    private async Task ReloadCalendarAsync()
    {
        var store = GetCalendarStore();
        var settings = _settings.Calendar;
        var now = DateTimeOffset.UtcNow;
        var from = now.AddDays(-Math.Clamp(settings.DaysBack, 1, 3650) - 1);
        var to = now.AddDays(Math.Clamp(settings.DaysAhead, 1, 730) + 1);
        _calendarEvents = await Task.Run(() => store.Read(from, to));
        RebuildCalendarRows();
        UpdateCalendarStatusText();
        OnCalendarEventsChanged();
    }

    private void UpdateCalendarStatusText()
    {
        if (_calendarStatuses.Count == 0)
        {
            CalendarStatusText = $"Wydarzeń w kalendarzu: {_calendarEvents.Count}";
            return;
        }

        var at = TimeZoneInfo.ConvertTime(_calendarStatuses[0].At, TimeZoneInfo.Local);
        var errors = _calendarStatuses.Where(s => s.Error is not null).Select(s => s.ToString()).ToList();
        CalendarStatusText = $"Synchronizacja {at:HH:mm} · wydarzeń: {_calendarEvents.Count}" +
                             (errors.Count == 0 ? " · wszystkie źródła OK" : " · " + string.Join(" · ", errors));
    }

    // =====================================================================
    // Lista
    // =====================================================================

    private void RebuildCalendarRows()
    {
        var now = CalendarNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, UsMarketCalendar.Eastern).DateTime);
        DateTimeOffset from = UsMarketCalendar.AtEastern(today, 0, 0), to;
        switch (_calendarRangeIndex)
        {
            case 0: to = UsMarketCalendar.AtEastern(today.AddDays(1), 0, 0); break;
            case 1: to = UsMarketCalendar.AtEastern(today.AddDays(7), 0, 0); break;
            case 2: to = UsMarketCalendar.AtEastern(today.AddMonths(1), 0, 0); break;
            case 4: from = now.AddDays(-30); to = now; break;
            default: to = DateTimeOffset.MaxValue; break;
        }

        MarketEventCategory? category = _calendarCategoryIndex > 0 ? (MarketEventCategory)(_calendarCategoryIndex - 1) : null;
        var selectedId = _selectedCalendarRow?.Event.Id;
        var rows = _calendarEvents
            .Where(e => e.Start >= from && e.Start < to)
            .Where(e => category is null || e.Category == category)
            .Where(e => e.Importance >= _calendarMinImportance)
            .Where(e => _calendarShowHidden || !e.Hidden)
            .Select(ToRow);
        if (_calendarRangeIndex == 4)
        {
            rows = rows.Reverse(); // minione – od najnowszego
        }

        CalendarRows.Clear();
        foreach (var row in rows)
        {
            CalendarRows.Add(row);
        }

        UpdateCalendarCountdowns();
        _selectedCalendarRow = CalendarRows.FirstOrDefault(r => r.Event.Id == selectedId);
        OnPropertyChanged(nameof(SelectedCalendarRow));
    }

    private CalendarRow ToRow(MarketEvent e)
    {
        var eastern = TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern);
        var local = TimeZoneInfo.ConvertTime(e.Start, TimeZoneInfo.Local);
        return new CalendarRow(e,
            eastern.ToString("ddd dd.MM.yyyy", Polish),
            e.AllDay ? "cały dzień" : eastern.ToString("HH:mm", CultureInfo.InvariantCulture) + " ET",
            e.AllDay ? string.Empty : local.ToString("HH:mm", CultureInfo.InvariantCulture),
            CalendarSync.SourceDisplayName(e.Source, _settings.Calendar));
    }

    private void UpdateCalendarCountdowns()
    {
        var now = CalendarNow;
        foreach (var row in CalendarRows)
        {
            row.Countdown = Countdown(row.Event.Start - now);
            row.IsPast = row.Event.Start < now;
        }

        var next = _calendarEvents.FirstOrDefault(e => !e.Hidden && e.Start > now && !e.AllDay &&
                                                       e.Importance >= _settings.Calendar.ChartMinImportance);
        NextCalendarEventText = next is null
            ? "Brak nadchodzących wydarzeń w kalendarzu"
            : $"Najbliższe: {next.Title} {next.Stars} – " +
              $"{TimeZoneInfo.ConvertTime(next.Start, UsMarketCalendar.Eastern).ToString("ddd dd.MM HH:mm", Polish)} ET " +
              $"({Countdown(next.Start - now)})";
    }

    /// <summary>„za 2 d 4 h”, „za 12 min”, „teraz”, „3 h temu”.</summary>
    public static string Countdown(TimeSpan span)
    {
        var future = span >= TimeSpan.Zero;
        var a = future ? span : -span;
        var text = a.TotalMinutes < 1 ? null
            : a.TotalHours < 1 ? $"{(int)a.TotalMinutes} min"
            : a.TotalDays < 1 ? $"{(int)a.TotalHours} h {a.Minutes} min"
            : $"{(int)a.TotalDays} d {a.Hours} h";
        return text is null ? "teraz" : future ? $"za {text}" : $"{text} temu";
    }

    /// <summary>Wydarzenia się zmieniły – odświeżenie pasa na wykresie i karty „Otwarcie” (etap 2).</summary>
    partial void OnCalendarEventsChanged();
}
