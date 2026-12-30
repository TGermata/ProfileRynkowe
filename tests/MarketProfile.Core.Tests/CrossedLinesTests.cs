namespace MarketProfile.Core.Tests;

/// <summary>Linie poziomów profilu przecięte przez nowszy profil (menu wykresu TPO).</summary>
public sealed class CrossedLinesTests
{
    private static readonly SessionDefinition Day = new() { Name = SessionNames.Day, Start = new(9, 30), End = new(16, 0) };
    private static readonly SessionDefinition Night = new() { Name = SessionNames.Night, Start = new(18, 0), End = new(9, 30) };
    private static readonly DateOnly D1 = new(2026, 12, 1);
    private static readonly DateOnly D2 = new(2026, 12, 2);
    private static readonly DateOnly D3 = new(2026, 12, 3);

    /// <summary>Profil o wierszu 1.00 i ticku 0.25; noc zaczyna się dzień przed datą handlową.</summary>
    private static ProfileSnapshot Profile(SessionDefinition session, DateOnly date, decimal low, decimal high)
    {
        var start = (session == Night ? date.AddDays(-1) : date).ToDateTime(session.Start);
        return new ProfileSnapshot
        {
            Session = session,
            TradingDate = date,
            SessionStart = start,
            SessionEnd = start.AddHours(6.5),
            PartStart = start,
            RowHeight = 1m,
            TickSize = 0.25m,
            Levels = [new PriceLevel(low, [0], 0)],
            Periods = [],
            High = high,
            Low = low,
            Poc = low,
        };
    }

    private static PriceLine Line(string label, decimal price) => new() { Label = label, Price = price };

    private static bool IsCrossed(PriceLine line, int margin, params ProfileSnapshot[] profiles) =>
        CrossedLines.Find([line], profiles, profiles, margin).Crossed.Count == 1;

    [Theory]
    [InlineData(100, 106, 1, true)]        // dokładnie margines nad poziomem
    [InlineData(100, 105.75, 1, false)]    // tick mniej
    [InlineData(104, 110, 1, true)]        // dokładnie margines pod poziomem
    [InlineData(104.25, 110, 1, false)]
    [InlineData(100, 106, 2, false)]       // większy margines z ustawień
    [InlineData(100, 105.25, 0, true)]     // margines 0 – wystarczy tick
    [InlineData(100, 105, 0, false)]       // samo dotknięcie
    [InlineData(107, 110, 1, false)]       // luka ponad poziomem
    public void Newer_profile_needs_prices_on_both_sides_by_the_margin(double low, double high, int margin, bool expected) =>
        Assert.Equal(expected, IsCrossed(Line("HIGH_01.12.2026", 105), margin,
            Profile(Day, D1, 100, 105), Profile(Day, D2, (decimal)low, (decimal)high)));

    [Fact]
    public void Older_and_source_profiles_do_not_cross()
    {
        var older = Profile(Day, D1, 90, 120);
        var source = Profile(Day, D2, 100, 110);

        Assert.False(IsCrossed(Line("HB_02.12.2026", 105), 1, older, source));
        Assert.True(IsCrossed(Line("HB_02.12.2026", 105), 1, older, source, Profile(Day, D3, 100, 110)));
    }

    [Fact]
    public void Night_and_day_of_the_same_date_are_told_apart_by_price()
    {
        var night = Profile(Night, D1, 100, 110);
        var day = Profile(Day, D1, 95, 115);
        Assert.True(IsCrossed(Line("HIGH_01.12.2026", 110), 1, night, day)); // szczyt nocy, dzień go przeciął

        var wideNight = Profile(Night, D1, 90, 120);
        Assert.False(IsCrossed(Line("HIGH_01.12.2026", 115), 1, wideNight, day)); // szczyt dnia, noc była wcześniej
    }

    [Fact]
    public void Only_cash_sessions_cross_levels()
    {
        var day = Profile(Day, D1, 100, 110);
        var nextNight = Profile(Night, D2, 90, 120);
        Assert.False(IsCrossed(Line("HIGH_01.12.2026", 110), 1, day, nextNight));
        Assert.True(IsCrossed(Line("HIGH_01.12.2026", 110), 1, day, nextNight, Profile(Day, D2, 100, 112)));

        // Linia nocna: przecina ją dopiero sesja kasowa.
        var night = Profile(Night, D1, 95, 115);
        Assert.False(IsCrossed(Line("HIGH_01.12.2026", 115), 1, night, day, nextNight));
        Assert.True(IsCrossed(Line("LOW_01.12.2026", 95), 1, night, Profile(Day, D1, 90, 110)));
    }

    [Fact]
    public void Level_of_a_split_part_is_matched_to_its_session()
    {
        var night = Profile(Night, D1, 100, 110);
        var part = night with { High = 107 };
        var day = Profile(Day, D1, 95, 115);

        var result = CrossedLines.Find([Line("HIGH_01.12.2026", 107)], [night, day], [part, night with { Low = 103 }, day], 1);

        Assert.Single(result.Crossed);
    }

    [Fact]
    public void Weak_level_belongs_to_the_day_session()
    {
        var night = Profile(Night, D1, 100, 110);
        var day = Profile(Day, D1, 95, 115);

        Assert.False(IsCrossed(Line("WEAK_HIGH_01.12.2026", 110), 1, night, day));
        Assert.True(IsCrossed(Line("WEAK_HIGH_01.12.2026", 110), 1, night, day, Profile(Day, D2, 100, 112)));
    }

    [Fact]
    public void Unknown_source_uses_only_later_trading_dates()
    {
        var line = Line("POC_01.12.2026", 105);

        Assert.False(IsCrossed(line, 1, Profile(Day, D1, 90, 120))); // linia przesunięta – ta sama data nie wystarcza
        Assert.True(IsCrossed(line, 1, Profile(Day, D2, 90, 120)));  // profil źródłowy niewczytany
    }

    [Fact]
    public void Manual_and_alert_lines_stay_and_locked_ones_are_found()
    {
        var locked = Line("LOW_01.12.2026", 105) with { IsLocked = true };
        var alert = Line("LOW_01.12.2026", 105) with { Alert = new PriceAlert() };
        ProfileSnapshot[] profiles = [Profile(Day, D1, 105, 110), Profile(Day, D2, 90, 120)];

        var result = CrossedLines.Find([Line("", 105), locked, alert, Line("moja linia", 105)], profiles, profiles, 1);

        Assert.Equal(locked.Id, Assert.Single(result.Crossed).Id);
        Assert.Equal(2, result.Undated);
        Assert.Equal(1, result.Alerts);
    }

    [Theory]
    [InlineData("HIGH_31.02.2026")]
    [InlineData("HIGH_01.12.2026 test")]
    [InlineData("ONH_01.12.2026")]
    [InlineData(null)]
    public void Other_labels_have_no_source_profile(string? label) => Assert.Null(CrossedLines.ParseLabel(label));
}
