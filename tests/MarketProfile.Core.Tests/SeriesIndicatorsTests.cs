using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Tests;

/// <summary>Wskaźniki podwykresu zakładki „Zmienność”: SMA, EMA, z-score, percentyl, RSI, ROC.</summary>
public sealed class SeriesIndicatorsTests
{
    private static IReadOnlyList<SeriesPoint> Series(params double[] values) =>
        [.. values.Select((v, i) => new SeriesPoint(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(i), v))];

    private static double[] Values(IReadOnlyList<SeriesPoint> points) => [.. points.Select(p => Math.Round(p.Value, 6))];

    [Fact]
    public void Sma_OdPelnegoOkresu() =>
        Assert.Equal([2, 3, 4], Values(SeriesIndicators.Sma(Series(1, 2, 3, 4, 5), 3)));

    [Fact]
    public void Ema_StartOdSma()
    {
        // k = 2/(3+1) = 0,5; start = SMA(1,2,3) = 2; potem 2 + (4-2)*0,5 = 3; 3 + (5-3)*0,5 = 4.
        Assert.Equal([2, 3, 4], Values(SeriesIndicators.Ema(Series(1, 2, 3, 4, 5), 3)));
    }

    [Fact]
    public void ZScore_OdchylenieOdSredniej()
    {
        // Okno 2,4,6: średnia 4, σ = √(8/3) ≈ 1,632993 → (6-4)/σ ≈ 1,224745.
        var z = SeriesIndicators.ZScore(Series(2, 4, 6), 3);
        Assert.Equal([1.224745], Values(z));
        Assert.Empty(SeriesIndicators.ZScore(Series(5, 5, 5), 3)); // σ = 0
    }

    [Fact]
    public void Percentyl_IleWartosciNieWiekszych() =>
        Assert.Equal([100, 25], Values(SeriesIndicators.Percentile(Series(1, 3, 2, 4, 1), 4)));

    [Fact]
    public void Rsi_Wilder()
    {
        Assert.Equal([100], Values(SeriesIndicators.Rsi(Series(1, 2, 3), 2)));      // same wzrosty
        Assert.Equal([0], Values(SeriesIndicators.Rsi(Series(3, 2, 1), 2)));        // same spadki
        // Zmiany +1, −1: średnie 0,5 i 0,5 → RSI 50; potem +2: gain (0,5+2)/2 = 1,25, loss 0,25 → 83,333333.
        Assert.Equal([50, 83.333333], Values(SeriesIndicators.Rsi(Series(1, 2, 1, 3), 2)));
    }

    [Fact]
    public void Roc_ZmianaProcentowa() =>
        Assert.Equal([100, 50], Values(SeriesIndicators.Roc(Series(10, 20, 30), 1)));

    [Fact]
    public void ZaKrotkaSeria_Pusto()
    {
        Assert.Empty(SeriesIndicators.Sma(Series(1, 2), 3));
        Assert.Empty(SeriesIndicators.Ema(Series(1, 2), 3));
        Assert.Empty(SeriesIndicators.Rsi(Series(1, 2), 2));
        Assert.Same(Series(1).GetType(), SeriesIndicators.Compute(IndicatorKind.Formula, Series(1), 5).GetType());
        Assert.Equal("RSI(14) VIX", SeriesIndicators.Label(IndicatorKind.Rsi, "VIX", 14));
    }
}
