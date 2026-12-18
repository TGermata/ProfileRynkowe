using System.Globalization;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;

namespace MarketProfile.Core.Tests;

/// <summary>Fundamenty: składanie kwartałów z faktów XBRL (SEC EDGAR), TTM, wyceny, odczyt odpowiedzi SEC i baza.</summary>
public sealed class FundamentalsTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void FillGrossProfit_DerivesFromRevenueMinusCost_ReportedValueWins()
    {
        PeriodValue[] gross = [new(D(2026, 3, 31), 60, false)];
        PeriodValue[] revenue = [new(D(2026, 3, 31), 100, false), new(D(2026, 6, 30), 120, false), new(D(2026, 9, 30), 130, false)];
        PeriodValue[] cost = [new(D(2026, 3, 31), 50, false), new(D(2026, 6, 30), 70, false)];

        var result = FundamentalMetrics.FillGrossProfit(gross, revenue, cost);

        Assert.Equal(2, result.Count);
        Assert.Equal(new PeriodValue(D(2026, 3, 31), 60, false), result[0]);
        Assert.Equal(new PeriodValue(D(2026, 6, 30), 50, true), result[1]);
    }

    private static string F(string? start, string end, double value, string filed) =>
        "{" + (start is null ? string.Empty : $"\"start\":\"{start}\",") +
        $"\"end\":\"{end}\",\"val\":{value.ToString(CultureInfo.InvariantCulture)},\"accn\":\"x\",\"fy\":2025,\"fp\":\"Q3\",\"form\":\"10-Q\",\"filed\":\"{filed}\"}}";

    private static string Concept(string unit, params string[] facts) =>
        $"{{\"label\":\"x\",\"units\":{{\"{unit}\":[{string.Join(",", facts)}]}}}}";

    /// <summary>
    /// Spółka z rokiem obrotowym = kalendarzowym: przychody i EPS – kwartały 3-miesięczne i narastające, rok 2024 tylko
    /// w 10-K (Q4 wyliczany); przepływy – tylko narastająco; Q1 2024 skorygowany w raporcie z 2025 r.
    /// </summary>
    private const string Filed24 = "2024-11-01";
    private const string Filed10K = "2025-02-15";
    private const string Filed25 = "2025-11-01";

    private static readonly string Json = "{\"cik\":1234,\"entityName\":\"Test Corp\",\"facts\":{" +
        "\"dei\":{\"EntityCommonStockSharesOutstanding\":" + Concept("shares", F(null, "2025-10-20", 1000, Filed25)) + "}," +
        "\"us-gaap\":{" +
        "\"Revenues\":" + Concept("USD",
            F("2024-01-01", "2024-03-31", 100, "2024-05-01"),
            F("2024-04-01", "2024-06-30", 110, "2024-08-01"), F("2024-01-01", "2024-06-30", 210, "2024-08-01"),
            F("2024-07-01", "2024-09-30", 120, Filed24), F("2024-01-01", "2024-09-30", 330, Filed24),
            F("2024-01-01", "2024-12-31", 460, Filed10K),
            F("2025-01-01", "2025-03-31", 140, "2025-05-01"), F("2024-01-01", "2024-03-31", 101, "2025-05-01"),
            F("2025-04-01", "2025-06-30", 150, "2025-08-01"),
            F("2025-07-01", "2025-09-30", 160, Filed25)) + "," +
        "\"EarningsPerShareDiluted\":" + Concept("USD/shares",
            F("2024-01-01", "2024-03-31", 1.0, "2024-05-01"),
            F("2024-04-01", "2024-06-30", 1.1, "2024-08-01"),
            F("2024-07-01", "2024-09-30", 1.2, Filed24), F("2024-01-01", "2024-09-30", 3.3, Filed24),
            F("2024-01-01", "2024-12-31", 4.6, Filed10K),
            F("2025-01-01", "2025-03-31", 1.4, "2025-05-01"),
            F("2025-04-01", "2025-06-30", 1.5, "2025-08-01"),
            F("2025-07-01", "2025-09-30", 1.6, Filed25)) + "," +
        "\"NetCashProvidedByUsedInOperatingActivities\":" + Concept("USD",
            F("2024-01-01", "2024-03-31", 50, "2024-05-01"),
            F("2024-01-01", "2024-06-30", 90, "2024-08-01"),
            F("2024-01-01", "2024-09-30", 150, Filed24),
            F("2024-01-01", "2024-12-31", 200, Filed10K)) + "," +
        "\"OperatingIncomeLoss\":" + Concept("USD",
            F("2024-10-01", "2024-12-31", 20, Filed10K), F("2025-01-01", "2025-03-31", 20, "2025-05-01"),
            F("2025-04-01", "2025-06-30", 20, "2025-08-01"), F("2025-07-01", "2025-09-30", 20, Filed25)) + "," +
        "\"DepreciationDepletionAndAmortization\":" + Concept("USD",
            F("2024-10-01", "2024-12-31", 5, Filed10K), F("2025-01-01", "2025-03-31", 5, "2025-05-01"),
            F("2025-04-01", "2025-06-30", 5, "2025-08-01"), F("2025-07-01", "2025-09-30", 5, Filed25)) + "," +
        "\"CashAndCashEquivalentsAtCarryingValue\":" + Concept("USD",
            F(null, "2025-09-30", 200, Filed25), F(null, "2024-12-31", 999, Filed10K)) + "," +
        "\"LongTermDebt\":" + Concept("USD", F(null, "2025-09-30", 300, Filed25)) +
        "}}}";

    private static CompanySeries Series()
    {
        var result = SecEdgarClient.ParseCompanyFacts(Json);
        Assert.Null(result.Error);
        return result.Value!;
    }

    [Fact]
    public void Quarters_Q4FromAnnualMinusNineMonths_AndLatestFilingWins()
    {
        var revenue = Series()[FundamentalMetric.Revenue];

        Assert.Equal(
            [D(2024, 3, 31), D(2024, 6, 30), D(2024, 9, 30), D(2024, 12, 31), D(2025, 3, 31), D(2025, 6, 30), D(2025, 9, 30)],
            revenue.Select(v => v.End));
        Assert.Equal(101, revenue[0].Value); // korekta z raportu 2025 r.
        Assert.Equal(130, revenue[3].Value, 6);
        Assert.True(revenue[3].Derived);
        Assert.False(revenue[2].Derived);
    }

    [Fact]
    public void Quarters_CashFlowOnlyCumulative_IsSplitIntoQuarters()
    {
        var cfo = Series()[FundamentalMetric.OperatingCashFlow];

        Assert.Equal([50.0, 40.0, 60.0, 50.0], cfo.Select(v => v.Value));
        Assert.Equal([false, true, true, true], cfo.Select(v => v.Derived));
    }

    [Fact]
    public void Quarters_NonAdditiveMetric_IsNotDerived()
    {
        var facts = new List<XbrlFact>
        {
            new(D(2024, 1, 1), D(2024, 3, 31), 10, D(2024, 5, 1)),
            new(D(2024, 1, 1), D(2024, 6, 30), 11, D(2024, 8, 1)),
        };

        Assert.Single(FundamentalMetrics.Quarters(facts, additive: false));
        Assert.Equal(2, FundamentalMetrics.Quarters(facts).Count);
    }

    [Fact]
    public void Ttm_SumsFourQuarters_NullWhenMissing()
    {
        var series = Series();

        Assert.Equal(5.8, FundamentalAnalysis.Ttm(series, FundamentalMetric.EpsDiluted, D(2025, 9, 30))!.Value, 6);
        Assert.Equal(580, FundamentalAnalysis.Ttm(series, FundamentalMetric.Revenue, D(2025, 9, 30))!.Value, 6);
        Assert.Null(FundamentalAnalysis.Ttm(series, FundamentalMetric.Revenue, D(2024, 9, 30))); // tylko 3 kwartały
    }

    [Fact]
    public void Valuation_FromPriceAndLatestQuarter()
    {
        var valuation = FundamentalAnalysis.Valuation(Series(), D(2025, 11, 14), 58);

        Assert.Equal(D(2025, 9, 30), valuation.QuarterEnd);
        Assert.Equal(58_000, valuation.MarketCap!.Value, 6);
        Assert.Equal(10, valuation.Pe!.Value, 6);
        Assert.Equal(100, valuation.Ps!.Value, 6);
        Assert.Equal(58_100, valuation.EnterpriseValue!.Value, 6); // + dług 300 − gotówka 200
        Assert.Equal(581, valuation.EvEbitda!.Value, 6);           // EBITDA = 4 × (20 + 5)
        Assert.Null(valuation.Pb);                                 // brak kapitału własnego
        Assert.Null(valuation.DividendYield);
    }

    [Fact]
    public void Valuation_WithoutPrice_HasTtmButNoRatios()
    {
        var valuation = FundamentalAnalysis.Valuation(Series(), D(2025, 11, 14), null);

        Assert.Null(valuation.Pe);
        Assert.Null(valuation.MarketCap);
        Assert.Equal(5.8, valuation.EpsTtm!.Value, 6);
    }

    [Fact]
    public void QuarterRows_NewestFirst_WithGrowthAndPe()
    {
        var rows = FundamentalAnalysis.Quarters(Series(), end => end == D(2025, 9, 30) ? 58 : null);

        var latest = rows[0];
        Assert.Equal(D(2025, 9, 30), latest.End);
        Assert.Equal(160.0 / 120 - 1, latest.RevenueYoY!.Value, 6);
        Assert.Equal(10, latest.Pe!.Value, 6);
        Assert.Equal(20.0 / 160, latest.OperatingMargin!.Value, 6);
        Assert.True(rows.Single(r => r.End == D(2024, 12, 31)).Derived);
        Assert.Null(rows[1].Pe); // brak ceny
    }

    [Fact]
    public void ParseTickers_NormalizesClassShares()
    {
        const string json = "{\"0\":{\"cik_str\":320193,\"ticker\":\"AAPL\",\"title\":\"Apple Inc.\"}," +
                            "\"1\":{\"cik_str\":1067983,\"ticker\":\"BRK-B\",\"title\":\"BERKSHIRE HATHAWAY INC\"}}";

        var map = SecEdgarClient.ParseTickers(json).Value!;

        Assert.Equal(320193, map["AAPL"].Cik);
        Assert.Equal(1067983, map[SecEdgarClient.NormalizeTicker("brk b")].Cik);
        Assert.Equal("https://data.sec.gov/api/xbrl/companyfacts/CIK0000320193.json", SecEdgarClient.CompanyFactsUrl(320193).ToString());
    }

    [Fact]
    public void Store_RoundTripsSeriesAndCompany()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fund-{Guid.NewGuid():N}.db");
        try
        {
            var store = new FundamentalsStore(path);
            store.SaveCompany("TEST", 1234, "Test Corp");
            Assert.Null(store.GetCompany("TEST")!.UpdatedAt);

            var series = Series();
            var saved = store.ReplaceValues("TEST", series, DateTimeOffset.UtcNow);
            var read = store.ReadSeries("TEST");

            Assert.Equal(series.All.Values.Sum(v => v.Count), saved);
            Assert.Equal(series[FundamentalMetric.Revenue], read[FundamentalMetric.Revenue]);
            Assert.NotNull(store.GetCompany("TEST")!.UpdatedAt);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
