using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Słabe poziomy cenowe (WEAK_HIGH / WEAK_LOW / WEAK_PROFILE) – tylko sesja kasowa:
///   - wykrywanie: automatycznie po zakończeniu sesji (przełącznik w menu „Wyświetlanie”), „Analiza wstecz”
///     dla wczytanych profili albo z menu profilu (linia HIGH / LOW dostaje wtedy opis WEAK_…);
///   - obowiązujące poziomy są w bazie (tabela weak_levels: cena, czas zdarzenia); gdy późniejsza cena przejdzie
///     za poziom o próg instrumentu, poziom jest usuwany z bazy (i – opcjonalnie – jego linia z wykresu).
/// Symulacja ma własną bazę poziomów (<see cref="WeakLevelStore.SimulationPath"/>) i własne rysunki – analiza
/// w symulacji nie zmienia niczego w sesji na żywo. Poziomy, które w symulacji powstały „później” niż bieżący
/// czas symulacji (po jej cofnięciu), są ukryte, dopóki symulacja do nich nie dojdzie.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Obowiązujące słabe poziomy bieżącego instrumentu (z bazy bieżącego trybu i nowo wykryte).</summary>
    private List<WeakLevel> _weakLevels = [];

    /// <summary>Poziomy już obsłużone przez wykrywanie automatyczne (usunięta ręcznie linia nie wraca).</summary>
    private readonly HashSet<(WeakLevelKind, LevelSide, DateOnly)> _weakHandled = [];

    private bool _weakLoaded;
    private bool _weakLoadedInSimulation;
    private IReadOnlyList<ProfileSnapshot>? _weakCheckedSnapshots;
    private DateTime _weakNextCheck;

    /// <summary>Koniec danych na wykresie (czas giełdy) – poziomy powstałe później są ukryte (cofnięta symulacja).</summary>
    private DateTime _weakHorizon = DateTime.MaxValue;

    private WeakLevelStore? _liveWeakStore;
    private WeakLevelStore? _simWeakStore;

    /// <summary>Baza poziomów bieżącego trybu: sesja na żywo albo osobna baza symulacji.</summary>
    private WeakLevelStore WeakStore => IsSimulationMode
        ? _simWeakStore ??= new WeakLevelStore(WeakLevelStore.SimulationPath)
        : _liveWeakStore ??= new WeakLevelStore(WeakLevelStore.LivePath);

    private IReadOnlySet<Guid> _storedLevelLines = new HashSet<Guid>();
    private IReadOnlySet<Guid> _hiddenLevelLines = new HashSet<Guid>();

    /// <summary>Linie poziomów zapamiętanych w bazie (opis i cena jak obowiązujący poziom) – rysowane wyróżnione.</summary>
    public IReadOnlySet<Guid> StoredLevelLines
    {
        get => _storedLevelLines;
        private set => SetProperty(ref _storedLevelLines, value);
    }

    /// <summary>Linie poziomów, które w symulacji jeszcze „nie wystąpiły” (po cofnięciu czasu) – niewidoczne.</summary>
    public IReadOnlySet<Guid> HiddenLevelLines
    {
        get => _hiddenLevelLines;
        private set => SetProperty(ref _hiddenLevelLines, value);
    }

    /// <summary>Czy poziom już wystąpił wg danych na wykresie.</summary>
    private bool IsWeakLevelVisible(WeakLevel level) => level.OccurredAt < _weakHorizon;

    /// <summary>Odświeża <see cref="StoredLevelLines"/> i <see cref="HiddenLevelLines"/> po zmianie linii albo poziomów.</summary>
    private void RefreshStoredLevelLines()
    {
        var stored = new HashSet<Guid>();
        var hidden = new HashSet<Guid>();
        DateOnly? today = HistoryUntil is { } until && until > DateTimeOffset.MinValue ? _settings.Instrument.TradingDateOf(until) : null;
        foreach (var line in Lines)
        {
            if (_weakLevels.FirstOrDefault(l => l.Label == line.Label && l.Price == line.Price) is { } level)
            {
                (IsWeakLevelVisible(level) ? stored : hidden).Add(line.Id);
            }
            else if (today is { } date && CrossedLines.ParseLabel(line.Label) is { } label && label.Date > date)
            {
                hidden.Add(line.Id); // linia z późniejszego dnia, np. przesunięta ręcznie – ceną nie pasuje już do poziomu z bazy
            }
        }

        if (!stored.SetEquals(_storedLevelLines))
        {
            StoredLevelLines = stored;
        }

        if (!hidden.SetEquals(_hiddenLevelLines))
        {
            HiddenLevelLines = hidden;
        }
    }

    // --- Menu „Wyświetlanie” ---

    /// <summary>Automatyczne wykrywanie słabych poziomów po zakończeniu sesji kasowej (domyślnie wyłączone).</summary>
    public bool WeakLevelsAutoDetect
    {
        get => _settings.WeakLevels.AutoDetect;
        set => SaveWeakLevelsSettings(_settings.WeakLevels with { AutoDetect = value });
    }

    /// <summary>Usuwanie z wykresu linii poziomów, które zostały przecięte.</summary>
    public bool WeakLevelsAutoRemoveLines
    {
        get => _settings.WeakLevels.AutoRemoveLines;
        set => SaveWeakLevelsSettings(_settings.WeakLevels with { AutoRemoveLines = value });
    }

    private void SaveWeakLevelsSettings(WeakLevelsSettings weak)
    {
        if (weak == _settings.WeakLevels)
        {
            return;
        }

        _settings = _settings with { WeakLevels = weak };
        SettingsStore.Save(_settings);
        OnPropertyChanged(nameof(WeakLevelsAutoDetect));
        OnPropertyChanged(nameof(WeakLevelsAutoRemoveLines));
        _weakCheckedSnapshots = null; // od razu sprawdź z nowymi ustawieniami
    }

    private WeakLevelRules WeakRules => WeakLevelRules.For(_settings.Instrument);

    /// <summary>Opis bazy w komunikatach.</summary>
    private string WeakStoreName => IsSimulationMode ? "baza symulacji" : "baza sesji na żywo";

    /// <summary>Zmiana instrumentu lub trybu – poziomy wczytamy od nowa.</summary>
    private void ResetWeakLevels()
    {
        _weakLevels = [];
        _weakHandled.Clear();
        _weakLoaded = false;
        _weakCheckedSnapshots = null;
        _weakHorizon = DateTime.MaxValue;
        RefreshStoredLevelLines();
    }

    private void EnsureWeakLevelsLoaded()
    {
        // Wejście w symulację / wyjście z niej – inny zestaw poziomów (inna baza).
        if (_weakLoaded && _weakLoadedInSimulation == IsSimulationMode)
        {
            return;
        }

        ResetWeakLevels();
        _weakLoaded = true;
        _weakLoadedInSimulation = IsSimulationMode;
        try
        {
            _weakLevels = [.. WeakStore.Read(_settings.InstrumentSymbol)];
            _weakHandled.UnionWith(_weakLevels.Select(l => l.Key));
            RefreshStoredLevelLines();
        }
        catch (Exception ex)
        {
            AppLog.Error("Słabe poziomy", $"Nie udało się odczytać słabych poziomów ({WeakStoreName}).", ex);
        }
    }

    /// <summary>
    /// Profile sesji w kolejności czasu – części rozbitego profilu złączone w jedną sesję. Na podstawie tego,
    /// co pokazuje wykres (w symulacji – tylko do bieżącego czasu symulacji).
    /// </summary>
    private List<ProfileSnapshot> SessionSnapshots()
    {
        var result = new List<ProfileSnapshot>();
        foreach (var group in _snapshots.GroupBy(s => (s.SessionStart, s.Session.Name)))
        {
            var parts = group.ToList();
            if (parts.Count == 1)
            {
                result.Add(parts[0]);
                continue;
            }

            var nonEmpty = parts.Where(p => !p.IsEmpty).ToList();
            result.Add(parts[0] with
            {
                High = nonEmpty.Count > 0 ? nonEmpty.Max(p => p.High) : parts[0].High,
                Low = nonEmpty.Count > 0 ? nonEmpty.Min(p => p.Low) : parts[0].Low,
                Periods = [.. parts.SelectMany(p => p.Periods).OrderBy(p => p.Index)],
                Levels = [.. parts.SelectMany(p => p.Levels)], // tylko do IsEmpty – wiersze się powtarzają
            });
        }

        return result;
    }

    /// <summary>Koniec danych na wykresie: koniec ostatniego okresu TPO ostatniego profilu.</summary>
    private static DateTime DataHorizon(IReadOnlyList<ProfileSnapshot> profiles)
    {
        if (profiles.Count == 0)
        {
            return DateTime.MaxValue;
        }

        var last = profiles[^1];
        return last.Periods.Count > 0 ? last.Periods.Max(p => p.End) : last.SessionStart;
    }

    /// <summary>Zegar odświeżania: unieważnianie przeciętych poziomów i wykrywanie automatyczne (najwyżej raz na sekundę).</summary>
    private void UpdateWeakLevels()
    {
        if (_builder is null || _snapshots.Count == 0 || _simNavigating ||
            ReferenceEquals(_snapshots, _weakCheckedSnapshots) || DateTime.UtcNow < _weakNextCheck)
        {
            return;
        }

        _weakCheckedSnapshots = _snapshots;
        _weakNextCheck = DateTime.UtcNow.AddSeconds(1);
        EnsureWeakLevelsLoaded();

        var profiles = SessionSnapshots();
        UpdateWeakHorizon(profiles);
        var rules = WeakRules;
        RemoveCrossedWeakLevels(profiles, rules);

        if (_settings.WeakLevels.AutoDetect)
        {
            var detected = WeakLevelDetector.Detect(profiles, rules);
            var fresh = detected
                .Where(l => !_weakHandled.Contains(l.Key) && !WeakLevelDetector.IsCrossedLater(l, profiles, rules.CrossRows))
                .ToList();
            _weakHandled.UnionWith(detected.Select(l => l.Key));
            if (fresh.Count > 0)
            {
                StoreWeakLevels(fresh);
                var (lines, _) = WithWeakLines(fresh);
                if (!ReferenceEquals(lines, Lines))
                {
                    Lines = lines; // działanie programu – nie trafia do cofania (Ctrl+Z)
                    SaveDrawings();
                }
            }
        }
    }

    /// <summary>Nowy koniec danych (symulacja idzie dalej albo została cofnięta) – odśwież widoczność poziomów.</summary>
    private void UpdateWeakHorizon(IReadOnlyList<ProfileSnapshot> profiles)
    {
        var horizon = DataHorizon(profiles);
        if (horizon != _weakHorizon)
        {
            _weakHorizon = horizon;
            RefreshStoredLevelLines();
        }
    }

    /// <summary>Poziomy przecięte przez późniejszą cenę: usunięcie z listy i z bazy, opcjonalnie także ich linii.</summary>
    private void RemoveCrossedWeakLevels(IReadOnlyList<ProfileSnapshot> profiles, WeakLevelRules rules)
    {
        // Poziom „z przyszłości” (cofnięta symulacja) nie ma późniejszych profili – IsCrossedLater zwraca wtedy false.
        var crossed = _weakLevels.Where(l => WeakLevelDetector.IsCrossedLater(l, profiles, rules.CrossRows)).ToList();
        if (crossed.Count == 0)
        {
            return;
        }

        _weakLevels = [.. _weakLevels.Except(crossed)];
        RefreshStoredLevelLines();
        try
        {
            var store = WeakStore;
            foreach (var level in crossed)
            {
                store.Delete(_settings.InstrumentSymbol, level);
                AppLog.Info("Słabe poziomy", $"{_settings.InstrumentSymbol}: {level.Label} {level.Price} przecięty – usunięty ({WeakStoreName}).");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Słabe poziomy", $"Nie udało się usunąć przeciętego poziomu ({WeakStoreName}).", ex);
        }

        if (_settings.WeakLevels.AutoRemoveLines)
        {
            var keep = Lines.Where(line => !crossed.Any(l => l.Label == line.Label && l.Price == line.Price)).ToList();
            if (keep.Count != Lines.Count)
            {
                Lines = keep;
                SaveDrawings();
            }
        }
    }

    /// <summary>Dopisuje (albo aktualizuje) poziomy na liście obowiązujących i w bazie bieżącego trybu.</summary>
    private void StoreWeakLevels(IReadOnlyCollection<WeakLevel> levels)
    {
        var keys = levels.Select(l => l.Key).ToHashSet();
        _weakLevels = [.. _weakLevels.Where(l => !keys.Contains(l.Key)), .. levels];
        _weakHandled.UnionWith(keys);
        RefreshStoredLevelLines();
        try
        {
            var store = WeakStore;
            foreach (var level in levels)
            {
                store.Save(_settings.InstrumentSymbol, level);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Słabe poziomy", $"Nie udało się zapisać słabych poziomów ({WeakStoreName}).", ex);
        }
    }

    /// <summary>
    /// Linie wykresu uzupełnione o słabe poziomy, których jeszcze na nim nie ma, i liczba dodanych; linia HIGH / LOW
    /// na tej samej cenie dostaje tylko opis WEAK_… (bez zmian – ta sama lista).
    /// </summary>
    private (IReadOnlyList<PriceLine> Lines, int Added) WithWeakLines(IEnumerable<WeakLevel> levels)
    {
        var style = _settings.ProfileLevelLines;
        return ProfileLineMerge.AddWeak(Lines, levels.Select(l => new PriceLine
            {
                Price = l.Price,
                Color = style.Color,
                Thickness = style.Thickness,
                Style = LineStyle.Solid,
                Label = l.Label,
                LabelPosition = WeakLevel.LabelSide(l.Label),
                SourceStart = _snapshots.FirstOrDefault(s => s.TradingDate == l.TradingDate && SessionNames.IsDay(s.Session.Name))?.SessionStart,
            }));
    }

    /// <summary>
    /// „Analiza wstecz”: słabe poziomy wszystkich wczytanych sesji kasowych – nieprzecięte trafiają do bazy bieżącego
    /// trybu, a dla wszystkich obowiązujących poziomów (także zapisanych wcześniej) rysujemy brakujące linie.
    /// </summary>
    public string AnalyzeWeakLevelsBack()
    {
        if (_builder is null || _snapshots.Count == 0)
        {
            return "Brak profili do analizy – poczekaj na wczytanie danych.";
        }

        EnsureWeakLevelsLoaded();
        var profiles = SessionSnapshots();
        UpdateWeakHorizon(profiles);
        var rules = WeakRules;
        RemoveCrossedWeakLevels(profiles, rules);

        var detected = WeakLevelDetector.Detect(profiles, rules);
        var active = detected.Where(l => !WeakLevelDetector.IsCrossedLater(l, profiles, rules.CrossRows)).ToList();
        _weakHandled.UnionWith(detected.Select(l => l.Key));
        StoreWeakLevels(active);

        var (lines, added) = WithWeakLines(_weakLevels.Where(IsWeakLevelVisible).OrderBy(l => l.TradingDate));
        if (!ReferenceEquals(lines, Lines))
        {
            ChangeLines(lines); // polecenie użytkownika – można cofnąć (Ctrl+Z)
        }

        var days = profiles.Take(profiles.Count - 1).Count(p => SessionNames.IsDay(p.Session.Name) && !p.IsEmpty);
        return $"Przeanalizowano zakończone sesje kasowe: {days}.\n" +
               $"Wykryte słabe poziomy: {detected.Count}, z tego nadal obowiązujące: {active.Count}.\n" +
               $"Obowiązujące poziomy {_settings.InstrumentSymbol} ({WeakStoreName}): {_weakLevels.Count}.\n" +
               $"Dodane linie: {added}.";
    }

    /// <summary>
    /// Symulacja: dopisuje do niej linie i słabe poziomy sesji na żywo (bieżący instrument). To, co już jest
    /// w symulacji, zostaje; nic nie jest dublowane. Sesja na żywo się nie zmienia. Linie można cofnąć (Ctrl+Z).
    /// </summary>
    public string CopyLiveLevelsToSimulation()
    {
        if (!IsSimulationMode)
        {
            return "Kopiowanie działa w trybie symulacji.";
        }

        var symbol = _settings.InstrumentSymbol;
        var liveLines = DrawingsStore.Load(simulation: false).GetValueOrDefault(symbol)?.Lines ?? [];
        var newLines = liveLines
            .Where(live => !Lines.Any(l => l.Id == live.Id ||
                                           !string.IsNullOrEmpty(live.Label) && l.Label == live.Label && l.Price == live.Price))
            .ToList();
        if (newLines.Count > 0)
        {
            ChangeLines([.. Lines, .. newLines]);
        }

        EnsureWeakLevelsLoaded();
        IReadOnlyList<WeakLevel> liveLevels;
        try
        {
            liveLevels = (_liveWeakStore ??= new WeakLevelStore(WeakLevelStore.LivePath)).Read(symbol);
        }
        catch (Exception ex)
        {
            AppLog.Error("Słabe poziomy", "Nie udało się odczytać poziomów sesji na żywo.", ex);
            return $"Skopiowane linie: {newLines.Count}.\nNie udało się odczytać słabych poziomów sesji na żywo: {ex.Message}";
        }

        var existing = _weakLevels.Select(l => l.Key).ToHashSet();
        var newLevels = liveLevels.Where(l => !existing.Contains(l.Key)).ToList();
        if (newLevels.Count > 0)
        {
            StoreWeakLevels(newLevels);
        }

        return $"{symbol}: z sesji na żywo skopiowano do symulacji\n" +
               $"linie: {newLines.Count} (z {liveLines.Count}),\n" +
               $"słabe poziomy (baza): {newLevels.Count} (z {liveLevels.Count}).";
    }

    /// <summary>
    /// Symulacja: usuwa wszystkie linie i słabe poziomy symulacji bieżącego instrumentu (sesja na żywo bez zmian).
    /// Linie można cofnąć (Ctrl+Z), poziomy z bazy symulacji – nie (wykryje je ponownie „Analiza wstecz”).
    /// </summary>
    public string ClearSimulationLevels()
    {
        if (!IsSimulationMode)
        {
            return "Czyszczenie dotyczy tylko symulacji.";
        }

        var lines = Lines.Count;
        if (lines > 0)
        {
            ChangeLines([]);
        }

        var levels = 0;
        try
        {
            levels = WeakStore.DeleteAll(_settings.InstrumentSymbol);
        }
        catch (Exception ex)
        {
            AppLog.Error("Słabe poziomy", "Nie udało się wyczyścić bazy poziomów symulacji.", ex);
        }

        _weakLevels = [];
        _weakHandled.Clear();
        _weakCheckedSnapshots = null;
        RefreshStoredLevelLines();
        return $"{_settings.InstrumentSymbol}: usunięto z symulacji linie: {lines}, słabe poziomy (baza symulacji): {levels}.";
    }

    /// <summary>
    /// Menu profilu: słaby szczyt / dół sesji kasowej, który nie został przecięty – opis WEAK_HIGH / WEAK_LOW zamiast
    /// HIGH / LOW (zapis w bazie, gdy sesja jest zakończona). Null – zwykły poziom.
    /// </summary>
    private WeakLevel? WeakExtremeFor(ProfileSnapshot profile, LevelSide side, decimal price)
    {
        if (!SessionNames.IsDay(profile.Session.Name))
        {
            return null;
        }

        EnsureWeakLevelsLoaded();
        var profiles = SessionSnapshots();
        var index = profiles.FindIndex(p => p.SessionStart == profile.SessionStart && p.Session.Name == profile.Session.Name);
        if (index < 0)
        {
            return null;
        }

        var rules = WeakRules;
        var level = WeakLevelDetector.FindWeakExtreme(profiles[index], side, rules.ExtremeRows);
        if (level is null || level.Price != price || WeakLevelDetector.IsCrossedLater(level, profiles, rules.CrossRows))
        {
            return null;
        }

        if (index < profiles.Count - 1)
        {
            StoreWeakLevels([level]); // sesja zakończona – poziom ostateczny
        }

        return level;
    }
}
