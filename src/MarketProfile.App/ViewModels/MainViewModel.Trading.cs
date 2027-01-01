using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Handel na wirtualnym koncie w symulatorze: odtwarzane ticki trafiają do <see cref="TradingSession"/> wybranego instrumentu,
/// a czas konta idzie razem z czasem symulacji (cofnięcie symulacji cofa też konto). Podgląd bez odtwarzania konta nie rusza.
/// </summary>
public sealed partial class MainViewModel
{
    private volatile TradingSession? _trading; // konto, do którego trafiają dane bieżącego odtwarzania

    /// <summary>Panel „Handel”.</summary>
    public TradingPanelViewModel TradingPanel { get; }

    /// <summary>Czy panel „Handel” jest widoczny (tylko symulacja).</summary>
    public bool TradingPanelVisible => IsSimulationMode && _settings.Trading.ShowPanel;

    /// <summary>Menu „Wyświetlanie”: panel handlu.</summary>
    public bool ShowTradingPanel
    {
        get => _settings.Trading.ShowPanel;
        set
        {
            if (value != _settings.Trading.ShowPanel)
            {
                SaveTradingSettings(_settings.Trading with { ShowPanel = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(TradingPanelVisible));
            }
        }
    }

    public bool TradingPanelCollapsed
    {
        get => _settings.Trading.PanelCollapsed;
        set
        {
            if (value != _settings.Trading.PanelCollapsed)
            {
                SaveTradingSettings(_settings.Trading with { PanelCollapsed = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Zapisuje położenie panelu (po przesunięciu myszą).</summary>
    public void SaveTradingPanelPosition(double left, double top) =>
        SaveTradingSettings(_settings.Trading with { PanelLeft = left, PanelTop = top });

    private void SaveTradingSettings(TradingSettings trading)
    {
        if (trading != _settings.Trading)
        {
            _settings = _settings with { Trading = trading };
            SettingsStore.Save(_settings);
        }
    }

    private void NotifyTradingMode()
    {
        OnPropertyChanged(nameof(TradingPanelVisible));
        TradingPanel.Refresh();
    }

    /// <summary>Zmienione ustawienia: nowe zasady rachunku i odświeżenie panelu.</summary>
    private void OnTradingSettingsChanged()
    {
        foreach (var (symbol, account) in _tradingAccounts)
        {
            if (Instrument.Find(_settings.Instruments, symbol) is { } instrument && RulesFor(instrument, account.Stored?.InitialCapital) is { } rules)
            {
                account.Session.Rules = rules;
            }
        }

        OnPropertyChanged(nameof(ShowTradingPanel));
        OnPropertyChanged(nameof(TradingPanelVisible));
        TradingPanel.Reload();
        UpdateJournal(force: true); // wartość punktu, waluta, strefa
    }

    private TradingSession? CurrentTrading() => CurrentAccount()?.Session;

    /// <param name="capital">Kapitał zapisanej sesji; null – z ustawień (nowa sesja).</param>
    private TradingRules? RulesFor(Instrument instrument, decimal? capital) => instrument.EffectivePointValue is not { } pointValue
        ? null
        : new TradingRules
        {
            TickSize = instrument.TickSize,
            PointValue = pointValue,
            Currency = instrument.Currency,
            Commission = instrument.Commission,
            SlippageTicks = instrument.SlippageTicks,
            FillLimitOnTouch = _settings.Trading.FillLimitOnTouch,
            InitialCapital = capital ?? _settings.Trading.InitialCapital,
            Limits = new RiskLimits
            {
                MaxPosition = _settings.Trading.MaxPosition,
                MaxDailyLoss = _settings.Trading.MaxDailyLoss,
                MaxTradesPerDay = _settings.Trading.MaxTradesPerDay,
                RequireStopLoss = _settings.Trading.RequireStopLoss,
            },
            TradingDay = instrument.TradingDateOf,
        };

    // --- Dane odtwarzania (wątek źródła) ---

    private void TradeTick(object? sender, Tick tick)
    {
        if (sender is DatabaseReplayFeed && ReferenceEquals(sender, _feed))
        {
            _trading?.OnTick(tick.Time, tick.Price);
        }
    }

    private void TradeBar(object? sender, Bar bar)
    {
        if (sender is DatabaseReplayFeed && ReferenceEquals(sender, _feed))
        {
            _trading?.OnBar(bar);
        }
    }

    private void TradeClock(object? sender, DateTimeOffset time)
    {
        if (ReferenceEquals(sender, _feed))
        {
            _trading?.AdvanceClock(time);
        }
    }

    /// <summary>
    /// Realizacja zleceń: z danych rynku (wątek źródła danych) – pauza dokładnie na tym zdarzeniu, gdy włączona na panelu;
    /// z kliknięcia (zlecenie rynkowe, wątek okna) – zwykła pauza, bo żadne zdarzenie nie jest właśnie oddawane.
    /// </summary>
    private void OnTradingFilled(TradingSession session, IReadOnlyList<TradingFill> fills)
    {
        if (!ReferenceEquals(session, _trading) || SimFeed is not { } feed)
        {
            return; // rozliczanie odcinka przy przeskoku w czasie
        }

        var dispatcher = System.Windows.Application.Current.Dispatcher;
        var paused = false;
        if (_settings.Trading.PauseAfterFill && dispatcher.CheckAccess())
        {
            paused = !feed.IsPaused;
            feed.Pause();
        }
        else if (_settings.Trading.PauseAfterFill)
        {
            paused = feed.PauseAfterCurrent();
        }

        dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(feed, _feed))
            {
                return;
            }

            if (paused && feed.IsPaused)
            {
                IsSimPlaying = false;
            }

            if (_settings.Trading.Sounds)
            {
                AlertSoundPlayer.Play(fills[^1].Role switch
                {
                    OrderRole.StopLoss => "Błąd 1.wav",
                    OrderRole.TakeProfit => "Potwierdzenie 1.wav",
                    _ => "Klik 1.wav",
                });
            }

            TradingPanel.Refresh();
        });
    }

    /// <summary>
    /// Przed wczytaniem symulacji od <paramref name="start"/>: skok w przód rozlicza otwartą pozycję i zlecenia na danych
    /// z pominiętego odcinka (SL i TP muszą zadziałać), a cofnięcie przywraca konto z tamtej chwili.
    /// </summary>
    private async Task SyncTradingAsync(DateTimeOffset start)
    {
        _trading = null;
        if (CurrentTrading() is not { } session)
        {
            return;
        }

        if (session.IsActive && session.MarketTime is { } from && start > from)
        {
            var store = GetStore();
            var symbol = _settings.InstrumentSymbol;
            await Task.Run(() =>
            {
                foreach (var item in BarAggregator.Replay(store, symbol, BarAggregator.FloorToMinute(from), start.AddMinutes(1), store.SimulationSource(symbol)))
                {
                    if (item.Time > start)
                    {
                        break;
                    }

                    if (item.Time <= from)
                    {
                        continue;
                    }

                    if (item.Tick is { } tick)
                    {
                        session.OnTick(tick.Time, tick.Price);
                    }
                    else if (item.Bar is { } bar)
                    {
                        session.OnBar(bar);
                    }
                }
            });
        }

        session.ResumeAt(start);
        _trading = session;
        SaveTrading(force: true);
    }

    /// <summary>
    /// Pole czasu ma dokładność do minuty: ta sama minuta co czas konta = dokładnie ta chwila (bez cofania o ułamek minuty).
    /// </summary>
    private DateTimeOffset ExactTradingTime(DateTimeOffset start)
    {
        // ▶ na końcu danych: konto może stać tuż za ostatnim tickiem, w następnej minucie niż pole czasu.
        if (TradingAtDataEnd() is { } end && SimDataRangeOf(_settings.InstrumentSymbol) is { } range &&
            start >= BarAggregator.FloorToMinute(range.To))
        {
            return end;
        }

        return CurrentTrading() is { Time: { } time } session && session.Journal.Count > 0 &&
               BarAggregator.FloorToMinute(time) == BarAggregator.FloorToMinute(start)
            ? time
            : start;
    }

    /// <summary>To, czego panel potrzebuje od aplikacji.</summary>
    private sealed class TradingHost(MainViewModel owner) : ITradingPanelHost
    {
        public TradingSession? Session => owner.IsSimulationMode ? owner.CurrentTrading() : null;
        public Instrument Instrument => owner._settings.Instrument;
        public bool IsLoaded => owner.SimFeed is not null && owner._trading is not null && !owner._simNavigating;
        public bool IsPlaying => owner.IsSimPlaying;
        public bool IsPanelVisible => owner.TradingPanelVisible;
        public string SessionName => owner.IsSimulationMode ? owner.CurrentAccount()?.Name ?? string.Empty : string.Empty;
        public long? SessionId => owner.CurrentAccount()?.Stored?.Id;
        public IReadOnlyList<StoredTradingSession> Sessions() => owner.TradingStorage.List(owner._settings.InstrumentSymbol);
        public void NewSession() => owner.NewTradingSession();
        public void OpenSession(StoredTradingSession session) => owner.OpenTradingSession(session);
        public void RenameSession() => owner.RenameTradingSession();
        public void ArchiveSession() => owner.ArchiveTradingSession();
        public TimeZoneInfo Zone => owner._settings.ExchangeTimeZone;

        public TradingSettings Settings
        {
            get => owner._settings.Trading;
            set => owner.SaveTradingSettings(value);
        }
    }
}
