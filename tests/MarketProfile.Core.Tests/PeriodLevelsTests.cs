using MarketProfile.DataFeed.Storage;

namespace MarketProfile.Core.Tests;

/// <summary>Testy wyboru świecy poprzedniego tygodnia / miesiąca (poziomy W_LAST_* / M_LAST_* na wykresie TPO).</summary>
public sealed class PeriodLevelsTests
{
    private static Bar At(int y, int m, int d, decimal high, decimal low) =>
        new(new DateTimeOffset(y, m, d, 0, 0, 0, TimeSpan.Zero), low, high, low, high, 100);

    // Świece tygodniowe pod poniedziałkami: 16.11, 23.11, 30.11.2026 (bieżący tydzień).
    private static readonly IReadOnlyList<Bar> Weeks =
    [
        At(2026, 11, 16, 110, 100),
        At(2026, 11, 23, 120, 105),
        At(2026, 11, 30, 130, 115),
    ];

    // Świece miesięczne: październik, listopad, grudzień 2026 (bieżący miesiąc).
    private static readonly IReadOnlyList<Bar> Months =
    [
        At(2026, 10, 1, 200, 150),
        At(2026, 11, 1, 210, 160),
        At(2026, 12, 1, 220, 170),
    ];

    [Fact]
    public void Monday_TakesPreviousWeek()
    {
        var bar = PeriodLevels.Previous(Weeks, BarInterval.Week, new DateOnly(2026, 11, 30));

        Assert.NotNull(bar);
        Assert.Equal(120m, PeriodLevelKind.WeekHigh.PriceFrom(bar.Value));
        Assert.Equal(105m, PeriodLevelKind.WeekLow.PriceFrom(bar.Value));
    }

    [Fact]
    public void Friday_TakesPreviousWeek_NotCurrent()
    {
        var bar = PeriodLevels.Previous(Weeks, BarInterval.Week, new DateOnly(2026, 12, 4));

        Assert.Equal(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), bar!.Value.Time);
    }

    [Fact]
    public void Sunday_BelongsToNextWeek()
    {
        // Niedziela 29.11 należy do tygodnia od 30.11 – poprzedni tydzień to 23.11.
        var bar = PeriodLevels.Previous(Weeks, BarInterval.Week, new DateOnly(2026, 11, 29));

        Assert.Equal(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), bar!.Value.Time);
    }

    [Fact]
    public void FirstDayOfMonth_TakesPreviousMonth()
    {
        var bar = PeriodLevels.Previous(Months, BarInterval.Month, new DateOnly(2026, 12, 1));

        Assert.Equal(210m, PeriodLevelKind.MonthHigh.PriceFrom(bar!.Value));
        Assert.Equal(160m, PeriodLevelKind.MonthLow.PriceFrom(bar.Value));
    }

    [Fact]
    public void MissingPreviousBar_ReturnsNull_NotOlderOne()
    {
        // Brak świecy listopada – październik nie jest „ostatnim miesiącem” dla grudnia.
        IReadOnlyList<Bar> months = [Months[0], Months[2]];

        Assert.Null(PeriodLevels.Previous(months, BarInterval.Month, new DateOnly(2026, 12, 15)));
    }

    [Fact]
    public void PreviousMonth_AcrossYear()
    {
        IReadOnlyList<Bar> months = [At(2026, 12, 1, 220, 170), At(2027, 1, 1, 230, 180)];

        var bar = PeriodLevels.Previous(months, BarInterval.Month, new DateOnly(2027, 1, 4));

        Assert.Equal(220m, bar!.Value.High);
    }

    [Fact]
    public void NoEarlierBar_ReturnsNull()
    {
        Assert.Null(PeriodLevels.Previous(Weeks, BarInterval.Week, new DateOnly(2026, 11, 18)));
        Assert.Null(PeriodLevels.Previous([], BarInterval.Month, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public void Store_SavesOnlyClosedPeriods_AndOverwrites()
    {
        var path = Path.Combine(Path.GetTempPath(), $"period-{Guid.NewGuid():N}.db");
        try
        {
            var store = new PeriodLevelStore(path);

            // Dziś 2.12.2026 – tydzień od 30.11 trwa, nie jest zapisywany.
            Assert.Equal(2, store.SaveClosed("ES", BarInterval.Week, Weeks, cashOnly: true, new DateOnly(2026, 12, 2)));
            Assert.Equal(2, store.SaveClosed("ES", BarInterval.Month, Months, cashOnly: true, new DateOnly(2026, 12, 2)));

            // Poprawiona świeca (np. odświeżona z brokera) nadpisuje poziom.
            store.SaveClosed("ES", BarInterval.Week, [At(2026, 11, 23, 121, 104)], cashOnly: true, new DateOnly(2026, 12, 2));

            // Seria pełnej doby to osobne wiersze – nie nadpisuje serii kasowej.
            store.SaveClosed("ES", BarInterval.Week, [At(2026, 11, 23, 125, 99)], cashOnly: false, new DateOnly(2026, 12, 2));

            var weeks = store.Read("ES", BarInterval.Week, cashOnly: true);
            Assert.Equal(2, weeks.Count);
            Assert.Equal((new DateOnly(2026, 11, 23), 121m, 104m), weeks[1]);
            Assert.Equal((new DateOnly(2026, 11, 23), 125m, 99m), Assert.Single(store.Read("ES", BarInterval.Week, cashOnly: false)));
            Assert.Equal(2, store.Read("ES", BarInterval.Month, cashOnly: true).Count);
            Assert.Empty(store.Read("NQ", BarInterval.Week, cashOnly: true));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void Store_MigratesOldKey_KeepingRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"period-{Guid.NewGuid():N}.db");
        try
        {
            // Tabela z wcześniejszej wersji – klucz bez cash_only.
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE period_levels (symbol TEXT NOT NULL, interval TEXT NOT NULL, period_start TEXT NOT NULL,
                        high REAL NOT NULL, low REAL NOT NULL, cash_only INTEGER NOT NULL, updated_at TEXT NOT NULL,
                        PRIMARY KEY (symbol, interval, period_start));
                    INSERT INTO period_levels VALUES ('ES', 'W', '2026-11-23', 120, 105, 1, '2026-11-30T00:00:00Z');
                    """;
                command.ExecuteNonQuery();
            }

            var store = new PeriodLevelStore(path);
            Assert.Equal((new DateOnly(2026, 11, 23), 120m, 105m), Assert.Single(store.Read("ES", BarInterval.Week, cashOnly: true)));

            store.SaveClosed("ES", BarInterval.Week, [At(2026, 11, 23, 125, 99)], cashOnly: false, new DateOnly(2026, 12, 2));
            Assert.Single(store.Read("ES", BarInterval.Week, cashOnly: true)); // seria kasowa nienadpisana
            _ = new PeriodLevelStore(path); // ponowne otwarcie – migracja już nie działa
            Assert.Single(store.Read("ES", BarInterval.Week, cashOnly: false));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void Names_AndIntervals()
    {
        Assert.Equal("M_LAST_HIGH", PeriodLevelKind.MonthHigh.DefaultName());
        Assert.Equal("W_LAST_LOW", PeriodLevelKind.WeekLow.DefaultName());
        Assert.Equal(BarInterval.Month, PeriodLevelKind.MonthLow.Interval());
        Assert.Equal(BarInterval.Week, PeriodLevelKind.WeekHigh.Interval());
        Assert.Equal("M_LAST_HB", PeriodLevelKind.MonthHalfback.DefaultName());
        Assert.Equal("W_LAST_HB", PeriodLevelKind.WeekHalfback.DefaultName());
        Assert.Equal(BarInterval.Month, PeriodLevelKind.MonthHalfback.Interval());
        Assert.Equal(BarInterval.Week, PeriodLevelKind.WeekHalfback.Interval());
    }

    [Fact]
    public void All_OrderedWithHalfbackBetweenHighAndLow()
    {
        Assert.Equal(
            [
                PeriodLevelKind.MonthHigh, PeriodLevelKind.MonthHalfback, PeriodLevelKind.MonthLow,
                PeriodLevelKind.WeekHigh, PeriodLevelKind.WeekHalfback, PeriodLevelKind.WeekLow,
            ],
            PeriodLevels.All);
    }

    [Fact]
    public void Halfback_IsMidpointOfPeriodBar()
    {
        var week = PeriodLevels.Previous(Weeks, BarInterval.Week, new DateOnly(2026, 11, 30))!.Value;
        var month = PeriodLevels.Previous(Months, BarInterval.Month, new DateOnly(2026, 12, 10))!.Value;

        Assert.Equal(112.5m, PeriodLevelKind.WeekHalfback.PriceFrom(week));
        Assert.Equal(185m, PeriodLevelKind.MonthHalfback.PriceFrom(month));
    }

    [Fact]
    public void Halfback_RoundedToTick()
    {
        var bar = At(2026, 11, 23, 120.25m, 105m); // środek 112.625

        Assert.Equal(112.75m, PeriodLevelKind.WeekHalfback.PriceFrom(bar, 0.25m));
        Assert.Equal(112.625m, PeriodLevelKind.WeekHalfback.PriceFrom(bar));
        Assert.Equal(120.25m, PeriodLevelKind.WeekHigh.PriceFrom(bar, 0.25m));
    }
}
