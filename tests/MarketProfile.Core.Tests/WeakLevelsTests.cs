using MarketProfile.DataFeed.Storage;

namespace MarketProfile.Core.Tests;

/// <summary>Słabe poziomy: WEAK_HIGH / WEAK_LOW, WEAK_PROFILE, unieważnianie przez późniejszą cenę i zapis w bazie.</summary>
public sealed class WeakLevelsTests
{
    private static readonly SessionDefinition Day = new() { Name = SessionNames.Day, Start = new(9, 30), End = new(16, 0) };
    private static readonly SessionDefinition Night = new() { Name = SessionNames.Night, Start = new(18, 0), End = new(9, 30) };
    private static readonly WeakLevelRules Rules = new(ExtremeRows: 2, ProfileRows: 2, CrossRows: 2);

    /// <summary>Profil z okresów (Low, High); wiersz = 1.00, okres = 30 min od początku sesji.</summary>
    private static ProfileSnapshot Profile(SessionDefinition session, DateOnly date, params (decimal Low, decimal High)[] periods)
    {
        var start = date.ToDateTime(session.Start);
        return new ProfileSnapshot
        {
            Session = session,
            TradingDate = date,
            SessionStart = start,
            SessionEnd = start.AddHours(6.5),
            RowHeight = 1m,
            TickSize = 0.25m,
            Levels = [new PriceLevel(periods.Min(p => p.Low), [0], 0)],
            Periods = [.. periods.Select((p, i) => new TpoPeriod(i, start.AddMinutes(30 * i), start.AddMinutes(30 * (i + 1)), p.High, p.Low))],
            High = periods.Max(p => p.High),
            Low = periods.Min(p => p.Low),
        };
    }

    private static readonly DateOnly D1 = new(2026, 11, 30);
    private static readonly DateOnly D2 = new(2026, 12, 1);

    [Fact]
    public void Two_periods_at_the_top_make_a_weak_high()
    {
        var p = Profile(Day, D1, (100, 105.5m), (101, 105.25m), (99, 103));

        var level = WeakLevelDetector.FindWeakExtreme(p, LevelSide.High, 2);

        Assert.NotNull(level);
        Assert.Equal(WeakLevelKind.WeakHigh, level.Kind);
        Assert.Equal(105.5m, level.Price);
        Assert.Equal(p.Periods[1].Start, level.OccurredAt); // drugi słupek przy szczycie
        Assert.Equal("WEAK_HIGH_30.11.2026", level.Label);
    }

    [Fact]
    public void Single_period_at_the_top_is_a_strong_high()
    {
        var p = Profile(Day, D1, (100, 108), (101, 105), (99, 103));

        Assert.Null(WeakLevelDetector.FindWeakExtreme(p, LevelSide.High, 2));
    }

    [Fact]
    public void Period_one_row_away_counts_with_threshold_two_but_not_one()
    {
        var p = Profile(Day, D1, (100, 105.5m), (101, 104.5m), (99, 103)); // wiersze 105 i 104

        Assert.NotNull(WeakLevelDetector.FindWeakExtreme(p, LevelSide.High, 2));
        Assert.Null(WeakLevelDetector.FindWeakExtreme(p, LevelSide.High, 1));
    }

    [Fact]
    public void Weak_low_is_symmetric()
    {
        var p = Profile(Day, D1, (95, 100), (95.5m, 101), (97, 103));

        var level = WeakLevelDetector.FindWeakExtreme(p, LevelSide.Low, 2);

        Assert.NotNull(level);
        Assert.Equal(WeakLevelKind.WeakLow, level.Kind);
        Assert.Equal(95m, level.Price);
    }

    [Fact]
    public void Two_sessions_ending_at_the_same_high_make_a_weak_profile()
    {
        var first = Profile(Day, D1, (100, 110), (99, 104));
        var second = Profile(Day, D2, (102, 106), (104, 110.5m));

        var level = WeakLevelDetector.FindWeakProfile(first, second, LevelSide.High, 2);

        Assert.NotNull(level);
        Assert.Equal(WeakLevelKind.WeakProfile, level.Kind);
        Assert.Equal(110.5m, level.Price);
        Assert.Equal(D2, level.TradingDate);
        Assert.Equal(second.Periods[1].Start, level.OccurredAt);
        Assert.Equal("WEAK_PROFILE_01.12.2026", level.Label);
        Assert.Null(WeakLevelDetector.FindWeakProfile(first, second, LevelSide.Low, 2)); // doły 99 i 102 – daleko
    }

    [Theory]
    [InlineData("WEAK_LOW_27:11:25", "WEAK_LOW_27.11.2025")]
    [InlineData("POC_02:12:26", "POC_02.12.2026")]
    [InlineData("HIGH_02.12.2026", "HIGH_02.12.2026")]
    [InlineData("moja linia 12:30:00", "moja linia 12:30:00")]
    public void MigrateLabel_ConvertsOldDateFormat(string label, string expected) =>
        Assert.Equal(expected, WeakLevel.MigrateLabel(label));

    [Fact]
    public void Level_is_crossed_only_by_the_threshold_number_of_rows()
    {
        var level = new WeakLevel(WeakLevelKind.WeakHigh, LevelSide.High, 105m, D1, D1.ToDateTime(new TimeOnly(10, 0)));

        Assert.False(WeakLevelDetector.IsCrossed(level, 106.75m, 100, 1m, 2));
        Assert.True(WeakLevelDetector.IsCrossed(level, 107m, 100, 1m, 2));

        var low = level with { Kind = WeakLevelKind.WeakLow, Side = LevelSide.Low, Price = 95m };
        Assert.False(WeakLevelDetector.IsCrossed(low, 110, 93.25m, 1m, 2));
        Assert.True(WeakLevelDetector.IsCrossed(low, 110, 93m, 1m, 2));
    }

    [Fact]
    public void Detect_uses_only_completed_cash_sessions_and_later_prices_invalidate()
    {
        var day1 = Profile(Day, D1, (100, 105), (101, 105), (99, 103));        // słaby szczyt 105
        var night = Profile(Night, D2, (102, 106));                            // noc: nie analizujemy, nie przecina (106 < 107)
        var day2 = Profile(Day, D2, (100, 104), (98, 102));                    // bieżąca (ostatnia) – jeszcze nie analizowana
        var profiles = new[] { day1, night, day2 };

        var detected = WeakLevelDetector.Detect(profiles, Rules);

        var weakHigh = Assert.Single(detected, l => l.Kind == WeakLevelKind.WeakHigh);
        Assert.Equal(D1, weakHigh.TradingDate);
        Assert.DoesNotContain(detected, l => l.TradingDate == D2);
        Assert.False(WeakLevelDetector.IsCrossedLater(weakHigh, profiles, Rules.CrossRows));

        var nightBreakout = Profile(Night, D2, (90, 120)); // cena nocna nie unieważnia
        Assert.False(WeakLevelDetector.IsCrossedLater(weakHigh, [day1, nightBreakout, day2], Rules.CrossRows));

        var breakout = Profile(Day, D2, (100, 107.25m));
        Assert.True(WeakLevelDetector.IsCrossedLater(weakHigh, [day1, breakout], Rules.CrossRows));
    }

    [Fact]
    public void Store_saves_reads_and_deletes_levels_with_price_and_time()
    {
        var path = Path.Combine(Path.GetTempPath(), $"weak-{Guid.NewGuid():N}.db");
        try
        {
            var store = new WeakLevelStore(path);
            var occurred = new DateTime(2026, 11, 30, 10, 0, 0);
            var high = new WeakLevel(WeakLevelKind.WeakHigh, LevelSide.High, 6123.25m, D1, occurred);
            var profileLow = new WeakLevel(WeakLevelKind.WeakProfile, LevelSide.Low, 6050.5m, D2, occurred.AddDays(1));

            store.Save("ES", high);
            store.Save("ES", profileLow);
            store.Save("ES", high with { Price = 6124m }); // ten sam poziom – aktualizacja
            store.Save("NQ", high);

            var levels = store.Read("ES");
            Assert.Equal(2, levels.Count);
            Assert.Equal(high with { Price = 6124m }, levels[0]);
            Assert.Equal(profileLow, levels[1]);

            store.Delete("ES", high);
            Assert.Equal([profileLow], store.Read("ES"));
            Assert.Single(store.Read("NQ"));

            // Czyszczenie instrumentu (symulacja) nie dotyka innych instrumentów.
            Assert.Equal(1, store.DeleteAll("ES"));
            Assert.Empty(store.Read("ES"));
            Assert.Single(store.Read("NQ"));

            // Osobny plik (baza symulacji) – niezależny od pierwszego.
            var otherPath = path + ".sim.db";
            var other = new WeakLevelStore(otherPath);
            Assert.Empty(other.Read("NQ"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public void MoveLabelLeft_ChangesOnlyTheSideOfWeakLines()
    {
        foreach (var name in new[] { "WEAK_HIGH", "WEAK_LOW", "WEAK_PROFILE" })
        {
            var line = new PriceLine { Price = 7750m, Label = name + "_04.11.2026", Color = "#FF0000", IsLocked = true };
            Assert.Equal(line with { LabelPosition = LabelPosition.Left }, WeakLevel.MoveLabelLeft(line));
        }

        PriceLine[] unchanged =
        [
            new() { Label = "HIGH_04.11.2026" }, new() { Label = "POC_04.11.2026" }, new() { Label = "" }, new() { Label = "WEAK_moja" },
            new() { Label = "WEAK_LOW_04.11.2026", Alert = new PriceAlert() }, new() { Label = "WEAK_LOW_04.11.2026", LabelPosition = LabelPosition.Left },
        ];
        Assert.All(unchanged, l => Assert.Same(l, WeakLevel.MoveLabelLeft(l)));
    }
}
