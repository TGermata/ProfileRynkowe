using MarketProfile.App.Controls;
using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Średnie kroczące z wykresu dziennego (zakładka D/W/M) jako linie poziome na wykresie TPO: dla bieżącego
/// (dziś rysowanego) profilu liczymy wartość każdej średniej „na dziś” – N−1 poprzednich zamknięć dziennych
/// + ostatnia cena profilu jako dzisiejsze zamknięcie. Widać, że cena zbliża się do znaczącej średniej.
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<Bar> _dailyBars = [];
    private IReadOnlyList<Bar> _weekBars = [];
    private IReadOnlyList<Bar> _monthBars = [];
    private string? _dailyBarsSymbol;
    private int _dailyBarsVersion;
    private TpoAverageOverlay _tpoAverages = TpoAverageOverlay.Empty;

    /// <summary>Linie średnich na wykresie TPO.</summary>
    public TpoAverageOverlay TpoAverages
    {
        get => _tpoAverages;
        private set => SetProperty(ref _tpoAverages, value);
    }

    /// <summary>
    /// Świece dzienne do średnich tylko z sesji kasowej (osobna seria w bazie): kontrakt terminowy bez zaznaczonej
    /// „całej doby” w ustawieniach (Ustawienia → Profile). Indeksy mają w bazie tylko sesję kasową, akcje – jedną serię.
    /// </summary>
    private bool TpoAveragesCashOnly => OhlcBarUpdater.HasCashSeries(_settings.Instrument, !_settings.TpoAverages.IncludeNightSession);

    /// <summary>
    /// Wczytuje (w tle) pełne świece dzienne bieżącego instrumentu z bazy i przelicza średnie; do tego świece W / M
    /// z sesji kasowej – poziomy poprzedniego tygodnia / miesiąca (zamknięte okresy zapisywane też w <c>period_levels</c>).
    /// </summary>
    private async Task LoadDailyBarsAsync()
    {
        var version = ++_dailyBarsVersion;
        var symbol = _settings.InstrumentSymbol;
        var cashOnly = TpoAveragesCashOnly;
        var periodCashOnly = PeriodLevelsCashOnly;
        var store = GetStore();
        IReadOnlyList<Bar> bars;
        try
        {
            bars = await Task.Run(() => BarExtensions.CompleteOnly(store.ReadOhlcBars(symbol, BarInterval.Day, cashOnly: cashOnly)));
        }
        catch (Exception)
        {
            bars = []; // brak bazy / błąd odczytu – po prostu bez średnich
        }

        IReadOnlyList<Bar> weeks = [], months = [];
        try
        {
            (weeks, months) = await Task.Run(() =>
            {
                var w = store.ReadOhlcBars(symbol, BarInterval.Week, cashOnly: periodCashOnly);
                var m = store.ReadOhlcBars(symbol, BarInterval.Month, cashOnly: periodCashOnly);
                SavePeriodLevels(store.FilePath, symbol, w, m, periodCashOnly);
                return (w, m);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warning("Poziomy W/M", $"{symbol}: nie udało się wczytać / zapisać świec W/M – {ex.Message}");
        }

        if (version != _dailyBarsVersion)
        {
            return;
        }

        _dailyBars = bars;
        _weekBars = weeks;
        _monthBars = months;
        _dailyBarsSymbol = symbol;
        UpdateTpoAverages();
    }

    /// <summary>
    /// Świece W / M do poziomów poprzedniego okresu: z sesji kasowej (osobna seria kontraktów terminowych);
    /// indeksy i akcje mają w bazie jedną serię.
    /// </summary>
    private bool PeriodLevelsCashOnly => OhlcBarUpdater.HasCashSeries(_settings.Instrument, true);

    /// <summary>Zapisuje HIGH / LOW zamkniętych tygodni i miesięcy do tabeli <c>period_levels</c> (do analizy).</summary>
    private static void SavePeriodLevels(string dbPath, string symbol, IReadOnlyList<Bar> weeks, IReadOnlyList<Bar> months,
        bool cashOnly)
    {
        if (weeks.Count == 0 && months.Count == 0)
        {
            return;
        }

        var levels = new PeriodLevelStore(dbPath);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        levels.SaveClosed(symbol, BarInterval.Week, weeks, cashOnly, today);
        levels.SaveClosed(symbol, BarInterval.Month, months, cashOnly, today);
    }

    /// <summary>
    /// Przelicza poziomy średnich dla najnowszego profilu (jego data handlowa i ostatnia cena).
    /// Wykres odświeżany tylko, gdy coś się zmieniło.
    /// </summary>
    private void UpdateTpoAverages()
    {
        var latest = _snapshots.LastOrDefault(s => !s.IsEmpty);
        if (latest is null || _dailyBarsSymbol != _settings.InstrumentSymbol)
        {
            SetTpoAverages(TpoAverageOverlay.Empty);
            return;
        }

        // Poziomy poprzedniego tygodnia / miesiąca względem dnia najnowszego profilu (w symulacji – dnia symulacji).
        var bars = _dailyBars;
        var week = PeriodLevels.Previous(_weekBars, BarInterval.Week, latest.TradingDate);
        var month = PeriodLevels.Previous(_monthBars, BarInterval.Month, latest.TradingDate);
        var overlay = TpoAverageOverlay.Create(_settings.TpoAverages, _settings.CandleChart.MovingAverages,
            period => bars.Count == 0 ? null : Indicators.SmaToday(bars, latest.TradingDate, period, latest.LastPrice),
            latest.TickSize, latest.LastPrice,
            _settings.PeriodLevels,
            kind => (kind.Interval() == BarInterval.Month ? month : week) is { } bar ? kind.PriceFrom(bar, latest.TickSize) : null);
        SetTpoAverages(overlay);
    }

    private void SetTpoAverages(TpoAverageOverlay overlay)
    {
        if (!overlay.SameAs(_tpoAverages))
        {
            TpoAverages = overlay;
        }
    }
}
