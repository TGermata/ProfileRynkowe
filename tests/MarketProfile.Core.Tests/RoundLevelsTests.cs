namespace MarketProfile.Core.Tests;

/// <summary>Równe poziomy cenowe (wielokrotności kroku instrumentu).</summary>
public sealed class RoundLevelsTests
{
    [Fact]
    public void Between_IncludesBothEnds_AndMarksEveryTenthAsMajor()
    {
        var levels = RoundLevels.Between(7800m, 8100m, 100m).ToList();

        Assert.Equal([new(7800m, false), new(7900m, false), new(8000m, true), new(8100m, false)], levels);
    }

    [Fact]
    public void Between_RangeBetweenLevels_IsEmpty() => Assert.Empty(RoundLevels.Between(7601m, 7699.75m, 100m));

    [Fact]
    public void Between_StepOne_MarksTens() =>
        Assert.Equal([70m], RoundLevels.Between(65.5m, 74.2m, 1m).Where(l => l.IsMajor).Select(l => l.Price));

    [Fact]
    public void Between_SmallStep_HasExactPrices()
    {
        var levels = RoundLevels.Between(1.07m, 1.21m, 0.01m).ToList();

        Assert.Equal(15, levels.Count);
        Assert.Equal(1.21m, levels[^1].Price);
        Assert.Equal([1.10m, 1.20m], levels.Where(l => l.IsMajor).Select(l => l.Price));
    }

    [Fact]
    public void Between_NegativePricesAndZero()
    {
        var levels = RoundLevels.Between(-11m, 1m, 1m).ToList();

        Assert.Equal(-11m, levels[0].Price);
        Assert.Equal([-10m, 0m], levels.Where(l => l.IsMajor).Select(l => l.Price));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void StepNotPositive_GivesNoLevels(int step)
    {
        Assert.Empty(RoundLevels.Between(7000m, 8000m, step));
        Assert.Empty(RoundLevels.Visible(7000m, 8000m, step, 1000));
    }

    [Theory]
    [InlineData(240, 11, 2)] // co 24 px – wszystkie
    [InlineData(239, 2, 2)]  // gęściej – tylko 7000 i 8000
    [InlineData(24, 2, 2)]   // główne co 24 px
    [InlineData(23, 0, 0)]   // i główne za gęsto
    public void Visible_DependsOnSpacing(double heightPx, int count, int majors)
    {
        var levels = RoundLevels.Visible(7000m, 8000m, 100m, heightPx).ToList();

        Assert.Equal(count, levels.Count);
        Assert.Equal(majors, levels.Count(l => l.IsMajor));
    }

    [Fact]
    public void Visible_EmptyRange_GivesNoLevels() => Assert.Empty(RoundLevels.Visible(7000m, 7000m, 100m, 500));
}
