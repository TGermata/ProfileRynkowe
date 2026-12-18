using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Serie wykresów zakładki „Fundamenty” (<see cref="FundamentalSeries"/>): symbol bez przedrostka – spółka wybrana
/// (tabela albo lista nad wykresami) (np. ROE), z przedrostkiem – spółka z listy obserwowanych (np. AAPL.ROE). Punkty co kwartał kalendarzowy.
/// </summary>
public sealed class FundamentalsSeriesSource(Func<FundamentalsCompanyRow?> selected, Func<IReadOnlyList<FundamentalsCompanyRow>> rows)
    : ISeriesSource
{
    /// <summary>Lista serii panelu: symbol, nazwa i opis w podpowiedzi.</summary>
    public static IEnumerable<VolatilitySeriesOption> Options =>
        FundamentalSeries.All.Select(s => new VolatilitySeriesOption(s.Symbol, s.Name, false, $"{s.Name}\n{s.Description}"));

    public SeriesFormula? Parse(string text, out string? error) => SeriesFormula.TryParse(text, FundamentalSeries.Symbols, out error);

    /// <summary>Oś miesięczna – punkty co kwartał (jak wykres „Wyniki”).</summary>
    public BarInterval BaseInterval => BarInterval.Month;

    public bool HasIntraday => false;

    public bool SupportsIntraday(string symbol) => false;

    public IReadOnlyList<KeyValuePair<VolatilityRange, string>> Ranges { get; } =
    [
        new(VolatilityRange.Year1, "1 rok"), new(VolatilityRange.Year5, "5 lat"), new(VolatilityRange.Year10, "10 lat"),
        new(VolatilityRange.All, "Całość"),
    ];

    public VolatilityRange DefaultRange => VolatilityRange.Year10;

    public string DefaultExpression => "ROE";

    public IEnumerable<string> ExpressionOptions => FundamentalSeries.All.Select(s => s.Symbol);

    public string MissingText(IReadOnlyList<string> missing, BarInterval interval)
    {
        if (selected() is null && missing.Any(m => !m.Contains(FundamentalSeries.TickerSeparator)))
        {
            return "Wybierz spółkę na liście nad wykresami";
        }

        var listed = rows().Select(r => FundamentalSeries.TickerKey(r.Ticker)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notListed = missing.Select(FundamentalSeries.Resolve).Where(r => r?.Ticker is { } t && !listed.Contains(t))
            .Select(r => r!.Value.Ticker!).Distinct().ToList();
        return notListed.Count > 0
            ? $"Brak spółki {string.Join(", ", notListed)} na liście – dodaj ją u góry i kliknij „Odśwież”"
            : $"Brak danych {string.Join(", ", missing)} – spółka nie podaje tych pozycji w SEC albo brak cen z IB (kliknij „Odśwież”)";
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>> LoadAsync(IReadOnlySet<string> symbols, BarInterval interval)
    {
        // Wiersze czytane w wątku UI, wyliczenia w tle (serie i ceny wiersza są podmieniane w całości, nie modyfikowane).
        var current = selected();
        var companies = rows().GroupBy(r => FundamentalSeries.TickerKey(r.Ticker), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return Task.Run(() =>
        {
            var result = new Dictionary<string, IReadOnlyList<SeriesPoint>>(StringComparer.OrdinalIgnoreCase);
            foreach (var symbol in symbols)
            {
                result[symbol] = FundamentalSeries.Resolve(symbol) is { } resolved &&
                                 (resolved.Ticker is null ? current : companies.GetValueOrDefault(resolved.Ticker)) is { } row
                    ? FundamentalSeries.Points(resolved.Series, row.Series, row.PriceAt)
                    : [];
            }

            return (IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>)result;
        });
    }
}
