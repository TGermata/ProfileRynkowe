using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Serie wykresów zakładki „Fundamenty” (<see cref="FundamentalSeries"/>): symbol bez przedrostka – spółka wybrana
/// (tabela albo lista nad wykresami) (np. ROE), z przedrostkiem – spółka z listy obserwowanych (np. AAPL.ROE). Punkty co kwartał kalendarzowy.
/// Wyjątek – <see cref="FundamentalSeries.PriceSymbol"/> (np. SPY.KURS): cena dowolnego instrumentu na koniec miesiąca ze świec
/// dziennych (<paramref name="dailyBars"/> – z bazy, w razie potrzeby najpierw pobrane z IB).
/// </summary>
public sealed class FundamentalsSeriesSource(
    Func<FundamentalsCompanyRow?> selected,
    Func<IReadOnlyList<FundamentalsCompanyRow>> rows,
    Func<string, Task<IReadOnlyList<Bar>>> dailyBars) : ISeriesSource
{
    /// <summary>Gotowe ceny instrumentów w panelu (formuły – bez przedrostka spółki).</summary>
    private static readonly (string Ticker, string Name)[] PriceShortcuts =
    [
        ("SPX", "S&P 500 (indeks)"), ("SPY", "SPDR S&P 500 ETF"), ("QQQ", "Nasdaq 100 ETF"), ("VIX", "CBOE VIX"),
        ("ES", "E-mini S&P 500 (ciągły)"),
    ];

    /// <summary>Lista serii panelu: symbol, nazwa i opis w podpowiedzi; na końcu gotowe kursy instrumentów.</summary>
    public static IEnumerable<VolatilitySeriesOption> Options =>
        FundamentalSeries.All.Select(s => new VolatilitySeriesOption(s.Symbol, s.Name, false, $"{s.Name}\n{s.Description}"))
            .Concat(PriceShortcuts.Select(p => new VolatilitySeriesOption(FundamentalSeries.Qualified(p.Ticker, FundamentalSeries.PriceSymbol),
                $"Kurs {p.Name} (koniec miesiąca)", true,
                $"Kurs {p.Name} na koniec miesiąca (IB).\nInny instrument – wpisz w formule TICKER.KURS, np. GLD.KURS.")));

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

    public IEnumerable<string> ExpressionOptions => FundamentalSeries.All.Select(s => s.Symbol)
        .Concat(PriceShortcuts.Select(p => FundamentalSeries.Qualified(p.Ticker, FundamentalSeries.PriceSymbol)));

    public string MissingText(IReadOnlyList<string> missing, BarInterval interval)
    {
        if (selected() is null && missing.Any(m => !m.Contains(FundamentalSeries.TickerSeparator)))
        {
            return "Wybierz spółkę na liście nad wykresami";
        }

        var prices = missing.Select(FundamentalSeries.Resolve).Where(r => r is { } x && FundamentalSeries.IsPrice(x.Series))
            .Select(r => r!.Value.Ticker ?? selected()?.Ticker ?? string.Empty).Distinct().ToList();
        if (prices.Count > 0)
        {
            return $"Brak cen {string.Join(", ", prices)} z IB – sprawdź ticker albo połączenie z TWS (kliknij „Odśwież”)";
        }

        var listed = rows().Select(r => FundamentalSeries.TickerKey(r.Ticker)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notListed = missing.Select(FundamentalSeries.Resolve).Where(r => r?.Ticker is { } t && !listed.Contains(t))
            .Select(r => r!.Value.Ticker!).Distinct().ToList();
        return notListed.Count > 0
            ? $"Brak spółki {string.Join(", ", notListed)} na liście – dodaj ją u góry i kliknij „Odśwież”"
            : $"Brak danych {string.Join(", ", missing)} – spółka nie podaje tych pozycji w SEC albo brak cen z IB (kliknij „Odśwież”)";
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>> LoadAsync(IReadOnlySet<string> symbols, BarInterval interval)
    {
        // Wiersze czytane w wątku UI, wyliczenia w tle (serie i ceny wiersza są podmieniane w całości, nie modyfikowane).
        var current = selected();
        var companies = rows().GroupBy(r => FundamentalSeries.TickerKey(r.Ticker), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, IReadOnlyList<SeriesPoint>>(StringComparer.OrdinalIgnoreCase);

        // Kursy instrumentów (SPY.KURS): świece dzienne z bazy / IB → zamknięcia na koniec miesiąca.
        foreach (var symbol in symbols)
        {
            if (FundamentalSeries.Resolve(symbol) is { } resolved && FundamentalSeries.IsPrice(resolved.Series))
            {
                var ticker = resolved.Ticker is { } key
                    ? companies.GetValueOrDefault(key)?.Ticker ?? key.Replace('_', ' ')
                    : current?.Ticker;
                result[symbol] = ticker is null ? [] : FundamentalSeries.MonthlyCloses(await dailyBars(ticker));
            }
        }

        await Task.Run(() =>
        {
            foreach (var symbol in symbols.Where(s => !result.ContainsKey(s)))
            {
                result[symbol] = FundamentalSeries.Resolve(symbol) is { } resolved &&
                                 (resolved.Ticker is null ? current : companies.GetValueOrDefault(resolved.Ticker)) is { } row
                    ? FundamentalSeries.Points(resolved.Series, row.Series, row.PriceAt)
                    : [];
            }
        });

        return result;
    }
}
