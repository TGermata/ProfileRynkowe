using System.Globalization;
using MarketProfile.App.Controls;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Calendar;
using MarketProfile.Core.Fundamentals;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” – wykres ceny wybranej spółki (świece D / W z bazy) z transakcjami insiderów (trójkąty)
/// i datami wyników (pionowe linie z reakcją ceny), zamiennie z wykresem wyników kwartalnych.
/// </summary>
public partial class MainViewModel
{
    private ChartGridViewModel? _fundamentalsCharts;
    private IReadOnlyList<Bar> _fundamentalsPriceBars = [];
    private IReadOnlyList<InsiderDay> _fundamentalsInsiderDays = [];
    private IReadOnlyList<CandleEventMarker> _fundamentalsPriceEvents = [];

    /// <summary>
    /// Podzakładka „Wykresy”: siatka wykresów wyników i wskaźników (jak „Analizy”) – serie wybranej spółki albo spółek
    /// z listy (AAPL.ROE) i formuły na nich; układ – fundamentals-charts.json.
    /// </summary>
    public ChartGridViewModel FundamentalsCharts => _fundamentalsCharts ??= CreateFundamentalsCharts();

    private ChartGridViewModel CreateFundamentalsCharts()
    {
        var source = new FundamentalsSeriesSource(() => _selectedFundamentalsCompany, () => FundamentalsCompanies);
        var grid = new ChartGridViewModel(source, VolatilityLayoutStore.FundamentalsFile, FundamentalsSeriesSource.Options,
            "Działania na seriach: + − * / i nawiasy, np. ROE/ROA, MARZA_BRUTTO-MARZA_OPER, PE*EPS_TTM.\n" +
            "Przedrostek – spółka z listy: AAPL.ROE-MSFT.ROE, AAPL.PRZYCHODY/MSFT.PRZYCHODY (bez przedrostka – wybrana spółka, lista nad wykresami).\n" +
            "Daty – koniec kwartału kalendarzowego (różne lata obrachunkowe spółek się łączą). Enter – dodaj do listy serii.",
            (task, context) => RunSafely(task, context), "Fundamenty – wykresy", FundamentalSeries.Qualified);
        UpdateFundamentalsChartPrefixes(grid);
        FundamentalsCompanies.CollectionChanged += (_, _) => UpdateFundamentalsChartPrefixes(grid);
        return grid;
    }

    private void UpdateFundamentalsChartPrefixes(ChartGridViewModel grid) =>
        grid.SetPrefixes("wybrana spółka", FundamentalsCompanies.Select(r => r.Ticker));

    /// <summary>Główna podzakładka „Fundamentów”: 0 – Spółki, 1 – Wykresy (zapamiętana).</summary>
    public int FundamentalsMainTab
    {
        get => _settings.Fundamentals.MainTab;
        set
        {
            if (value < 0 || value == _settings.Fundamentals.MainTab)
            {
                return;
            }

            SaveFundamentalsSettings(_settings.Fundamentals with { MainTab = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Wykresy siatki od nowa (zmiana spółki albo nowe dane) – tylko gdy siatka już powstała.</summary>
    private void ReloadFundamentalsCharts() => _fundamentalsCharts?.ReloadAll();

    /// <summary>Prawy panel: wykres ceny (true) albo wyników kwartalnych.</summary>
    public bool FundamentalsPriceChart
    {
        get => _settings.Fundamentals.PriceChart;
        set
        {
            if (value == _settings.Fundamentals.PriceChart)
            {
                return;
            }

            SaveFundamentalsSettings(_settings.Fundamentals with { PriceChart = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(FundamentalsResultsChart));
            UpdateFundamentalsPriceChart();
        }
    }

    /// <summary>Prawy panel: wykres wyników kwartalnych (przeciwieństwo <see cref="FundamentalsPriceChart"/> – do przełącznika).</summary>
    public bool FundamentalsResultsChart
    {
        get => !FundamentalsPriceChart;
        set => FundamentalsPriceChart = !value;
    }

    /// <summary>Wykres ceny – świece tygodniowe.</summary>
    public bool FundamentalsPriceWeekly
    {
        get => _settings.Fundamentals.PriceChartWeekly;
        set
        {
            if (value == _settings.Fundamentals.PriceChartWeekly)
            {
                return;
            }

            SaveFundamentalsSettings(_settings.Fundamentals with { PriceChartWeekly = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(FundamentalsPriceDaily));
            OnPropertyChanged(nameof(FundamentalsPriceInterval));
            UpdateFundamentalsPriceChart();
        }
    }

    /// <summary>Wykres ceny – świece dzienne (do przełącznika D / W).</summary>
    public bool FundamentalsPriceDaily
    {
        get => !FundamentalsPriceWeekly;
        set => FundamentalsPriceWeekly = !value;
    }

    /// <summary>Transakcje insiderów na wykresach ceny (tu i na wykresie D/W/M akcji).</summary>
    public bool InsidersOnChart
    {
        get => _settings.Fundamentals.InsidersOnChart;
        set
        {
            if (value == _settings.Fundamentals.InsidersOnChart)
            {
                return;
            }

            SaveFundamentalsSettings(_settings.Fundamentals with { InsidersOnChart = value });
            OnPropertyChanged();
            UpdateFundamentalsPriceChart();
            UpdateCandleInsiderMarkers();
        }
    }

    public BarInterval FundamentalsPriceInterval => FundamentalsPriceWeekly ? BarInterval.Week : BarInterval.Day;

    public IReadOnlyList<Bar> FundamentalsPriceBars
    {
        get => _fundamentalsPriceBars;
        private set => SetProperty(ref _fundamentalsPriceBars, value);
    }

    public IReadOnlyList<InsiderDay> FundamentalsInsiderDays
    {
        get => _fundamentalsInsiderDays;
        private set => SetProperty(ref _fundamentalsInsiderDays, value);
    }

    public IReadOnlyList<CandleEventMarker> FundamentalsPriceEvents
    {
        get => _fundamentalsPriceEvents;
        private set => SetProperty(ref _fundamentalsPriceEvents, value);
    }

    public string FundamentalsPriceEmptyText => _selectedFundamentalsCompany is { } row
        ? $"Brak cen {row.Ticker} w bazie – kliknij „Odśwież” (świece dzienne z IB)"
        : "Wybierz spółkę z listy";

    /// <summary>Świece, insiderzy i daty wyników wybranej spółki (tylko gdy wykres ceny jest widoczny).</summary>
    private void UpdateFundamentalsPriceChart()
    {
        OnPropertyChanged(nameof(FundamentalsPriceEmptyText));
        if (!FundamentalsPriceChart || _selectedFundamentalsCompany is not { } row)
        {
            FundamentalsPriceBars = [];
            FundamentalsInsiderDays = [];
            FundamentalsPriceEvents = [];
            return;
        }

        var daily = BarExtensions.CompleteOnly(GetStore().ReadOhlcBars(row.Ticker, BarInterval.Day));
        FundamentalsPriceBars = FundamentalsPriceWeekly ? ToWeekly(daily) : daily;
        FundamentalsInsiderDays = InsidersOnChart ? InsiderTrades.Daily(row.Trades) : [];
        FundamentalsPriceEvents = [.. row.Releases.Select(EarningsMarker)];
    }

    /// <summary>Świece tygodniowe ze świec dziennych (tydzień od poniedziałku – jak <see cref="BarInterval.Week"/>).</summary>
    private static IReadOnlyList<Bar> ToWeekly(IReadOnlyList<Bar> daily) =>
    [
        .. daily.GroupBy(b => BarInterval.Week.PeriodStart(b.Time))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var days = g.OrderBy(b => b.Time).ToList();
                return new Bar(g.Key, days[0].Open, days.Max(b => b.High), days.Min(b => b.Low), days[^1].Close, days.Sum(b => b.Volume));
            }),
    ];

    /// <summary>Data wyników na wykresie ceny: „Wyniki po zamkn. 16:30 ET −4,8%”.</summary>
    private static CandleEventMarker EarningsMarker(EarningsRelease release)
    {
        var time = release.TimeEt is { } t ? $" {t:HH\\:mm} ET" : "";
        var reaction = release.ReactionPercent is { } r
            ? " " + (r >= 0 ? "+" : "−") + Math.Abs(r * 100).ToString("0.0", CultureInfo.CurrentCulture) + "%"
            : "";
        var label = $"Wyniki {EarningsReleaseView.ShortTimingName(release.Timing)}{time}{reaction}";
        var at = release.TimeEt is { } et ? UsMarketCalendar.AtEastern(release.Date, et.Hour, et.Minute) : UsMarketCalendar.AtEastern(release.Date, 0, 0);
        return new CandleEventMarker(at, release.Date, release.TimeEt is null, label, 3);
    }
}
