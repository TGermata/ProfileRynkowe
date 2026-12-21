using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Tests;

/// <summary>Formuły serii zakładki „Zmienność”: parser, wyliczanie na wspólnych datach, normalizacja.</summary>
public sealed class SeriesFormulaTests
{
    private static DateTimeOffset D(int day) => new(2026, 12, day, 0, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<SeriesPoint> Series(params (int Day, double Value)[] points) =>
        [.. points.Select(p => new SeriesPoint(D(p.Day), p.Value))];

    private static double Value(string formula) =>
        SeriesFormula.Parse(formula).Evaluate(new Dictionary<string, IReadOnlyList<SeriesPoint>>
        {
            ["VIX"] = Series((1, 20)),
            ["VIX3M"] = Series((1, 25)),
            ["VVIX"] = Series((1, 100)),
        }).Single().Value;

    [Theory]
    [InlineData("VIX/VIX3M", 0.8)]
    [InlineData("vix * vix3m", 500)]
    [InlineData("VIX + VIX3M * 2", 70)]
    [InlineData("(VIX + VIX3M) * 2", 90)]
    [InlineData("-VIX + 30", 10)]
    [InlineData("VVIX / VIX - 1", 4)]
    [InlineData("(VIX3M - VIX) / VIX * 100", 25)]
    [InlineData("VIX * 0,5", 10)]
    [InlineData("VIX", 20)]
    public void Wylicza_ZKolejnosciaDzialan(string formula, double expected) =>
        Assert.Equal(expected, Value(formula), 9);

    [Theory]
    [InlineData("", 0)]
    [InlineData("VIX/", 4)]
    [InlineData("(VIX", 0)]
    [InlineData("VIX)", 3)]
    [InlineData("VIX/ABC", 4)]
    [InlineData("VIX % 2", 4)]
    public void Bledy_ZPozycja(string formula, int position)
    {
        var ex = Assert.Throws<SeriesFormulaException>(() => SeriesFormula.Parse(formula));
        Assert.Equal(position, ex.Position);
        Assert.Null(SeriesFormula.TryParse(formula, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Symbole_IWspolneDaty_IPominiecieDzieleniaPrzezZero()
    {
        var formula = SeriesFormula.Parse("VIX / VIX3M");
        Assert.Equal(["VIX", "VIX3M"], formula.Symbols.Order());
        Assert.False(formula.IsSymbol);
        Assert.True(SeriesFormula.Parse(" vix ").IsSymbol);

        var result = formula.Evaluate(new Dictionary<string, IReadOnlyList<SeriesPoint>>
        {
            ["VIX"] = Series((1, 20), (2, 22), (3, 24), (5, 30)),
            ["VIX3M"] = Series((2, 20), (3, 0), (4, 25), (5, 25)),
        });

        Assert.Equal([new SeriesPoint(D(2), 1.1), new SeriesPoint(D(5), 1.2)], result);
    }

    [Fact]
    public void BrakDanychSymbolu_PustaSeria() =>
        Assert.Empty(SeriesFormula.Parse("VIX/VVIX").Evaluate(new Dictionary<string, IReadOnlyList<SeriesPoint>>
        {
            ["VIX"] = Series((1, 20)),
        }));

    [Fact]
    public void Normalizacja_OdPunktuBazowego()
    {
        var normalized = SeriesFormula.Normalize(Series((1, 20), (2, 25), (3, 15)), 1);
        Assert.Equal([-20, 0, -40], normalized.Select(p => Math.Round(p.Value, 9)));
        Assert.Empty(SeriesFormula.Normalize(Series((1, 0), (2, 5))));
    }
}
