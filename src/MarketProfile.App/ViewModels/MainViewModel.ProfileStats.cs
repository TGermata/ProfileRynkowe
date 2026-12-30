using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Parametry profili (<see cref="ProfileStats"/>) do decyzji handlowych i automatycznego tradingu:
///  - liczone na bieżąco dla wszystkich wczytanych profili (pełne sesje – rozbicie profilu nie zmienia parametrów),
///  - dostępne w kodzie: <see cref="ProfileStatsList"/>, <see cref="CurrentProfileStats"/>, zdarzenie <see cref="ProfileStatsUpdated"/>,
///  - zapisywane w bazie (tabela profile_stats – czytelna także dla innych programów): zakończone sesje zawsze,
///    a bieżąca sesja na żywo po każdej zmianie liczby TPO (is_complete = 0).
/// "Teraz" to czas danych (<see cref="DataNow"/>) – w symulacji parametry nie widzą przyszłości.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<SessionProfile, (long Version, int ToPeriod, ProfileSnapshot Snapshot)> _fullSnapshots = [];
    // Wejście ostatniego przeliczenia (migawki z flagą zakończenia, w kolejności parametrów) i stan cen rozliczeniowych –
    // parametry profilu zależą tylko od niego i profili wcześniejszych, więc przeliczamy od pierwszej zmiany.
    private (ProfileSnapshot Snapshot, bool Complete)[] _statsInputs = [];
    private (int Version, int Count, int TpoMinutes) _statsSettlements = (-1, -1, -1);
    private IReadOnlyList<ProfileStats> _profileStats = [];
    private readonly Dictionary<string, string> _savedStats = [];
    private Task _statsSaveQueue = Task.CompletedTask; // zapisy jeden po drugim – starszy nie nadpisze nowszego
    private bool _statsSavedReal; // poprzednie przeliczenie było zapisywane do bazy

    /// <summary>Parametry wczytanych profili, od najstarszego (ostatni = bieżący profil).</summary>
    public IReadOnlyList<ProfileStats> ProfileStatsList => _profileStats;

    /// <summary>Parametry bieżącego (najnowszego) profilu; null = brak danych.</summary>
    public ProfileStats? CurrentProfileStats => _profileStats.Count > 0 ? _profileStats[^1] : null;

    /// <summary>Wywoływane po przeliczeniu parametrów (zmiana danych, nowa litera, zakończenie sesji).</summary>
    public event EventHandler<IReadOnlyList<ProfileStats>>? ProfileStatsUpdated;

    /// <summary>Przelicza parametry profili, gdy zmieniły się dane, „teraz” przesunęło się o literę albo sesja się zakończyła.</summary>
    private void UpdateProfileStats()
    {
        if (_builder is null)
        {
            _statsInputs = [];
            SetProfileStats([]);
            return;
        }

        var now = DataNow();
        var profiles = _builder.Profiles;
        var tpoMinutes = (int)_builder.Settings.TpoPeriod.TotalMinutes;

        // Profile do „teraz” (w symulacji – bez przyszłości), z liczbą liter do bieżącej chwili.
        var visible = new List<(SessionProfile Profile, int ToPeriod, bool Complete)>();
        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var toPeriod = int.MaxValue;
            var complete = i < profiles.Count - 1; // po nim zaczął się już kolejny profil
            if (now is { } n)
            {
                var local = TimeZoneInfo.ConvertTime(n, profile.Settings.TimeZone).DateTime;
                if (local <= profile.SessionStart)
                {
                    break; // ten i dalsze profile zaczynają się po „teraz”
                }

                if (local < profile.SessionEnd)
                {
                    toPeriod = profile.GetPeriodIndex(local.AddTicks(-1));
                    complete = false;
                }
                else
                {
                    complete = true;
                }
            }

            visible.Add((profile, toPeriod, complete));
        }

        var settlements = SettlementsForStats();
        var snapshots = new List<(ProfileSnapshot Snapshot, bool Complete)>();
        foreach (var (profile, toPeriod, complete) in visible)
        {
            if (!_fullSnapshots.TryGetValue(profile, out var cached) || cached.Version != profile.Version || cached.ToPeriod != toPeriod)
            {
                cached = (profile.Version, toPeriod, StatsSnapshot(profile, toPeriod));
                _fullSnapshots[profile] = cached;
            }

            if (!cached.Snapshot.IsEmpty)
            {
                snapshots.Add((cached.Snapshot, complete));
            }
        }

        // Profile spoza listy (np. po zmianie instrumentu) – usuwamy z pamięci podręcznej.
        foreach (var stale in _fullSnapshots.Keys.Except(visible.Select(v => v.Profile)).ToList())
        {
            _fullSnapshots.Remove(stale);
        }

        // Parametry profilu zależą od jego migawki, zakończenia, profili wcześniejszych i cen rozliczeniowych.
        // Zwykle zmienia się tylko bieżący (ostatni) profil – wcześniejsze parametry bierzemy z poprzedniego przeliczenia.
        var settlementsState = (_settlementsVersion, settlements.Count, tpoMinutes);
        var unchanged = settlementsState == _statsSettlements && _profileStats.Count == _statsInputs.Length
            ? CommonPrefix(snapshots, _statsInputs)
            : 0;
        if (unchanged == snapshots.Count && unchanged == _statsInputs.Length)
        {
            return; // nic się nie zmieniło
        }

        var history = new List<ProfileSnapshot>(snapshots.Count);
        var stats = new List<ProfileStats>(snapshots.Count);
        for (var i = 0; i < snapshots.Count; i++)
        {
            var (snapshot, complete) = snapshots[i];
            stats.Add(i < unchanged
                ? _profileStats[i]
                : ProfileAnalyzer.Analyze(snapshot, history, complete, tpoMinutes, settlements: settlements));
            history.Add(snapshot);
        }

        _statsInputs = [.. snapshots];
        _statsSettlements = settlementsState;
        SetProfileStats(stats);
        SaveProfileStatsAsync(stats, unchanged);
    }

    /// <summary>Liczba początkowych pozycji, na których migawka (ta sama instancja) i zakończenie się nie zmieniły.</summary>
    private static int CommonPrefix(List<(ProfileSnapshot Snapshot, bool Complete)> current,
        (ProfileSnapshot Snapshot, bool Complete)[] previous)
    {
        var count = Math.Min(current.Count, previous.Length);
        for (var i = 0; i < count; i++)
        {
            if (!ReferenceEquals(current[i].Snapshot, previous[i].Snapshot) || current[i].Complete != previous[i].Complete)
            {
                return i;
            }
        }

        return count;
    }

    /// <summary>
    /// Migawka pełnej sesji do parametrów. Gdy wykres pokazuje ten profil w całości (nierozbity, ta sama wersja danych,
    /// bez okresów po „teraz”), bierzemy jego migawkę – ta sama treść, bez budowania i trzymania drugiej kopii.
    /// </summary>
    private ProfileSnapshot StatsSnapshot(SessionProfile profile, int toPeriod)
    {
        if (_snapshotCache.TryGetValue(profile, out var shown) && shown.Version == profile.Version &&
            shown.Parts is [{ FirstPeriod: 0 } whole] &&
            (whole.Periods.Count == 0 || whole.Periods[^1].Index <= toPeriod))
        {
            return whole;
        }

        return profile.GetSnapshot(0, toPeriod);
    }

    private void SetProfileStats(IReadOnlyList<ProfileStats> stats)
    {
        if (stats.Count == 0 && _profileStats.Count == 0)
        {
            return;
        }

        _profileStats = stats;
        OnPropertyChanged(nameof(ProfileStatsList));
        OnPropertyChanged(nameof(CurrentProfileStats));
        ProfileStatsUpdated?.Invoke(this, stats);
        UpdateOpeningCard(stats);
    }

    /// <summary>
    /// Zapis do bazy (w tle) parametrów, które się zmieniły: zakończone sesje – zawsze (dane z brokera albo symulacja,
    /// która odtwarza te same prawdziwe dane); bieżąca sesja – tylko na żywo, po każdej zmianie liczby TPO.
    /// Dane testowe z generatora nie są zapisywane.
    /// </summary>
    /// <param name="unchanged">
    /// Liczba początkowych parametrów przepisanych bez zmian z poprzedniego przeliczenia – były już sprawdzone,
    /// jeśli poprzednie przeliczenie też było zapisywane.
    /// </param>
    private void SaveProfileStatsAsync(IReadOnlyList<ProfileStats> stats, int unchanged)
    {
        var real = IsSimulationMode ? _simSource == MarketDataStore.SourceBroker : IsBrokerLive;
        var checkedBefore = _statsSavedReal;
        _statsSavedReal = real;
        if (!real)
        {
            return;
        }

        // Przy przejściu z symulacji na żywo wykres przez chwilę trzyma jeszcze profile z symulacji – jej niepełny dzień
        // nie może nadpisać prawdziwego. Trwająca sesja to tylko taka, która według zegara jeszcze się nie skończyła.
        var exchangeNow = _builder is { } builder
            ? TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, builder.Settings.TimeZone).DateTime
            : DateTime.MaxValue;

        var toSave = new List<ProfileStats>();
        var signatures = new List<(string Id, string Signature)>();
        foreach (var s in checkedBefore ? stats.Skip(unchanged) : stats)
        {
            if (!s.IsComplete && (IsSimulationMode || !IsRunning || !ReferenceEquals(s, stats[^1]) || exchangeNow >= s.SessionEnd))
            {
                continue; // niezakończone – tylko bieżąca sesja na żywo
            }

            // Zapisujemy, gdy zmieniło się coś istotnego (zakończenie, liczba liter, poziomy, relacje).
            var signature = $"{s.IsComplete}:{s.Periods}:{s.TotalTpo}:{s.High}:{s.Low}:{s.Poc}:{s.ValueAreaHigh}:{s.ValueAreaLow}:{s.RowHeight}:" +
                            $"{s.TpoMinutes}:{s.PreviousTradingDate}:{string.Join(",", s.NakedPocs)}:{s.Close}:{s.Settle}:{s.PreviousSettle}:" +
                            $"{s.OvernightHigh}:{s.OvernightLow}:{s.OvernightPoc}";
            if (!s.IsComplete)
            {
                signature = $"{s.Periods}:{s.TotalTpo}:{s.RowHeight}:{s.TpoMinutes}"; // bieżąca sesja – po każdej nowej literze i zmianie liczby TPO
            }

            var id = $"{_settings.InstrumentSymbol}|{s.Session}|{s.SessionStart:O}";
            if (_savedStats.TryGetValue(id, out var saved) && saved == signature)
            {
                continue;
            }

            _savedStats[id] = signature;
            signatures.Add((id, signature));
            toSave.Add(s);
        }

        if (toSave.Count == 0)
        {
            return;
        }

        var store = GetStore();
        var symbol = _settings.InstrumentSymbol;
        _statsSaveQueue = _statsSaveQueue.ContinueWith(_ =>
        {
            try
            {
                store.SaveProfileStats(symbol, toSave);
            }
            catch (Exception ex)
            {
                AppLog.Error("Baza", $"Zapis parametrów profili ({symbol}) nie powiódł się", ex);
                _ = RetryStatsSaveLaterAsync(signatures);
            }
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Po nieudanym zapisie: po chwili (żeby nie ponawiać bez przerwy) usuwa sygnatury niezapisanych parametrów, więc
    /// zapisze je najbliższe przeliczenie. Parametry zapisane w międzyczasie w nowszej postaci zostają bez zmian.
    /// </summary>
    private async Task RetryStatsSaveLaterAsync(IReadOnlyList<(string Id, string Signature)> signatures)
    {
        await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (var (id, signature) in signatures)
            {
                if (_savedStats.TryGetValue(id, out var current) && current == signature)
                {
                    _savedStats.Remove(id);
                }
            }

            _statsSavedReal = false; // najbliższe przeliczenie sprawdzi wszystkie profile, nie tylko zmienione
        });
    }

    /// <summary>
    /// Parametry profili do tabeli: zapisane w bazie + bieżące z pamięci (bieżące zastępują zapisane z tej samej sesji).
    /// </summary>
    public IReadOnlyList<ProfileStats> GetProfileStatsForView(DateOnly? from = null, DateOnly? to = null)
    {
        IReadOnlyList<ProfileStats> stored;
        try
        {
            stored = GetStore().ReadProfileStats(_settings.InstrumentSymbol, from, to);
        }
        catch (Exception)
        {
            stored = [];
        }

        var merged = stored.ToDictionary(s => (s.Session, s.SessionStart));
        foreach (var s in _profileStats.Where(s => (from is null || s.TradingDate >= from) && (to is null || s.TradingDate <= to)))
        {
            merged[(s.Session, s.SessionStart)] = s;
        }

        return [.. merged.Values.OrderBy(s => s.SessionStart)];
    }

    /// <summary>Symbol, którego dotyczą parametry.</summary>
    public string ProfileStatsSymbol => _settings.InstrumentSymbol;
}
