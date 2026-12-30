using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Fundamentals;

/// <summary>Seria fundamentalna do wykresu: symbol do formuł (np. ROE), nazwa, opis i wartość na koniec kwartału.</summary>
public sealed record FundamentalSeriesDefinition(string Symbol, string Name, string Description, Func<FundamentalSeriesContext, double?> Value);

/// <summary>Dane do wyliczenia punktu: serie spółki, koniec kwartału i cena w tym dniu (null – brak notowań).</summary>
public sealed record FundamentalSeriesContext(CompanySeries Series, DateOnly End, double? Price)
{
    public double? At(FundamentalMetric metric) => FundamentalAnalysis.At(Series, metric, End);

    public ValuationSnapshot Valuation => FundamentalAnalysis.Valuation(Series, End, Price);
}

/// <summary>
/// Serie zakładki „Fundamenty” do wykresów i formuł: wyniki kwartalne, wycena na koniec kwartału i wszystkie wskaźniki
/// z <see cref="FundamentalRatios"/>. Procenty – w punktach procentowych (25 = 25%), kwoty – w mln USD.
/// Punkt ma datę końca kwartału kalendarzowego (<see cref="CalendarQuarterEnd"/>), żeby formuły na spółkach
/// z różnym rokiem obrachunkowym miały wspólne daty.
/// </summary>
public static class FundamentalSeries
{
    private const double Million = 1_000_000;

    /// <summary>Separator tickera i symbolu w formule, np. AAPL.ROE.</summary>
    public const char TickerSeparator = '.';

    /// <summary>
    /// Seria ceny instrumentu na koniec miesiąca (dowolny ticker z IB, np. SPY.KURS) – nie z danych SEC, tylko ze świec
    /// dziennych (<see cref="MonthlyCloses"/>).
    /// </summary>
    public const string PriceSymbol = "KURS";

    public static IReadOnlyList<FundamentalSeriesDefinition> All { get; } = Build();

    private static IReadOnlyList<FundamentalSeriesDefinition> Build()
    {
        var list = new List<FundamentalSeriesDefinition>
        {
            new("PRZYCHODY", "Przychody (kw., mln USD)", "Przychody ze sprzedaży w kwartale.", c => Mln(c.At(FundamentalMetric.Revenue))),
            new("PRZYCHODY_RR", "Przychody r/r (%)", "Zmiana przychodów kwartału względem tego samego kwartału rok wcześniej.",
                c => Pct(FundamentalAnalysis.Growth(c.At(FundamentalMetric.Revenue),
                    FundamentalAnalysis.YearAgo(c.Series, FundamentalMetric.Revenue, c.End)))),
            new("ZYSK_BRUTTO", "Zysk brutto (kw., mln USD)", "Przychody minus bezpośredni koszt sprzedaży.", c => Mln(c.At(FundamentalMetric.GrossProfit))),
            new("ZYSK_OPER", "Zysk operacyjny (kw., mln USD)", "Zysk z podstawowej działalności, przed odsetkami i podatkiem.",
                c => Mln(c.At(FundamentalMetric.OperatingIncome))),
            new("ZYSK_NETTO", "Zysk netto (kw., mln USD)", "Zysk dla akcjonariuszy po wszystkich kosztach i podatku.",
                c => Mln(c.At(FundamentalMetric.NetIncome))),
            new("EPS", "EPS (kw., USD)", "Zysk netto na akcję (rozwodniony) w kwartale.", c => c.At(FundamentalMetric.EpsDiluted)),
            new("EPS_RR", "EPS r/r (%)", "Zmiana EPS kwartału względem tego samego kwartału rok wcześniej.",
                c => Pct(FundamentalAnalysis.Growth(c.At(FundamentalMetric.EpsDiluted),
                    FundamentalAnalysis.YearAgo(c.Series, FundamentalMetric.EpsDiluted, c.End)))),
            new("EPS_TTM", "EPS TTM (USD)", "Zysk na akcję z ostatnich 4 kwartałów.",
                c => FundamentalAnalysis.Ttm(c.Series, FundamentalMetric.EpsDiluted, c.End)),
            new("FCF", "FCF (kw., mln USD)", "Wolne przepływy pieniężne: przepływy operacyjne minus nakłady inwestycyjne.",
                c => c.At(FundamentalMetric.OperatingCashFlow) is { } cfo ? Mln(cfo - (c.At(FundamentalMetric.Capex) ?? 0)) : null),
            new("CENA", "Cena (koniec kwartału, USD)", "Cena zamknięcia akcji z IB na koniec kwartału.", c => c.Price),
            new(PriceSymbol, "Kurs (koniec miesiąca)",
                "Cena zamknięcia z IB na koniec każdego miesiąca – dowolny ticker: SPY.KURS, QQQ.KURS, SPX.KURS, ES.KURS, GLD.KURS.\n" +
                "Bez przedrostka – wybrana spółka. Spółka nie musi być na liście (ceny pobierają się z IB).", c => c.Price),
            new("KAPITALIZACJA", "Kapitalizacja (mln USD)", "Wartość rynkowa wszystkich akcji na koniec kwartału.", c => Mln(c.Valuation.MarketCap)),
            new("PE", "P/E", "Cena do zysku na akcję z 4 kwartałów – ile lat zysków płaci się za akcję.", c => c.Valuation.Pe),
            new("PS", "P/S", "Kapitalizacja do przychodów z 4 kwartałów.", c => c.Valuation.Ps),
            new("PB", "P/B", "Kapitalizacja do kapitału własnego (wartości księgowej).", c => c.Valuation.Pb),
            new("EV_EBITDA", "EV/EBITDA", "Wartość przedsiębiorstwa (kapitalizacja + dług − gotówka) do EBITDA z 4 kwartałów.",
                c => c.Valuation.EvEbitda),
            new("DYWIDENDA", "Stopa dywidendy (%)", "Dywidendy na akcję z 4 kwartałów do ceny.", c => Pct(c.Valuation.DividendYield)),
        };

        foreach (var ratio in FundamentalRatios.All)
        {
            var unit = ratio.Format switch { RatioFormat.Percent => " (%)", RatioFormat.Multiple => " (x)", _ => " (dni)" };
            list.Add(new FundamentalSeriesDefinition(ratio.Symbol, ratio.Name + unit, ratio.Description, c =>
            {
                var value = ratio.Compute(new RatioContext(c.Series, c.End, c.Price));
                return ratio.Format == RatioFormat.Percent ? Pct(value) : value;
            }));
        }

        return list;
    }

    private static readonly Dictionary<string, FundamentalSeriesDefinition> BySymbol =
        All.ToDictionary(d => d.Symbol, StringComparer.OrdinalIgnoreCase);

    public static FundamentalSeriesDefinition? Find(string symbol) => BySymbol.GetValueOrDefault(symbol);

    /// <summary>
    /// Rozbiór symbolu formuły: „ROE” → (null, ROE) – spółka wybrana; „AAPL.ROE” → (AAPL, ROE); „BRK_B.PE” → (BRK_B, PE)
    /// (ticker w postaci <see cref="TickerKey"/>). Null – nieznana seria.
    /// </summary>
    public static (string? Ticker, FundamentalSeriesDefinition Series)? Resolve(string symbol)
    {
        var dot = symbol.LastIndexOf(TickerSeparator);
        var name = dot < 0 ? symbol : symbol[(dot + 1)..];
        if (Find(name) is not { } definition)
        {
            return null;
        }

        var ticker = dot < 0 ? null : TickerKey(symbol[..dot]);
        return ticker is "" ? null : (ticker, definition);
    }

    /// <summary>Ticker w formule: wielkie litery, spacja i myślnik → „_” (BRK B, BRK-B → BRK_B).</summary>
    public static string TickerKey(string ticker) => ticker.Trim().Replace(' ', '_').Replace('-', '_').ToUpperInvariant();

    /// <summary>Symbol w formule dla tickera, np. BRK B + PE → BRK_B.PE.</summary>
    public static string Qualified(string ticker, string symbol) => $"{TickerKey(ticker)}{TickerSeparator}{symbol}";

    /// <summary>Zbiór symboli formuł: serie z <see cref="All"/>, także z przedrostkiem tickera.</summary>
    public static ISymbolSet Symbols { get; } = new SymbolSet();

    /// <summary>
    /// Punkty serii na koniec każdego kwartału spółki (bez kwartałów bez wartości), z datą końca kwartału
    /// kalendarzowego (00:00 UTC). Dwa kwartały obrachunkowe w jednym kalendarzowym – zostaje późniejszy.
    /// </summary>
    public static IReadOnlyList<SeriesPoint> Points(FundamentalSeriesDefinition definition, CompanySeries series, Func<DateOnly, double?> priceAt)
    {
        var points = new SortedDictionary<DateTimeOffset, double>();
        foreach (var end in FundamentalAnalysis.QuarterEnds(series))
        {
            if (definition.Value(new FundamentalSeriesContext(series, end, priceAt(end))) is { } value && double.IsFinite(value))
            {
                var at = CalendarQuarterEnd(end);
                points[new DateTimeOffset(at.Year, at.Month, at.Day, 0, 0, 0, TimeSpan.Zero)] = value;
            }
        }

        return [.. points.Select(p => new SeriesPoint(p.Key, p.Value))];
    }

    /// <summary>Najbliższy koniec kwartału kalendarzowego (31.03, 30.06, 30.09, 31.12), np. 27.09 → 30.09, 30.11 → 31.12.</summary>
    public static DateOnly CalendarQuarterEnd(DateOnly date)
    {
        var candidates = new[] { -1, 0, 1 }.Select(offset =>
        {
            var quarter = (date.Month - 1) / 3 + offset; // 0..3 w roku daty (−1 / 4 – rok sąsiedni)
            var year = date.Year + (int)Math.Floor(quarter / 4.0);
            var month = ((quarter % 4) + 4) % 4 * 3 + 3;
            return new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        });
        return candidates.MinBy(c => Math.Abs(c.DayNumber - date.DayNumber));
    }

    /// <summary>Czy seria to cena instrumentu na koniec miesiąca (<see cref="PriceSymbol"/>).</summary>
    public static bool IsPrice(FundamentalSeriesDefinition definition) =>
        string.Equals(definition.Symbol, PriceSymbol, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Zamknięcia na koniec miesiąca ze świec dziennych: ostatnia świeca każdego miesiąca, z datą ostatniego dnia
    /// miesiąca (00:00 UTC – jak punkty kwartalne, więc na końcach kwartałów daty są wspólne ze wskaźnikami). Bieżący
    /// miesiąc – ostatnie dostępne zamknięcie.
    /// </summary>
    public static IReadOnlyList<SeriesPoint> MonthlyCloses(IEnumerable<Bar> dailyBars)
    {
        var closes = new SortedDictionary<DateTimeOffset, (DateTimeOffset Time, double Close)>();
        foreach (var bar in dailyBars)
        {
            var date = bar.Time.UtcDateTime; // data sesji (jak ceny spółek – FundamentalsCompanyRow.SetPrices)
            var monthEnd = new DateTimeOffset(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month), 0, 0, 0, TimeSpan.Zero);
            var close = (double)bar.Close;
            if (double.IsFinite(close) && close > 0 &&
                (!closes.TryGetValue(monthEnd, out var current) || bar.Time >= current.Time))
            {
                closes[monthEnd] = (bar.Time, close);
            }
        }

        return [.. closes.Select(c => new SeriesPoint(c.Key, c.Value.Close))];
    }

    private static double? Mln(double? value) => value / Million;

    private static double? Pct(double? value) => value * 100;

    private sealed class SymbolSet : ISymbolSet
    {
        public bool IsKnown(string symbol) => Resolve(symbol) is not null;

        public string Hint => "np. ROE, PE, MARZA_NETTO, AAPL.ROE, SPY.KURS – lista serii po lewej";
    }
}
