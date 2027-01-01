using System.Collections.Immutable;
using System.Windows.Input;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Podzakładka „Handel” i „Pokaż na wykresie”. Oglądanie transakcji nigdy nie rusza konta: gdy jest ona poza wczytanymi profilami, symulacja
/// zamienia się w podgląd, a ▶ albo „Wróć do sesji” wznawia ją od zapamiętanej chwili (sam czas z pola cofnąłby konto bez pytania).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks podzakładki „Handel”.</summary>
    public const int TradingTab = 7;

    private TradingJournalViewModel? _journal;
    private (string Symbol, string? Name, long? Id, ImmutableList<ClosedTrade>? Trades) _journalShown;
    private TradeMark? _shownTrade;
    private string _shownTradeText = string.Empty;
    private (string Symbol, DateTimeOffset Time)? _tradeReturn; // chwila sesji, do której wraca się po obejrzeniu transakcji
    private ICommand? _closeShownTradeCommand;

    /// <summary>Dziennik transakcji.</summary>
    public TradingJournalViewModel Journal
    {
        get
        {
            if (_journal is null)
            {
                _journal = new TradingJournalViewModel(new JournalHost(this));
                var inCurrency = TradingPanel.InCurrency;
                TradingPanel.PropertyChanged += (_, _) =>
                {
                    if (TradingPanel.InCurrency != inCurrency)
                    {
                        inCurrency = TradingPanel.InCurrency;
                        _journal.RefreshFormat();
                    }
                };
            }

            return _journal;
        }
    }

    /// <summary>Prośba do okna: pokaż transakcję na wykresie TPO. False – profilu z jej wejściem nie ma na wykresie.</summary>
    public Func<TradeMark, bool>? FocusTrade { get; set; }

    /// <summary>Transakcja oglądana na wykresie (wyróżniona); null – żadna.</summary>
    public TradeMark? ShownTrade
    {
        get => _shownTrade;
        private set
        {
            if (SetProperty(ref _shownTrade, value))
            {
                OnPropertyChanged(nameof(HasShownTrade));
            }
        }
    }

    public bool HasShownTrade => _shownTrade is not null;

    /// <summary>Opis nad wykresem, np. „Transakcja #3 · ES 1”.</summary>
    public string ShownTradeText { get => _shownTradeText; private set => SetProperty(ref _shownTradeText, value); }

    public string CloseShownTradeText => _tradeReturn is null ? "Zamknij" : "Wróć do sesji";

    /// <summary>Koniec oglądania: w podglądzie – powrót symulacji do chwili sesji (w pauzie).</summary>
    public ICommand CloseShownTradeCommand => _closeShownTradeCommand ??= new AsyncRelayCommand(CloseShownTradeAsync);

    private void OnTradingTabShown() => UpdateJournal(force: true);

    /// <summary>Odświeża dziennik, gdy widać zakładkę, a zmieniły się transakcje konta, sesja albo instrument.</summary>
    private void UpdateJournal(bool force = false)
    {
        if (!IsTabShown(TradingTab))
        {
            return;
        }

        var account = CurrentAccount();
        var shown = (_settings.InstrumentSymbol, account?.Name, account?.Stored?.Id, account?.Session.Snapshot().State.Trades);
        if (force || shown != _journalShown)
        {
            _journalShown = shown;
            Journal.Reload();
        }
    }

    private async Task ShowTradeOnChartAsync(JournalTrade journalTrade, string sessionName)
    {
        if (_simNavigating)
        {
            return;
        }

        var trade = journalTrade.Trade;
        var local = TimeZoneInfo.ConvertTime(trade.OpenedAt, _settings.ExchangeTimeZone).DateTime;
        if (_settings.Instrument.Sessions.FirstOrDefault(s => s.TryGetSessionStart(local, out _)) is { } session && _settings.HiddenSessions.Contains(session.Name))
        {
            Hint($"Transakcja jest w sesji „{session.Name}”, która jest ukryta – włącz ją w polu „Sesje”");
            return;
        }

        ShownTradeText = $"Transakcja #{trade.Id} · {sessionName}";
        var mark = new TradeMark(trade, _settings.ExchangeTimeZone);
        ShownTrade = mark;
        if (DataNow() is { } now && now >= trade.ClosedAt && FocusTrade?.Invoke(mark) == true)
        {
            return; // jest na wykresie – wystarczyło go przewinąć
        }

        if (!IsSimulationMode)
        {
            ShownTrade = null;
            Hint("Tej transakcji nie ma we wczytanych profilach – włącz tryb „Symulacja”, żeby ją zobaczyć");
            return;
        }

        if (SimDataRangeOf(_settings.InstrumentSymbol) is not { } range || trade.ClosedAt < range.From || trade.OpenedAt >= range.To)
        {
            ShownTrade = null;
            Hint("Brak danych z czasu tej transakcji w bazie");
            return;
        }

        _simNavigating = true; // ▶ i skoki czekają, aż podgląd będzie gotowy
        try
        {
            var feed = SimFeed;
            feed?.Pause();
            IsSimPlaying = false;
            if (feed is not null)
            {
                await StopAsync(); // zapisuje też konto
            }

            SetTradeReturn(ReturnTime(feed?.CurrentTime)); // dopiero teraz – żadne dane już nie przesuną konta
            await ShowSimPreviewAsync(BarAggregator.FloorToMinute(trade.ClosedAt).AddMinutes(1));
        }
        finally
        {
            _simNavigating = false;
        }

        TradingPanel.Refresh();
        if (FocusTrade?.Invoke(mark) != true)
        {
            Hint("Nie udało się pokazać transakcji – jej profilu nie ma na wykresie");
        }
    }

    /// <summary>Chwila, do której trzeba wrócić: już zapamiętana, czas konta z historią albo czas symulacji sprzed podglądu.</summary>
    private DateTimeOffset? ReturnTime(DateTimeOffset? simulation) => PendingTradeReturn ?? AccountTime(onlyActive: false) ?? TradingAtDataEnd() ??
                                                                      simulation ?? (TryGetSimStart(out var start) ? start : null);

    private void SetTradeReturn(DateTimeOffset? time)
    {
        _tradeReturn = time is { } t ? (_settings.InstrumentSymbol, t) : null;
        OnPropertyChanged(nameof(CloseShownTradeText));
    }

    /// <summary>Chwila sesji zapamiętana na czas oglądania transakcji w podglądzie (null – konto nie czeka). Kasuje ją wczytanie symulacji.</summary>
    private DateTimeOffset? PendingTradeReturn => _tradeReturn is { } r && r.Symbol == _settings.InstrumentSymbol ? r.Time : null;

    /// <summary>Koniec oglądania transakcji bez zmiany czasu symulacji (użytkownik sam wybrał inną chwilę albo ją wczytał).</summary>
    private void EndTradeView()
    {
        ShownTrade = null;
        SetTradeReturn(null);
    }

    private async Task CloseShownTradeAsync()
    {
        if (_simNavigating)
        {
            return;
        }

        if (PendingTradeReturn is not null && TradingAtDataEnd() is not null)
        {
            await ShowSimPreviewAsync(null); // sesja doszła do końca danych – nie ma czego wczytać do odtwarzania
        }
        else if (PendingTradeReturn is not null && IsSimulationMode && !await EnsureSimLoadedAsync(paused: true))
        {
            return; // zapamiętana chwila zostaje – można spróbować ponownie
        }

        EndTradeView();
        PinLatestRequested?.Invoke();
    }

    private sealed class JournalHost(MainViewModel owner) : ITradingJournalHost
    {
        public string Symbol => owner._settings.InstrumentSymbol;
        public TradingStore Store => owner.TradingStorage;
        public TradingRules? Rules => owner.RulesFor(owner._settings.Instrument, null);
        public TimeZoneInfo Zone => owner._settings.ExchangeTimeZone;
        public bool InCurrency => owner._settings.Trading.InCurrency;

        public (string Name, decimal InitialCapital, long? Id)? Current =>
            owner.CurrentAccount() is { } account ? (account.Name, account.Session.Rules.InitialCapital, account.Stored?.Id) : null;

        public Func<TradeAnalyzer> AnalyzerFactory()
        {
            var (store, symbol, settings) = (owner.GetStore(), Symbol, owner._settings.ToProfileSettings());
            return () => new TradeAnalyzer(store, symbol, settings);
        }

        public void ShowOnChart(JournalTrade trade, string sessionName) => owner.RunSafely(owner.ShowTradeOnChartAsync(trade, sessionName));
    }
}
