using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.Core.Tests;

/// <summary>Losowa data symulacji: z których dni się losuje i czy dzień ma dane.</summary>
public sealed class RandomSessionDayTests : IDisposable
{
    private static readonly Instrument Es = Instrument.ES;
    private static readonly DateOnly Day = new(2026, 10, 14);
    private static readonly DateTimeOffset Open = SimulatedBars.DayStart(Es, Day, cashOnly: true); // 9:30 ET
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            File.Delete(file);
        }
    }

    private static DateTimeOffset Utc(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Losowane_są_dni_robocze_po_pierwszym_tygodniu_bez_bieżącego()
    {
        var days = RandomSessionDay.Candidates(Es, Utc(9, 9), Utc(10, 9, 22), new DateOnly(2026, 9, 30), new Random(1));

        var expected = Enumerable.Range(0, 24).Select(i => new DateOnly(2026, 9, 16).AddDays(i))
            .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && d != new DateOnly(2026, 9, 30));
        Assert.Equal(expected, days.Order());
    }

    [Fact]
    public void Każdy_dzień_może_wypaść_jako_pierwszy()
    {
        var random = new Random(7);
        var first = Enumerable.Range(0, 500).Select(_ => RandomSessionDay.Candidates(Es, Utc(9, 9), Utc(10, 9, 22), null, random)[0]).ToHashSet();

        Assert.Equal(18, first.Count);
    }

    [Fact]
    public void Krótki_zakres_pomija_tylko_pierwszą_ćwiartkę()
    {
        // pon. 16.11 – pon. 23.11: ćwiartka to niecałe 2 dni
        var days = RandomSessionDay.Candidates(Es, Utc(11, 16, 14), Utc(11, 23, 21), null, new Random(1));

        Assert.Equal([new(2026, 11, 18), new(2026, 11, 19), new(2026, 11, 20), new(2026, 11, 23)], days.Order());
    }

    [Fact]
    public void Dzień_którego_sesja_zaczyna_się_po_końcu_danych_odpada() =>
        Assert.DoesNotContain(new DateOnly(2026, 10, 9), RandomSessionDay.Candidates(Es, Utc(9, 9), Utc(10, 9, 13), null, new Random(1)));

    [Fact]
    public void Pusty_zakres_nie_ma_dni() => Assert.Empty(RandomSessionDay.Candidates(Es, Utc(9, 9), Utc(9, 9), null, new Random(1)));

    [Theory]
    [InlineData(390, true)]
    [InlineData(210, true)]  // skrócona sesja przed świętem
    [InlineData(48, false)]
    [InlineData(0, false)]
    public void Dzień_liczy_się_gdy_ma_co_najmniej_połowę_sesji(int minutes, bool expected)
    {
        var store = new MarketDataStore(_dbPath);
        store.InsertBars("ES", Enumerable.Range(0, minutes).Select(i => new Bar(Open.AddMinutes(i), 6000m, 6001m, 5999m, 6000m, 10)), MarketDataStore.SourceBroker);

        // noc przed sesją się nie liczy
        store.InsertBars("ES", Enumerable.Range(1, 400).Select(i => new Bar(Open.AddMinutes(-i), 6000m, 6001m, 5999m, 6000m, 10)), MarketDataStore.SourceBroker);

        Assert.Equal(expected, store.HasSession(Es, Day, MarketDataStore.SourceBroker));
        Assert.False(store.HasSession(Es, Day, MarketDataStore.SourceTest));
    }

    [Fact]
    public void Dzień_z_samymi_tickami_też_się_liczy()
    {
        var store = new MarketDataStore(_dbPath);
        store.InsertTicks("ES", Enumerable.Range(0, 300).Select(i => new Tick(Open.AddMinutes(i), 6000m, 1)), MarketDataStore.SourceBroker);

        Assert.True(store.HasSession(Es, Day, MarketDataStore.SourceBroker));
    }
}
