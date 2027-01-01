using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Sesje tradingowe: zapis na bieżąco, wznowienie po uruchomieniu, wybór i zakładanie. Czas konta jest nadrzędny wobec czasu
/// symulacji z ustawień (ten zapisuje się tylko przy zamknięciu, więc po awarii byłby starszy i cofnąłby konto).
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan TradingTimeSaveInterval = TimeSpan.FromSeconds(3);

    private readonly Dictionary<string, TradingAccount> _tradingAccounts = [];
    private TradingStore? _tradingStore;
    private DateTime _nextTradingTimeSave;
    private bool _tradingSaveFailed;

    /// <summary>Pytanie z kilkoma odpowiedziami (tytuł, treść, odpowiedzi) – numer wybranej albo −1. Ustawia okno.</summary>
    public Func<string, string, string[], int>? AskChoice { get; set; }

    /// <summary>Prośba o krótki tekst (tytuł, wartość początkowa); null – rezygnacja. Ustawia okno.</summary>
    public Func<string, string, string?>? AskText { get; set; }

    private TradingStore TradingStorage => _tradingStore ??= new TradingStore(WeakLevelStore.SimulationPath);

    /// <summary>Konto wybranego instrumentu: zapisana sesja albo nowa; null, gdy nieznana jest wartość punktu kontraktu.</summary>
    private TradingAccount? CurrentAccount()
    {
        var instrument = _settings.Instrument;
        if (_tradingAccounts.TryGetValue(instrument.Symbol, out var account))
        {
            return account;
        }

        if (RulesFor(instrument, null) is not { } rules)
        {
            return null;
        }

        try
        {
            account = TradingStorage.Active(instrument.Symbol) is { } stored
                ? TradingAccount.Open(TradingStorage, stored, rules)
                : TradingAccount.New(TradingStorage, rules, NextSessionName(instrument.Symbol));
        }
        catch (Exception ex)
        {
            // Uszkodzony zapis nie blokuje symulacji: stara sesja zostaje w bazie, a nowa dostaje własny wpis.
            AppLog.Error("Handel", "nie udało się wczytać sesji tradingowej", ex);
            Hint("Nie udało się wczytać zapisanej sesji tradingowej – zaczynam nową (szczegóły w dzienniku)");
            account = TradingAccount.New(TradingStorage, rules, $"{instrument.Symbol} {DateTime.Now:dd.MM HH:mm}");
        }

        return UseAccount(instrument.Symbol, account);
    }

    private TradingAccount UseAccount(string symbol, TradingAccount account)
    {
        account.Session.Filled += fills => OnTradingFilled(account.Session, fills);
        _tradingAccounts[symbol] = account;
        return account;
    }

    private string NextSessionName(string symbol)
    {
        var names = TradingStorage.List(symbol).Select(s => s.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var number = names.Count + 1;
        while (names.Contains($"{symbol} {number}"))
        {
            number++;
        }

        return $"{symbol} {number}";
    }

    /// <summary>Zapisuje zmiany kont. Zdarzenia od razu, sam czas – co kilka sekund albo przy <paramref name="force"/>.</summary>
    private void SaveTrading(bool force = false)
    {
        if (_tradingAccounts.Count == 0)
        {
            return;
        }

        var withTime = force || DateTime.UtcNow >= _nextTradingTimeSave;
        try
        {
            foreach (var (symbol, account) in _tradingAccounts)
            {
                account.Save(symbol, withTime);
            }

            _tradingSaveFailed = false;
            UpdateJournal();
        }
        catch (Exception ex)
        {
            // Zapis powtórzy się przy następnej okazji – nic nie ginie, dopóki aplikacja działa.
            AppLog.Error("Handel", "nie udało się zapisać sesji tradingowej", ex);
            if (!_tradingSaveFailed)
            {
                _tradingSaveFailed = true;
                Hint("Nie udało się zapisać sesji tradingowej – ponawiam (szczegóły w dzienniku)");
            }
        }

        if (withTime)
        {
            _nextTradingTimeSave = DateTime.UtcNow + TradingTimeSaveInterval;
        }
    }

    // =====================================================================
    // Wznowienie
    // =====================================================================

    /// <summary>Czas konta wybranego instrumentu, jeśli konto coś już zawiera i czas mieści się w danych.</summary>
    private DateTimeOffset? AccountTime(bool onlyActive) =>
        CurrentAccount()?.Session is { Time: { } time } session && (session.IsActive || (!onlyActive && session.Journal.Count > 0)) &&
        SimDataRangeOf(_settings.InstrumentSymbol) is { } range && time >= range.From && HasDataAfter(time, range.To)
            ? time
            : null;

    /// <summary>Czas konta, które doszło do końca danych (dalej nie ma czego odtwarzać); null – konto jest wcześniej.</summary>
    private DateTimeOffset? TradingAtDataEnd() =>
        CurrentTrading() is { Time: { } time } session && session.Journal.Count > 0 &&
        SimDataRangeOf(_settings.InstrumentSymbol) is { } range && !HasDataAfter(time, range.To)
            ? time
            : null;

    /// <summary>Czy po tej chwili jest jeszcze co odtwarzać (konto potrafi stać ułamek sekundy przed końcem zakresu, za ostatnim tickiem).</summary>
    private bool HasDataAfter(DateTimeOffset time, DateTimeOffset end) =>
        time < end && GetStore() is var store && store.HasData(_settings.InstrumentSymbol, time, end, store.SimulationSource(_settings.InstrumentSymbol));

    /// <summary>Po powrocie do instrumentu z otwartą pozycją albo zleceniami – symulacja od czasu konta, w pauzie.</summary>
    private async Task<bool> ResumeActiveTradingAsync()
    {
        if (AccountTime(onlyActive: true) is not { } time)
        {
            return false;
        }

        IsSimPlaying = false;
        return await LoadSimulationAsync(time, paused: true);
    }

    // =====================================================================
    // Skok na inny dzień
    // =====================================================================

    private enum TradingJump
    {
        Continue,
        Cancel,
        ReturnToSession,
    }

    /// <summary>
    /// Pyta, zanim skok w czasie zmieni wyniki z innego dnia: cofnięcie przed wcześniejsze zdarzenia konta albo ▶ z innego dnia
    /// (<paramref name="fromPreview"/>) przy otwartej pozycji. W obrębie tego samego dnia konto po prostu idzie za czasem.
    /// </summary>
    private TradingJump ConfirmTradingJump(DateTimeOffset target, bool fromPreview)
    {
        if (AskChoice is not { } ask || CurrentAccount() is not { } account || account.Session.Time is not { } time)
        {
            return TradingJump.Continue;
        }

        var instrument = _settings.Instrument;
        var undone = account.Session.EventsAfter(target);
        if (instrument.TradingDateOf(target) == instrument.TradingDateOf(time) || (undone == 0 && !(fromPreview && account.Session.IsActive)))
        {
            return TradingJump.Continue;
        }

        var state = account.Session.Snapshot().State;
        var position = state.Positions.Count > 0 ? $"otwarte pozycje: {state.Positions.Count}"
            : state.Orders.Count > 0 ? "czekające zlecenia" : "zapisane transakcje";
        var text = $"Sesja „{account.Name}” jest w chwili {FormatSimTime(time)} ({position}).\n" + (undone > 0
            ? $"Przejście do {FormatSimTime(target)} cofnie jej późniejsze zdarzenia i nie będą się liczyć do wyników."
            : $"Wybrano inny dzień: {FormatSimTime(target)}.");
        const string create = "Nowa sesja";
        const string rewind = "Cofnij konto";
        const string back = "Wróć do sesji";
        List<string> options = [create];
        if (undone > 0)
        {
            options.Add(rewind);
        }

        if (fromPreview)
        {
            options.Insert(0, back);
        }

        var answer = ask("Sesja tradingowa", text, [.. options]);
        switch (answer >= 0 ? options[answer] : null)
        {
            case create:
                StartNewAccount(NextSessionName(instrument.Symbol));
                return TradingJump.Continue;
            case rewind:
                return TradingJump.Continue;
            case back:
                return TradingJump.ReturnToSession;
            default:
                return TradingJump.Cancel;
        }
    }

    /// <summary>Nowe konto wybranego instrumentu; poprzednie jest zapisane i zostaje na liście sesji.</summary>
    private void StartNewAccount(string name)
    {
        SaveTrading(force: true);
        var instrument = _settings.Instrument;
        if (RulesFor(instrument, null) is { } rules)
        {
            _trading = null;
            UseAccount(instrument.Symbol, TradingAccount.New(TradingStorage, rules, name));
            EndTradeView(); // zapamiętana chwila dotyczyła poprzedniej sesji
            TradingPanel.Refresh();
            UpdateJournal();
        }
    }

    /// <summary>Koniec danych przy otwartych pozycjach: następna cena już nie przyjdzie.</summary>
    private void OfferCloseAtEnd()
    {
        if (CurrentAccount() is { Session: { } session } && session.Snapshot().State.Positions.Count > 0 &&
            AskChoice?.Invoke("Koniec danych", $"Skończyły się dane w bazie, a otwarte pozycje: {session.Snapshot().State.Positions.Count}.", ["Zamknij po ostatniej cenie", "Zostaw otwarte"]) == 0)
        {
            session.CloseAtLastPrice();
        }

        SaveTrading(force: true);
        TradingPanel.Refresh();
    }

    // =====================================================================
    // Menu sesji na panelu
    // =====================================================================

    private void NewTradingSession()
    {
        if (CurrentAccount() is not null && AskText?.Invoke("Nowa sesja", NextSessionName(_settings.InstrumentSymbol)) is { } name)
        {
            var at = SimFeed?.CurrentTime;
            SimFeed?.Pause();
            IsSimPlaying = false;
            StartNewAccount(name);
            RunSafely(ReloadForAccountAsync(at));
        }
    }

    private void OpenTradingSession(StoredTradingSession stored)
    {
        SaveTrading(force: true);
        if (RulesFor(_settings.Instrument, stored.InitialCapital) is not { } rules)
        {
            return;
        }

        var at = SimFeed?.CurrentTime;
        SimFeed?.Pause();
        IsSimPlaying = false;
        var account = TradingAccount.Open(TradingStorage, stored, rules); // najpierw odczyt – błąd zostawia obecną sesję
        TradingStorage.SetActive(stored.Id);
        _trading = null;
        UseAccount(stored.Symbol, account);
        EndTradeView();
        UpdateJournal();
        RunSafely(ReloadForAccountAsync(AccountTime(onlyActive: false) ?? TradingAtDataEnd() ?? at)); // konto na końcu danych też nie może się cofnąć
    }

    private void RenameTradingSession()
    {
        if (CurrentAccount() is { } account && AskText?.Invoke("Nazwa sesji", account.Name) is { } name)
        {
            account.Rename(name);
            TradingPanel.Refresh();
            UpdateJournal(force: true);
        }
    }

    private void ArchiveTradingSession()
    {
        if (CurrentAccount() is { Stored: { } } account)
        {
            var at = SimFeed?.CurrentTime;
            SimFeed?.Pause();
            IsSimPlaying = false;
            SaveTrading(force: true);
            TradingStorage.Archive(account.Stored!.Id);
            StartNewAccount(NextSessionName(_settings.InstrumentSymbol));
            RunSafely(ReloadForAccountAsync(at));
        }
    }

    /// <summary>Symulacja od nowa dla zmienionego konta, w pauzie; null – symulacja nie była wczytana.</summary>
    private async Task ReloadForAccountAsync(DateTimeOffset? at)
    {
        TradingPanel.Refresh();
        if (at is not { } time || _simNavigating)
        {
            return;
        }

        _simNavigating = true;
        try
        {
            SetViewCutoff(time);
            ShowSimTime(time);
            await LoadSimulationAsync(time, paused: true, keepView: true);
            PinLatestRequested?.Invoke();
        }
        finally
        {
            SetViewCutoff(null);
            _simNavigating = false;
            TradingPanel.Refresh();
        }
    }
}
