using MarketProfile.Core.Calendar;
using MarketProfile.DataFeed.IBWeb;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.Core.Tests;

/// <summary>Kontrakt ciągły: wybór kontraktu według rolowania, harmonogram i zapis rolowań w bazie.</summary>
public sealed class FuturesRollTests : IDisposable
{
    private static readonly FuturesContract Esu6 = new("ESU6", new DateOnly(2026, 9, 18));
    private static readonly FuturesContract Esz6 = new("ESZ6", new DateOnly(2026, 12, 18));
    private static readonly FuturesContract Esh7 = new("ESH7", new DateOnly(2027, 3, 19));
    private static readonly FuturesContract[] Contracts = [Esh7, Esz6, Esu6];

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}.db");
    private readonly string _backupPath = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}-roll.db");

    public void Dispose()
    {
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm", _backupPath })
        {
            File.Delete(file);
        }
    }

    private static DateTimeOffset Et(int year, int month, int day, int hour, int minute = 0) =>
        UsMarketCalendar.AtEastern(new DateOnly(year, month, day), hour, minute);

    [Fact]
    public void RollDate_Es_ThursdayEightDaysBeforeExpiry_SameAsCalendar()
    {
        Assert.Equal(new DateOnly(2026, 12, 10), FuturesRoll.RollDate(Esz6.Expiry, 8));
        Assert.Equal(UsMarketCalendar.EsRollDate(2026, 12), FuturesRoll.RollDate(Esz6.Expiry, 8));
        Assert.Equal(UsMarketCalendar.EsRollDate(2027, 3), FuturesRoll.RollDate(Esh7.Expiry, 8));
    }

    [Fact]
    public void RollDate_OnHoliday_MovesToPreviousTradingDay()
    {
        // 25.12.2026 (piątek) – Boże Narodzenie: 33 dni przed wygaśnięciem 27.01.2027.
        var roll = FuturesRoll.RollDate(new DateOnly(2027, 1, 27), 33);
        Assert.True(UsMarketCalendar.IsClosed(new DateOnly(2026, 12, 25)));
        Assert.Equal(new DateOnly(2026, 12, 24), roll);
    }

    [Fact]
    public void Choose_SwitchesAtSessionStartOfRollDay()
    {
        Assert.Equal(Esz6, FuturesRoll.Choose(Contracts, Et(2026, 12, 9, 12), 8));
        Assert.Equal(Esh7, FuturesRoll.Choose(Contracts, Et(2026, 12, 9, 18), 8)); // sesja dnia rolowania (10.12)
        Assert.Equal(Esh7, FuturesRoll.Choose(Contracts, Et(2026, 12, 18, 10), 8)); // dzień wygaśnięcia ESZ6
    }

    [Fact]
    public void Choose_WithoutRoll_KeepsContractUntilExpiryDay()
    {
        Assert.Equal(Esz6, FuturesRoll.Choose(Contracts, Et(2026, 12, 18, 10), 0));
        Assert.Equal(Esh7, FuturesRoll.Choose(Contracts, Et(2026, 12, 19, 0, 1), 0));
    }

    [Fact]
    public void Schedule_ConsecutivePeriods()
    {
        var schedule = FuturesRoll.Schedule(Contracts, 8);

        Assert.Equal(["ESU6", "ESZ6", "ESH7"], schedule.Select(p => p.Contract.LocalSymbol));
        Assert.Null(schedule[0].From);
        Assert.Equal(Et(2026, 9, 9, 18), schedule[0].To);
        Assert.Equal(schedule[0].To, schedule[1].From);
        Assert.Equal(Et(2026, 12, 9, 18), schedule[1].To);
        Assert.Null(schedule[2].To);

        Assert.Equal("ESZ6", FuturesRoll.PeriodAt(schedule, Et(2026, 11, 2, 10))!.Contract.LocalSymbol);
        Assert.Equal("ESH7", FuturesRoll.PeriodAt(schedule, Et(2026, 12, 15, 10))!.Contract.LocalSymbol);
        Assert.Equal("ESU6", FuturesRoll.PeriodAt(schedule, Et(2026, 8, 3, 10))!.Contract.LocalSymbol);
    }

    [Fact]
    public void RollDays_DefaultForEquityIndexFutures()
    {
        Assert.Equal(8, Instrument.ES.RollDays);
        Assert.Equal(8, Instrument.NQ.RollDays);
        Assert.Equal(0, Instrument.BuiltIn.First(i => i.Symbol == "CL").RollDays);
        Assert.Equal(0, (Instrument.ES with { RollDaysBeforeExpiry = 0 }).RollDays);
        Assert.Equal(new DateOnly(2026, 12, 18), FuturesRoll.ParseExpiry("20261218"));
        Assert.Null(FuturesRoll.ParseExpiry("202612"));
    }

    [Fact]
    public void WebApi_OrderCandidates_SkipsContractAfterRoll()
    {
        var contracts = new[]
        {
            new IbWebFutureContract(1, "ES", 20261218),
            new IbWebFutureContract(2, "ES", 20270319),
        };

        Assert.Equal([1L, 2L], IbWebFormats.OrderCandidates(contracts, string.Empty, new DateTime(2026, 12, 15)).Select(c => c.Conid));
        Assert.Equal([2L], IbWebFormats.OrderCandidates(contracts, string.Empty, new DateTime(2026, 12, 15), rollDays: 8).Select(c => c.Conid));
        Assert.Equal([1L, 2L], IbWebFormats.OrderCandidates(contracts, string.Empty, new DateTime(2026, 12, 8), rollDays: 8).Select(c => c.Conid));
        Assert.Equal([1L], IbWebFormats.OrderCandidates(contracts, "202612", new DateTime(2026, 12, 15), rollDays: 8).Select(c => c.Conid));
    }

    [Fact]
    public void Store_DeleteFrom_RemovesOnlySymbolDataFromTime_AndSavesRolls()
    {
        var store = new MarketDataStore(_dbPath);
        var roll = Et(2026, 12, 9, 18);
        store.InsertBars("ES", [new Bar(roll.AddMinutes(-1), 1, 1, 1, 1, 10), new Bar(roll, 2, 2, 2, 2, 20)], MarketDataStore.SourceBroker);
        store.InsertBars("NQ", [new Bar(roll, 3, 3, 3, 3, 30)], MarketDataStore.SourceBroker);
        store.InsertTicks("ES", [new Tick(roll.AddSeconds(-5), 1m, 1), new Tick(roll.AddSeconds(5), 2m, 1)], MarketDataStore.SourceBroker);
        store.SaveHistoricalTicks("ES", roll.AddHours(-1), roll.AddHours(1), [], MarketDataStore.SourceBroker, replaceExisting: false);

        var (bars, ticks) = store.DeleteFrom("ES", roll, _backupPath);

        Assert.Equal((1L, 1L), (bars, ticks));
        Assert.Equal(1, store.CountBars("ES", roll.AddDays(-1), roll.AddDays(1)));
        Assert.Equal(1, store.CountBars("NQ", roll.AddDays(-1), roll.AddDays(1)));
        Assert.Equal(1, store.CountTicks("ES", roll.AddDays(-1), roll.AddDays(1)));
        var coverage = Assert.Single(store.GetTickCoverage("ES"));
        Assert.Equal(roll, coverage.To);
        Assert.True(File.Exists(_backupPath));

        Assert.Null(store.LastContract("ES"));
        store.SaveContractRolls("ES", FuturesRoll.Schedule(Contracts, 8));
        Assert.Equal("ESH7", store.LastContract("ES"));
        var saved = store.ReadContractRolls("ES");
        Assert.Equal(3, saved.Count);
        Assert.Equal(roll, saved[2].From);
    }
}
