namespace MarketProfile.Core.Tests;

/// <summary>
/// Testy podziału długiej luki w danych na ticki, świece 1-min i ticki z minuty powrotu danych
/// (przypadek z 25.11.2026: luka 17:36:37–20:52:15, ticki pobrane tylko do ~18:11).
/// </summary>
public sealed class GapFillPlanTests
{
    private static DateTimeOffset At(int h, int m, int s) => new(2026, 11, 25, h, m, s, TimeSpan.Zero);

    [Fact]
    public void LongGap_TicksCutToWholeMinute_BarsInMiddle_TailFromLastMinute()
    {
        var plan = GapFillPlan.ForIncompleteTicks(At(16, 36, 37), At(19, 52, 15), At(17, 11, 42));

        Assert.Equal(At(17, 11, 0), plan.TicksBefore); // niepełna minuta 17:11 odcięta – idzie ze świecy
        Assert.Equal(At(17, 11, 0), plan.BarsFrom);
        Assert.Equal(At(19, 52, 0), plan.BarsTo);      // minuta 19:52 – częściowo na żywo, bez świecy
        Assert.Equal(At(19, 52, 0), plan.TailFrom);
        Assert.True(plan.HasBars);
    }

    [Fact]
    public void NoTicksFetched_BarsStartAfterMinuteOfLastLiveTrade()
    {
        var plan = GapFillPlan.ForIncompleteTicks(At(16, 36, 37), At(19, 52, 15), lastFetchedTick: null);

        Assert.Equal(At(16, 37, 0), plan.BarsFrom); // minuta 16:36 przyszła już (w części) na żywo
        Assert.Equal(At(16, 37, 0), plan.TicksBefore);
        Assert.Equal(At(19, 52, 0), plan.BarsTo);
    }

    [Fact]
    public void FetchedTicksInLiveMinute_NeverStartBarsBeforeFirstWholeMinute()
    {
        // Ostatni pobrany tick w tej samej minucie co ostatni tick na żywo.
        var plan = GapFillPlan.ForIncompleteTicks(At(16, 36, 37), At(19, 52, 15), At(16, 36, 50));

        Assert.Equal(At(16, 37, 0), plan.BarsFrom);
        Assert.Equal(At(16, 37, 0), plan.TicksBefore);
    }

    [Fact]
    public void ShortGap_NoWholeMinutes_ContinuesWithTicks()
    {
        var plan = GapFillPlan.ForIncompleteTicks(At(16, 36, 37), At(16, 37, 20), At(16, 37, 5));

        Assert.False(plan.HasBars);
        Assert.Equal(DateTimeOffset.MaxValue, plan.TicksBefore); // pobrane ticki zostają w całości
        Assert.Equal(At(16, 37, 6), plan.TailFrom);
    }

    [Fact]
    public void MinuteStart_TruncatesToUtcMinute()
    {
        var local = new DateTimeOffset(2026, 11, 25, 18, 11, 42, TimeSpan.FromHours(1));
        Assert.Equal(At(17, 11, 0), GapFillPlan.MinuteStart(local));
    }
}
