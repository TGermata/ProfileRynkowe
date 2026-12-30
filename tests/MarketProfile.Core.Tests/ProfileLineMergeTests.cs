namespace MarketProfile.Core.Tests;

/// <summary>Dodawanie linii poziomów profilu bez duplikatów (menu profilu i słabe poziomy).</summary>
public sealed class ProfileLineMergeTests
{
    private static readonly SessionDefinition DaySession = new() { Name = SessionNames.Day, Start = new(9, 30), End = new(16, 0) };
    private static readonly SessionDefinition NightSession = new() { Name = SessionNames.Night, Start = new(18, 0), End = new(9, 30) };
    private static readonly DateOnly Date = new(2026, 12, 1);
    private const string High = "HIGH_01.12.2026";
    private const string WeakHigh = "WEAK_HIGH_01.12.2026";

    private static readonly ProfileSnapshot Night = Profile(NightSession, 90, 108);
    private static readonly ProfileSnapshot Day = Profile(DaySession, 100, 110);

    private static ProfileSnapshot Profile(SessionDefinition session, decimal low, decimal high)
    {
        var start = (session == NightSession ? Date.AddDays(-1) : Date).ToDateTime(session.Start);
        return new ProfileSnapshot
        {
            Session = session,
            TradingDate = Date,
            SessionStart = start,
            SessionEnd = start.AddHours(6.5),
            PartStart = start,
            RowHeight = 1m,
            Levels = [new PriceLevel(low, [0], 0)],
            Periods = [],
            High = high,
            Low = low,
            Poc = low + 2,
        };
    }

    private static PriceLine Line(string label, decimal price, ProfileSnapshot? source = null) =>
        new() { Label = label, Price = price, SourceStart = source?.PartStart };

    private static PriceLine Alert(string label, decimal price) => Line(label, price, Day) with { Alert = new PriceAlert() };

    private static IReadOnlyList<PriceLine> Add(IReadOnlyList<PriceLine> existing, PriceLine line, ProfileSnapshot? profile = null) =>
        ProfileLineMerge.Add(existing, [line], profile ?? Day, [Night, Day]);

    [Fact]
    public void Same_price_keeps_the_existing_line_and_list()
    {
        PriceLine[] existing = [Line(High, 110, Day) with { Color = "#123456", IsLocked = true }];

        Assert.Same(existing, Add(existing, Line(High, 110, Day)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Other_price_is_replaced_also_when_locked(bool locked, bool withSource)
    {
        var old = Line(High, 107.5m, withSource ? Day : null) with { IsLocked = locked };

        var line = Assert.Single(Add([old], Line(High, 110, Day)));

        Assert.Equal(110m, line.Price);
    }

    [Fact]
    public void Alert_stays_and_blocks_only_its_own_price()
    {
        var elsewhere = Alert(High, 107.5m);
        Assert.Equal([107.5m, 110m], Add([elsewhere], Line(High, 110, Day)).Select(l => l.Price));

        PriceLine[] here = [Alert(High, 110)];
        Assert.Same(here, Add(here, Line(WeakHigh, 110, Day))); // także bez zmiany opisu
    }

    [Fact]
    public void Weak_label_is_taken_over_but_never_lost()
    {
        var old = Line(High, 110, Day);
        var weak = Assert.Single(Add([old], Line(WeakHigh, 110, Day)));
        Assert.Equal((old.Id, WeakHigh), (weak.Id, weak.Label));

        PriceLine[] existing = [weak];
        Assert.Same(existing, Add(existing, Line(High, 110, Day)));
    }

    [Fact]
    public void Existing_duplicates_are_reduced_to_one()
    {
        var kept = Line(High, 110);

        var line = Assert.Single(Add([Line(High, 107.5m), kept, Line(WeakHigh, 110), Line(High, 109)], Line(High, 110, Day)));

        Assert.Equal(kept.Id, line.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Night_and_day_of_the_same_date_keep_their_own_lines(bool withSource)
    {
        var night = Line(High, 108, withSource ? Night : null);
        var day = Line(High, 110, withSource ? Day : null);

        Assert.Equal([108m, 110m], Add([night], Line(High, 110, Day)).Select(l => l.Price));
        Assert.Equal([110m, 108m], Add([day], Line(High, 108, Night), Night).Select(l => l.Price));
    }

    [Fact]
    public void Old_weak_line_belongs_to_the_day_not_to_the_night()
    {
        var weak = Line(WeakHigh, 109);

        Assert.Equal(2, Add([weak], Line(High, 108, Night), Night).Count);
        Assert.Single(Add([weak], Line(High, 110, Day)));
    }

    [Fact]
    public void Parts_of_a_split_profile_keep_their_own_lines()
    {
        var second = Day with { PartStart = Day.PartStart.AddHours(2), FirstPeriod = 4, High = 106 };
        ProfileSnapshot[] profiles = [Day, second];
        foreach (var source in (ProfileSnapshot?[])[Day, null])
        {
            var lines = ProfileLineMerge.Add([Line(High, 110, source)], [Line(High, 106, second)], second, profiles);
            Assert.Equal([110m, 106m], lines.Select(l => l.Price));
        }
    }

    [Fact]
    public void Other_levels_dates_and_manual_lines_stay()
    {
        PriceLine[] others = [Line("LOW_01.12.2026", 99, Day), Line("HIGH_30.11.2026", 107), Line("", 107), Line("moja linia", 107),
            Line("WEAK_PROFILE_01.12.2026", 109)];

        var result = Add(others, Line(High, 110, Day));

        Assert.Equal(others, result.Take(others.Length));
        Assert.Equal(others.Length + 1, result.Count);
    }

    [Fact]
    public void AddWeak_relabels_the_same_price_and_removes_nothing()
    {
        var old = Line(High, 110);
        var (lines, added) = ProfileLineMerge.AddWeak([old, Line(High, 107)], [Line(WeakHigh, 110, Day)]);
        Assert.Equal(0, added);
        Assert.Equal([WeakHigh, High], lines.Select(l => l.Label));
        Assert.Equal(old.Id, lines[0].Id);
        Assert.Equal([LabelPosition.Left, LabelPosition.Right], lines.Select(l => l.LabelPosition)); // opis WEAK_… po lewej

        (lines, added) = ProfileLineMerge.AddWeak([Line(High, 107)], [Line(WeakHigh, 110, Day)]);
        Assert.Equal((1, 2), (added, lines.Count));

        PriceLine[] present = [Alert(High, 110), Line("WEAK_PROFILE_01.12.2026", 109)];
        Assert.Same(present, ProfileLineMerge.AddWeak(present, [Line(WeakHigh, 110, Day), Line("WEAK_PROFILE_01.12.2026", 109, Day)]).Lines);

        // Szczyt nocy na tej samej cenie to inny poziom.
        Assert.Equal(1, ProfileLineMerge.AddWeak([Line(High, 110, Night)], [Line(WeakHigh, 110, Day)]).Added);
    }
}
