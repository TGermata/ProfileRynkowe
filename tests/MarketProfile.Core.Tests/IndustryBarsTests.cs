using MarketProfile.Core.Fundamentals;

namespace MarketProfile.Core.Tests;

/// <summary>Fundamenty – wykres słupkowy „Branża”: czołówka, wybrana spółka, mediana i pominięte spółki.</summary>
public sealed class IndustryBarsTests
{
    /// <summary>12 spółek od największej (przychody 1200…100); marża netto = −0,05 … 0,50; spółka 7 bez R&D.</summary>
    private static List<PeerCompany> Peers() =>
    [
        .. Enumerable.Range(1, 12).Select(i => new PeerCompany(i, $"P{i}", (13 - i) * 100, null, null, null,
            NetMargin: i == 12 ? -0.05 : i * 0.04, RndShare: i == 7 ? null : 0.1)),
    ];

    [Fact]
    public void Bars_TopTenPlusCompanyAndMedian_SortedDescending()
    {
        var result = IndustryComparison.Bars(Peers(), cik: 12, IndustryMetric.NetMargin);
        Assert.Equal(12, result.Bars.Count); // 10 największych + wybrana (12., spoza czołówki) + mediana
        Assert.Equal(0, result.SkippedWithoutData);
        Assert.Equal(result.Bars.Select(b => b.Value).OrderDescending(), result.Bars.Select(b => b.Value));
        Assert.Equal(IndustryBarKind.Company, result.Bars[^1].Kind);
        Assert.Equal(-0.05, result.Bars[^1].Value, 9);
        Assert.DoesNotContain(result.Bars, b => b.Name == "P11");

        var median = Assert.Single(result.Bars, b => b.Kind == IndustryBarKind.Median);
        Assert.Equal(0.22, median.Value, 9); // mediana z całej branży (12 spółek): (0.20 + 0.24) / 2
    }

    [Fact]
    public void Bars_SkipsCompaniesWithoutValue()
    {
        var result = IndustryComparison.Bars(Peers(), cik: 1, IndustryMetric.Rnd);
        Assert.Equal(1, result.SkippedWithoutData);
        Assert.DoesNotContain(result.Bars, b => b.Name == "P7");
        Assert.Equal(IndustryBarKind.Company, Assert.Single(result.Bars, b => b.Name == "P1").Kind);
        Assert.Equal(11, result.Bars.Count); // P1 + 10 kolejnych (P2–P11) bez P7 bez R&D + mediana

        Assert.Empty(IndustryComparison.Bars(Peers(), cik: 1, IndustryMetric.GrossMargin).Bars);
        Assert.Equal(12, IndustryComparison.Bars(Peers(), cik: 1, IndustryMetric.GrossMargin).SkippedWithoutData);
    }

    [Fact]
    public void Stats_HaveMetricsInTableOrder()
    {
        var stats = IndustryComparison.Stats(Peers(), cik: 1);
        Assert.Equal(IndustryComparison.StatMetrics, stats.Select(s => s.Metric));
        Assert.Equal("Marża netto", stats.Single(s => s.Metric == IndustryMetric.NetMargin).Name);
    }

    [Fact]
    public void FromSeries_UsesFiscalQuarterNearestCalendarQuarter()
    {
        static PeriodValue V(int y, int m, int d, double value, bool derived = false) => new(new DateOnly(y, m, d), value, derived);
        var series = new CompanySeries(new Dictionary<FundamentalMetric, IReadOnlyList<PeriodValue>>
        {
            [FundamentalMetric.Revenue] = [V(2025, 9, 27, 100), V(2026, 6, 27, 110), V(2026, 9, 26, 120, derived: true)],
            [FundamentalMetric.GrossProfit] = [V(2026, 9, 26, 48)],
            [FundamentalMetric.NetIncome] = [V(2026, 9, 26, 30)],
        });

        var own = IndustryComparison.FromSeries(320193, "Apple Inc.", series, 2026, 3)!;
        Assert.Equal(120, own.Revenue);
        Assert.Equal(0.2, own.RevenueYoY!.Value, 9);
        Assert.Equal(0.4, own.GrossMargin!.Value, 9);
        Assert.Equal(0.25, own.NetMargin!.Value, 9);
        Assert.Null(own.OperatingMargin);
        Assert.Null(IndustryComparison.FromSeries(1, "X", series, 2025, 1)); // brak kwartału w pobliżu 31.03.2025
    }

    [Fact]
    public void Bars_OnlyRestrictsTopToGivenCiks_MedianStaysWholeIndustry()
    {
        var only = new HashSet<long> { 2, 4, 6 };
        var result = IndustryComparison.Bars(Peers(), cik: 12, IndustryMetric.NetMargin, only: only);
        Assert.Equal(new[] { "P12", "P2", "P4", "P6", "Mediana branży" }.Order(), result.Bars.Select(b => b.Name).Order());
        Assert.Equal(0.22, result.Bars.Single(b => b.Kind == IndustryBarKind.Median).Value, 9);
    }

    [Fact]
    public void TopListed_TakesLargestListed_WithoutExcludedCompany()
    {
        var tickers = Enumerable.Range(1, 12).Where(i => i != 3).ToDictionary(i => (long)i, i => $"T{i}");
        var top = IndustryComparison.TopListed(Peers(), tickers, excludeCik: 1, count: 4);
        Assert.Equal(["T2", "T4", "T5", "T6"], top.Select(p => p.Ticker).ToArray()); // bez 1 (wybrana) i 3 (nienotowana)
        Assert.Equal([1, 2, 3, 4], top.Select(p => p.Rank).ToArray());
    }

    private static IReadOnlyList<double?> Ratios(double? roe, double? debt = null)
    {
        var values = new double?[FundamentalRatios.All.Count];
        values[Index("ROE")] = roe;
        values[Index("DLUG_KAPITAL")] = debt;
        return values;
    }

    private static int Index(string symbol) => FundamentalRatios.All.ToList().FindIndex(r => r.Symbol == symbol);

    [Fact]
    public void PeerRatios_MedianRankAndPercentile()
    {
        IReadOnlyList<IReadOnlyList<double?>> peers = [Ratios(0.10), Ratios(0.30), Ratios(null), Ratios(0.20)];
        var stats = IndustryComparison.PeerRatios(Ratios(0.25), peers);
        Assert.Equal(FundamentalRatios.All.Count, stats.Count);

        var roe = stats[Index("ROE")];
        Assert.Equal(0.20, roe.Median!.Value, 9);
        Assert.Equal(2, roe.Rank);              // za 0,30
        Assert.Equal(3, roe.Count);             // konkurent bez ROE pominięty
        Assert.Equal(2.0 / 3, roe.Percentile!.Value, 9);

        var debt = stats[Index("DLUG_KAPITAL")];
        Assert.Null(debt.Company);
        Assert.Null(debt.Rank);
        Assert.Null(debt.Median);
    }

    [Fact]
    public void RatioBars_PeersCompanyAndPeerMedian_Sorted()
    {
        IReadOnlyList<(string, IReadOnlyList<double?>)> peers = [("A", Ratios(0.10)), ("B", Ratios(0.30)), ("C", Ratios(null))];
        var result = IndustryComparison.RatioBars("X", Ratios(0.50), peers, Index("ROE"));
        Assert.Equal(["X", "B", "Mediana konkurentów", "A"], result.Bars.Select(b => b.Name).ToArray());
        Assert.Equal(0.20, result.Bars[2].Value, 9);                // mediana konkurentów, bez wybranej spółki
        Assert.Equal(IndustryBarKind.Company, result.Bars[0].Kind);
        Assert.Equal(1, result.SkippedWithoutData);
    }
}
