using MarketProfile.Core;
using MarketProfile.Core.Volatility;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Symulacja bez wiedzy o przyszłości w pozostałych zakładkach: „Wykres D/W/M”, „Szeroki rynek” i „Analizy” pokazują dane tylko
/// do czasu symulacji (<see cref="SimulatedBars"/>) i przesuwają się razem z nim. Na żywo nic się tu nie dzieje.
/// </summary>
public sealed partial class MainViewModel
{
    private RunningDayBar? _runningDay;
    private IReadOnlyList<Bar> _candleDaily = [];     // świece dzienne – z nich trwający tydzień i miesiąc
    private DateTimeOffset? _candlesShownUntil;
    private bool _simCandlesLoading;
    private bool _simBroadLoading;
    private DateTimeOffset? _broadShownUntil;
    private DateTimeOffset? _analysisShownUntil;
    private (DateTimeOffset Start, DateTimeOffset Until)? _simBreathRange;

    /// <summary>Do jakiej chwili wolno pokazać dane; null – bez ograniczenia (tryb „Na żywo”).</summary>
    private DateTimeOffset? HistoryUntil => !IsSimulationMode ? null
        : SimFeed?.CurrentTime ?? _viewCutoff ?? _previewEnd ?? (TryReadSimStart(out var start) ? start : DateTimeOffset.MinValue);

    /// <summary>Dopisek do opisu zakładki, np. „symulacja: dane do 16.09 14:54”.</summary>
    private string HistoryNote => HistoryUntil is { } until && until > DateTimeOffset.MinValue
        ? $"   ·   symulacja: dane do {TimeZoneInfo.ConvertTime(until, _settings.ExchangeTimeZone):dd.MM.yyyy HH:mm}"
        : string.Empty;

    /// <summary>Przełączono tryb pracy – widoczne zakładki od razu z danymi właściwymi dla nowego trybu.</summary>
    private void OnHistoryModeChanged()
    {
        _simBreathRange = null;
        _breath = null;
        UpdateSectors(force: true);
        if (IsTabShown(CandlesTab))
        {
            RunSafely(LoadCandlesAsync());
        }

        if (IsTabShown(BroadTab))
        {
            RunSafely(LoadBroadBarsAsync());
        }

        if (IsTabShown(VolatilityTab))
        {
            ReloadVolatilityCharts();
        }
    }

    /// <summary>Co sekundę: widoczne zakładki doganiają czas symulacji (także po cofnięciu i w podglądzie przed ▶).</summary>
    private void OnSimulatedHistoryTimer()
    {
        if (HistoryUntil is not { } until)
        {
            return;
        }

        if (IsTabShown(CandlesTab) && until != _candlesShownUntil && !_simCandlesLoading)
        {
            RunSafely(ShowSimulatedCandlesAsync());
        }

        if (IsTabShown(BroadTab) && until != _broadShownUntil && !_simBroadLoading)
        {
            RunSafely(ShowSimulatedBroadAsync());
        }

        // Analizy: świece 30 min i dzienne – wystarczy co kwadrans danych.
        if (IsTabShown(VolatilityTab) && Quarter(until) != _analysisShownUntil)
        {
            _analysisShownUntil = Quarter(until);
            AnalysisCharts.ReloadAll();
        }
    }

    private static DateTimeOffset Quarter(DateTimeOffset time) => new(time.UtcTicks - time.UtcTicks % TimeSpan.FromMinutes(15).Ticks, TimeSpan.Zero);

    /// <summary>Wykres D/W/M: zamknięte świece z bazy i trwający dzień, tydzień albo miesiąc do czasu symulacji.</summary>
    private async Task ShowSimulatedCandlesAsync()
    {
        if (HistoryUntil is not { } until)
        {
            return;
        }

        var version = _candleLoadVersion;
        var (instrument, interval, cashOnly) = (CandleInstrument, _candleInterval, CandleCashOnly);
        var (stored, daily) = (_candleStored, _candleDaily);
        var reader = _runningDay ??= new RunningDayBar(GetStore());
        _simCandlesLoading = true;
        try
        {
            var bars = await Task.Run(() =>
            {
                var date = SimulatedBars.OpenDate(instrument, until, cashOnly);
                return SimulatedBars.Until(stored, daily, interval, date, reader.Read(instrument, date, cashOnly, until));
            });
            if (version != _candleLoadVersion || !IsSimulationMode)
            {
                return; // w międzyczasie wczytano inne świece albo przełączono tryb
            }

            if (_candlesShownUntil?.UtcDateTime.Date != until.UtcDateTime.Date)
            {
                UpdateCandleInsiderMarkers();
            }

            _candlesShownUntil = until;
            _candleLive = false;
            if (!bars.SequenceEqual(_candleBars))
            {
                CandleBars = bars;
            }

            UpdateCandleInfo();
        }
        finally
        {
            _simCandlesLoading = false;
        }
    }

    /// <summary>„Szeroki rynek”: zamknięte świece 30 min i „Oddech rynku” SPY do czasu symulacji.</summary>
    private async Task ShowSimulatedBroadAsync()
    {
        if (HistoryUntil is not { } until || BroadMarket is not { } broad)
        {
            return;
        }

        _broadShownUntil = until;
        var bars = SimulatedBars.ClosedHalfHours(_broadAll, until);
        if (!bars.SequenceEqual(_broadBars))
        {
            _broadStored = bars;
            BroadBars = bars;
        }

        UpdateBroadInfo(broad);
        _simBroadLoading = true;
        try
        {
            await LoadSimulatedBreathAsync(until);
        }
        finally
        {
            _simBroadLoading = false;
        }
    }

    private async Task LoadSimulatedBreathAsync(DateTimeOffset until)
    {
        if (BreathInstrument is not { } spy || until == DateTimeOffset.MinValue)
        {
            return;
        }

        var session = CashSession.Latest(spy, until);
        var end = until < session.End ? until : session.End;
        var store = GetStore();

        // Ta sama sesja i czas do przodu – doliczamy tylko nowy odcinek.
        if (_simBreathRange is { } shown && shown.Start == session.Start && shown.Until <= end && _breath is { } current)
        {
            if (shown.Until < end)
            {
                await Task.Run(() =>
                {
                    foreach (var tick in store.ReadTicks(spy.Symbol, shown.Until, end, MarketDataStore.SourceBroker))
                    {
                        current.Add(tick);
                    }
                });
            }

            if (ReferenceEquals(current, _breath))
            {
                _simBreathRange = (session.Start, end);
                UpdateBreath();
            }

            return;
        }

        var breath = new MarketBreathCalculator(spy);
        await Task.Run(() => breath.Load(store.ReadTicks(spy.Symbol, session.Start, end, MarketDataStore.SourceBroker), DateTimeOffset.MinValue));
        if (IsSimulationMode)
        {
            _breath = breath;
            _simBreathRange = (session.Start, end);
            UpdateBreath();
        }
    }
}
