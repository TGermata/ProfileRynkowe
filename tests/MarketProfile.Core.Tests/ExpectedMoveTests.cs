using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Tests;

/// <summary>Oczekiwany ruch dzienny z VIX (VIX/16).</summary>
public sealed class ExpectedMoveTests
{
    [Fact]
    public void Vix16_ProcentIPunkty()
    {
        Assert.Equal(1.4m, ExpectedMove.DailyPercent(22.4m));
        Assert.Equal(101.696m, ExpectedMove.DailyPoints(7264m, 22.4m));
        Assert.Equal(0m, ExpectedMove.DailyPoints(7264m, 0m));
    }
}
