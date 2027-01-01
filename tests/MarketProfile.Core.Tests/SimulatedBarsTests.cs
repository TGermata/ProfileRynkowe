using MarketProfile.Core;
using MarketProfile.Core.Volatility;
using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Symulacja nie pokazuje przyszłości na wykresach D / W / M, 30 min i w analizach.</summary>
public sealed class SimulatedBarsTests : IDisposable
{
    private static readonly Instrument Index = new() { Symbol = "SPX", Exchange = "CBOE", TickSize = 0.01m, Type = InstrumentType.Index, HasNightSession = false };
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            File.Delete(file);
        }
    }

    /// <summary>Chwila czasu nowojorskiego we wrześniu 2026 (UTC−4).</summary>
    private static DateTimeOffset Et(int day, int hour, int minute = 0, int second = 0) => new(2026, 9, day, hour, minute, second, TimeSpan.FromHours(-4));

    private static Bar Day(int day, decimal open, decimal high, decimal low, decimal close) =>
        new(new DateTimeOffset(2026, 9, day, 0, 0, 0, TimeSpan.Zero), open, high, low, close, 10);

    [Theory]
    [InlineData(16, 14, false, 16)]
    [InlineData(16, 17, false, 16)]
    [InlineData(16, 18, false, 17)] // nowa doba futures od 18:00
    [InlineData(18, 19, false, 21)] // piątek wieczór → poniedziałek
    [InlineData(20, 19, false, 21)] // niedziela wieczór
    [InlineData(16, 15, true, 16)]
    [InlineData(16, 16, true, 17)]  // sesja kasowa już zamknięta
    [InlineData(18, 16, true, 21)]
    public void TrwajacyDzien(int day, int hour, bool cash, int expected) =>
        Assert.Equal(new DateOnly(2026, 9, expected), SimulatedBars.OpenDate(Instrument.ES, Et(day, hour), cash));

    [Fact]
    public void DzienTydzienMiesiac_TylkoZnaneDane()
    {
        // Poniedziałek 14.09 … piątek 18.09; trwa środa 16.09.
        Bar[] daily = [Day(1, 90, 95, 85, 92), Day(11, 92, 99, 91, 98), Day(14, 98, 105, 97, 104), Day(15, 104, 110, 103, 108), Day(16, 108, 200, 1, 150), Day(17, 150, 300, 1, 2)];
        var today = Day(16, 108, 112, 107, 111);
        var date = new DateOnly(2026, 9, 16);

        Assert.Equal([.. daily[..4], today], SimulatedBars.Until(daily, daily, BarInterval.Day, date, today));

        Bar[] weeks = [Day(7, 1, 2, 1, 2), Day(14, 98, 300, 1, 2), Day(21, 2, 3, 1, 2)];
        Assert.Equal([weeks[0], new Bar(weeks[1].Time, 98, 112, 97, 111, 30)], SimulatedBars.Until(weeks, daily, BarInterval.Week, date, today));

        Bar[] months = [Day(1, 90, 300, 1, 2)];
        Assert.Equal([new Bar(months[0].Time, 90, 112, 85, 111, 50)], SimulatedBars.Until(months, daily, BarInterval.Month, date, today));

        Assert.Equal(daily[..4], SimulatedBars.Until(daily, daily, BarInterval.Day, date, null)); // dzień jeszcze bez danych
    }

    [Fact]
    public void TrwajacaSwieca_ZMinutITickow_BezReszytyMinuty_TakzePoCofnieciu()
    {
        var store = new MarketDataStore(_path);
        store.InsertBars("ES",
        [
            new Bar(Et(15, 17, 30), 1, 1, 1, 1, 1),           // jeszcze poprzednia doba
            new Bar(Et(15, 18), 100, 101, 99, 100, 5), new Bar(Et(16, 9, 30), 100, 106, 98, 105, 5), new Bar(Et(16, 9, 31), 105, 500, 2, 300, 5),
        ], MarketDataStore.SourceBroker);
        store.InsertTicks("ES", [new Tick(Et(16, 10, 0, 5), 107, 1), new Tick(Et(16, 10, 0, 50), 900, 1)], MarketDataStore.SourceBroker);
        var reader = new RunningDayBar(store);
        var date = new DateOnly(2026, 9, 16);
        Bar? At(DateTimeOffset now, bool cash = false) => reader.Read(Instrument.ES, date, cash, now);

        var midnight = SimulatedBars.Midnight(date);
        Assert.Equal(new Bar(midnight, 100, 106, 98, 105, 10), At(Et(16, 9, 31, 40))); // świeca 9:31 jeszcze trwa
        Assert.Equal(new Bar(midnight, 100, 500, 2, 107, 16), At(Et(16, 10, 0, 30)));
        Assert.Equal(new Bar(midnight, 100, 900, 2, 900, 17), At(Et(16, 10, 1)));
        Assert.Equal(new Bar(midnight, 100, 101, 99, 100, 5), At(Et(16, 9)));          // cofnięcie
        Assert.Null(At(Et(16, 9), cash: true));
        Assert.Equal(new Bar(midnight, 100, 106, 98, 105, 5), At(Et(16, 9, 31), cash: true));
    }

    [Fact]
    public void Indeks_DzienZZamknietychPolgodzin()
    {
        var store = new MarketDataStore(_path);
        store.SaveOhlcBars("SPX", BarInterval.Minutes30, [new Bar(Et(16, 9, 30), 10, 12, 9, 11, 0), new Bar(Et(16, 10), 11, 99, 1, 50, 0)], MarketDataStore.SourceBroker);
        var reader = new RunningDayBar(store);
        var date = new DateOnly(2026, 9, 16);
        Assert.Null(reader.Read(Index, date, false, Et(16, 9, 45)));
        Assert.Equal(new Bar(SimulatedBars.Midnight(date), 10, 12, 9, 11, 0), reader.Read(Index, date, false, Et(16, 10, 15)));
    }

    [Fact]
    public void Analizy_DzisiajZPolgodzin_APoSesjiZamkniecieDnia()
    {
        static SeriesPoint D(int day, double v) => new(new DateTimeOffset(2026, 9, day, 0, 0, 0, TimeSpan.Zero), v);
        SeriesPoint[] days = [D(15, 15), D(16, 30), D(17, 99)];
        SeriesPoint[] half = [new(Et(16, 9, 30), 16), new(Et(16, 10), 17)];
        IReadOnlyList<SeriesPoint> At(DateTimeOffset now, BarInterval interval = BarInterval.Day) =>
            SimulatedSeries.Until(interval == BarInterval.Day ? days : half, half, interval, Index, now);

        Assert.Equal([D(15, 15)], At(Et(16, 9, 45)));
        Assert.Equal([D(15, 15), D(16, 16)], At(Et(16, 10, 5)));
        Assert.Equal([D(15, 15), D(16, 30)], At(Et(16, 16, 20)));
        Assert.Equal(half[..1], At(Et(16, 10, 5), BarInterval.Minutes30));
    }
}
