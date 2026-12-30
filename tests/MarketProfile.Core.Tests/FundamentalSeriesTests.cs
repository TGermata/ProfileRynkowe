using MarketProfile.Core.Fundamentals;
using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Tests;

/// <summary>Fundamenty – serie do wykresów i formuł: symbole, przedrostek spółki, wyrównanie do kwartału kalendarzowego.</summary>
public sealed class FundamentalSeriesTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Symbols_AreUniqueAndCoverAllRatios()
    {
        var symbols = FundamentalSeries.All.Select(s => s.Symbol).ToList();

        Assert.Equal(symbols.Count, symbols.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(FundamentalRatios.All, r => Assert.Contains(r.Symbol, symbols));
        Assert.All(symbols, s => Assert.Matches("^[A-Z][A-Z0-9_]*$", s));
    }

    [Theory]
    [InlineData("ROE/ROA", new[] { "ROE", "ROA" })]
    [InlineData("AAPL.ROE - msft.roe", new[] { "AAPL.ROE", "MSFT.ROE" })]
    [InlineData("BRK_B.PE*2", new[] { "BRK_B.PE" })]
    public void Parse_FundamentalSymbols(string text, string[] expected)
    {
        var formula = SeriesFormula.Parse(text, FundamentalSeries.Symbols);

        Assert.Equal(expected.Order(), formula.Symbols.Order());
    }

    [Theory]
    [InlineData("XYZ")]
    [InlineData("AAPL.XYZ")]
    [InlineData("AAPL.")]
    [InlineData("VIX")]
    public void Parse_UnknownFundamentalSymbol_Fails(string text)
    {
        var ex = Assert.Throws<SeriesFormulaException>(() => SeriesFormula.Parse(text, FundamentalSeries.Symbols));

        Assert.Contains("Nieznany symbol", ex.Message);
    }

    [Fact]
    public void Parse_IndexFormulas_Unchanged()
    {
        Assert.Equal(["VIX", "VIX3M"], SeriesFormula.Parse("VIX/VIX3M").Symbols.Order());
        Assert.Throws<SeriesFormulaException>(() => SeriesFormula.Parse("ROE"));
    }

    [Fact]
    public void Resolve_SplitsTickerAndSymbol()
    {
        Assert.Equal((null, "ROE"), Simplify(FundamentalSeries.Resolve("roe")));
        Assert.Equal(("AAPL", "ROE"), Simplify(FundamentalSeries.Resolve("AAPL.ROE")));
        Assert.Equal(("BRK_B", "PE"), Simplify(FundamentalSeries.Resolve("BRK_B.PE")));
        Assert.Null(FundamentalSeries.Resolve("AAPL.NOPE"));
        Assert.Equal("BRK_B.PE", FundamentalSeries.Qualified("BRK B", "PE"));
        Assert.Equal("BRK_B", FundamentalSeries.TickerKey("brk-b"));

        static (string?, string)? Simplify((string? Ticker, FundamentalSeriesDefinition Series)? r) =>
            r is { } v ? (v.Ticker, v.Series.Symbol) : null;
    }

    [Theory]
    [InlineData(2026, 9, 27, 2026, 9, 30)]
    [InlineData(2026, 11, 30, 2026, 12, 31)]
    [InlineData(2026, 8, 31, 2026, 9, 30)]
    [InlineData(2026, 12, 31, 2026, 12, 31)]
    [InlineData(2027, 1, 2, 2026, 12, 31)]
    [InlineData(2026, 5, 31, 2026, 6, 30)]
    [InlineData(2026, 2, 28, 2026, 3, 31)]
    public void CalendarQuarterEnd_Nearest(int y, int m, int d, int ey, int em, int ed) =>
        Assert.Equal(D(ey, em, ed), FundamentalSeries.CalendarQuarterEnd(D(y, m, d)));

    [Fact]
    public void Points_RoeMatchesRatioInPercent_OnCalendarQuarters()
    {
        PeriodValue[] Quarterly(double value) =>
        [
            new(D(2025, 12, 27), value, false), new(D(2026, 3, 28), value, false),
            new(D(2026, 6, 27), value, false), new(D(2026, 9, 26), value, false),
        ];

        var series = new CompanySeries(new Dictionary<FundamentalMetric, IReadOnlyList<PeriodValue>>
        {
            [FundamentalMetric.Revenue] = Quarterly(100),
            [FundamentalMetric.NetIncome] = Quarterly(10),
            [FundamentalMetric.Equity] = Quarterly(200),
        });
        var roe = FundamentalSeries.Find("ROE")!;

        var points = FundamentalSeries.Points(roe, series, _ => null);

        var last = Assert.Single(points, p => p.Time == new DateTimeOffset(2026, 9, 30, 0, 0, 0, TimeSpan.Zero));
        var expected = FundamentalRatios.Compute(series, D(2026, 9, 26), null)[FundamentalRatios.All.ToList().FindIndex(r => r.Symbol == "ROE")];
        Assert.Equal(expected!.Value * 100, last.Value, 6);
        Assert.Equal(20, last.Value, 6); // 4 × 10 / 200
    }

    private static Bar Daily(int y, int m, int d, decimal close) =>
        new(new DateTimeOffset(y, m, d, 0, 0, 0, TimeSpan.Zero), close, close, close, close, 0);

    private static DateTimeOffset T(int y, int m, int d) => new(y, m, d, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MonthlyCloses_LastCloseOfMonth_DatedAtMonthEnd()
    {
        Bar[] bars =
        [
            Daily(2026, 3, 30, 101), Daily(2026, 3, 31, 102), Daily(2026, 4, 1, 103),
            Daily(2026, 6, 29, 110), // maj bez notowań – luka
            Daily(2026, 2, 27, 99), // nie po kolei
            Daily(2026, 7, 2, 0), // zła cena – pominięta
        ];

        var points = FundamentalSeries.MonthlyCloses(bars);

        Assert.Equal([T(2026, 2, 28), T(2026, 3, 31), T(2026, 4, 30), T(2026, 6, 30)], points.Select(p => p.Time));
        Assert.Equal([99, 102, 103, 110], points.Select(p => p.Value));
    }

    [Fact]
    public void PriceSeries_ResolvesForAnyTicker()
    {
        var resolved = FundamentalSeries.Resolve("spy.kurs");

        Assert.NotNull(resolved);
        Assert.Equal("SPY", resolved.Value.Ticker);
        Assert.True(FundamentalSeries.IsPrice(resolved.Value.Series));
        Assert.False(FundamentalSeries.IsPrice(FundamentalSeries.Find("CENA")!));
        Assert.Equal(["AAPL.KURS", "SPY.KURS"], SeriesFormula.Parse("AAPL.KURS/SPY.KURS", FundamentalSeries.Symbols).Symbols.Order());
    }

    [Fact]
    public void Formula_PriceOverQuarterlySeries_JoinsOnQuarterEnds()
    {
        var spy = FundamentalSeries.MonthlyCloses([Daily(2026, 5, 29, 500), Daily(2026, 6, 30, 520), Daily(2026, 7, 31, 530)]);
        IReadOnlyList<SeriesPoint> eps = [new(T(2026, 3, 31), 4), new(T(2026, 6, 30), 5)];
        var formula = SeriesFormula.Parse("SPY.KURS/AAPL.EPS_TTM", FundamentalSeries.Symbols);

        var points = formula.Evaluate(new Dictionary<string, IReadOnlyList<SeriesPoint>>(StringComparer.OrdinalIgnoreCase)
        {
            ["SPY.KURS"] = spy, ["AAPL.EPS_TTM"] = eps,
        });

        var point = Assert.Single(points);
        Assert.Equal(T(2026, 6, 30), point.Time);
        Assert.Equal(104, point.Value, 6);
    }
}
