using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Serie zakładki „Analizy”: indeksy SPX, VIX, VVIX, VIX9D, VIX3M, VIX6M, SKEW z tabel analitycznych <c>*_bars</c>
/// (<see cref="IndexBarsStore"/>), z pamięcią podręczną do następnego odświeżenia (<see cref="ClearCache"/>).
/// </summary>
/// <param name="until">Czas symulacji, po którym danych nie widać; null – bez ograniczenia.</param>
public sealed class IndexSeriesSource(Func<string> databasePath, Func<DateTimeOffset?> until) : ISeriesSource
{
    private readonly Dictionary<(string Symbol, BarInterval Interval), IReadOnlyList<SeriesPoint>> _cache = [];
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IndexBarsStore? _store;

    /// <summary>Lista serii panelu: indeksy z opisem i interwałami.</summary>
    public static IEnumerable<VolatilitySeriesOption> Options =>
        Instrument.AnalysisIndices.Select(index => new VolatilitySeriesOption(index.Instrument.Symbol,
            $"{index.Instrument.Description} – {(index.Intraday ? "D i 30 min" : "D")}", false));

    public SeriesFormula? Parse(string text, out string? error) => SeriesFormula.TryParse(text, out error);

    public BarInterval BaseInterval => BarInterval.Day;

    public bool HasIntraday => true;

    public bool SupportsIntraday(string symbol) => Instrument.AnalysisIndices.Any(i => i.Instrument.Symbol == symbol && i.Intraday);

    public IReadOnlyList<KeyValuePair<VolatilityRange, string>> Ranges { get; } =
    [
        new(VolatilityRange.Month1, "1 mies."), new(VolatilityRange.Month3, "3 mies."), new(VolatilityRange.Month6, "6 mies."),
        new(VolatilityRange.Year1, "1 rok"), new(VolatilityRange.Year5, "5 lat"), new(VolatilityRange.All, "Całość"),
    ];

    public VolatilityRange DefaultRange => VolatilityRange.Year1;

    public string DefaultExpression => "VIX";

    public IEnumerable<string> ExpressionOptions => SeriesFormula.KnownSymbols;

    public string MissingText(IReadOnlyList<string> missing, BarInterval interval) =>
        $"Brak danych {string.Join(", ", missing)} ({interval.DisplayName()}) – pobierają się w tle po połączeniu z IB";

    /// <summary>Nowe świece w bazie – następne wczytanie z tabel.</summary>
    public void ClearCache()
    {
        lock (_cache)
        {
            _cache.Clear();
        }
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>> LoadAsync(IReadOnlySet<string> symbols, BarInterval interval)
    {
        var now = until();
        await _lock.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var store = _store ??= new IndexBarsStore(databasePath());
                var result = new Dictionary<string, IReadOnlyList<SeriesPoint>>(StringComparer.OrdinalIgnoreCase);
                foreach (var symbol in symbols)
                {
                    if (Instrument.AnalysisIndices.FirstOrDefault(i => i.Instrument.Symbol == symbol) is not { } index)
                    {
                        result[symbol] = [];
                        continue;
                    }

                    var points = Read(store, index, interval);
                    result[symbol] = now is { } time
                        ? SimulatedSeries.Until(points, index.Intraday ? Read(store, index, BarInterval.Minutes30) : [], interval, index.Instrument, time)
                        : points;
                }

                return (IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>)result;
            });
        }
        finally
        {
            _lock.Release();
        }
    }

    private IReadOnlyList<SeriesPoint> Read(IndexBarsStore store, AnalysisIndex index, BarInterval interval)
    {
        var key = (index.Instrument.Symbol, interval);
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var known))
            {
                return known;
            }
        }

        var points = store.Read(index, interval);
        lock (_cache)
        {
            _cache[key] = points;
        }

        return points;
    }
}
