using MarketProfile.App.Settings;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Analizy”: siatka wykresów (<see cref="ChartGridViewModel"/>) z serii indeksów SPX, VIX, VVIX, VIX9D, VIX3M,
/// VIX6M, SKEW (<see cref="IndexSeriesSource"/>, tabele <c>*_bars</c>) i formuł (np. VIX/VIX3M); układ – volatility.json.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks zakładki „Analizy” (kolejność jak w MainWindow.xaml).</summary>
    public const int VolatilityTab = 5;

    private IndexSeriesSource? _indexSeriesSource;
    private ChartGridViewModel? _analysisCharts;

    private IndexSeriesSource IndexSeries => _indexSeriesSource ??= new IndexSeriesSource(() => GetStore().FilePath, () => HistoryUntil);

    /// <summary>Siatka wykresów zakładki „Analizy”.</summary>
    public ChartGridViewModel AnalysisCharts => _analysisCharts ??= new ChartGridViewModel(IndexSeries,
        VolatilityLayoutStore.AnalysisFile, IndexSeriesSource.Options,
        "Działania na indeksach: + − * / i nawiasy, np. VIX/VIX3M, VIX*VIX3M, (VIX9D-VIX)/VIX*100, VVIX/VIX.\nEnter – dodaj do listy serii.",
        (task, context) => RunSafely(task, context), "Analizy");

    /// <summary>Zakładka na ekranie: świeże dane z bazy dla wszystkich wykresów.</summary>
    private void OnVolatilityTabShown() => ReloadVolatilityCharts();

    /// <summary>Koniec przebiegu pobierania w tle – nowe świece w tabelach analitycznych.</summary>
    private void OnVolatilityBackgroundPass()
    {
        if (IsTabShown(VolatilityTab))
        {
            ReloadVolatilityCharts();
        }
    }

    private void ReloadVolatilityCharts()
    {
        IndexSeries.ClearCache();
        _analysisShownUntil = HistoryUntil is { } until ? Quarter(until) : null;
        AnalysisCharts.ReloadAll();
    }
}
