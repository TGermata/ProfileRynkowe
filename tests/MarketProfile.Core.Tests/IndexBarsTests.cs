using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Tabele analityczne indeksów (spx_bars, vix_bars…): kopia świec D i 30 min z ohlc_bars.</summary>
public sealed class IndexBarsTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}.db");
    private readonly MarketDataStore _store;

    public IndexBarsTests() => _store = new MarketDataStore(_dbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            File.Delete(file);
        }
    }

    private static AnalysisIndex Index(string symbol) => Instrument.AnalysisIndices.Single(i => i.Instrument.Symbol == symbol);

    private List<(string Interval, string Time, double Close)> Rows(string table)
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT interval, time, close FROM {table} ORDER BY interval, time";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string, double)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetDouble(2)));
        }

        return rows;
    }

    [Fact]
    public void Lista_ZawieraIndeksyCboe_ZTabelami()
    {
        Assert.Equal(["spx_bars", "vix_bars", "vvix_bars", "vix9d_bars", "vix3m_bars", "vix6m_bars", "skew_bars"],
            Instrument.AnalysisIndices.Select(i => i.TableName));
        Assert.All(Instrument.AnalysisIndices, i => Assert.Equal(InstrumentType.Index, i.Instrument.Type));
        Assert.Equal(["SPX", "VIX", "VVIX", "SKEW"], Instrument.AnalysisIndices.Where(i => i.Intraday).Select(i => i.Instrument.Symbol));
    }

    [Fact]
    public void SyncFrom_KopiujeDzienneI30Min_ZCzasemNowegoJorku_IAktualizujeBezDuplikatow()
    {
        var day = new Bar(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), 17m, 18.5m, 16.25m, 17.75m, 0);
        var m30 = new Bar(new DateTimeOffset(2026, 12, 7, 14, 30, 0, TimeSpan.Zero), 17m, 17.5m, 16.9m, 17.2m, 0); // 9:30 ET
        _store.SaveOhlcBars("VIX", BarInterval.Day, [day], MarketDataStore.SourceBroker);
        _store.SaveOhlcBars("VIX", BarInterval.Minutes30, [m30], MarketDataStore.SourceBroker);

        var indexBars = new IndexBarsStore(_dbPath);
        Assert.Equal(2, indexBars.SyncFrom(_store, Index("VIX")));
        Assert.Equal([("30m", "2026-12-07 09:30", 17.2), ("D", "2026-12-07", 17.75)], Rows("vix_bars"));

        // Bez zmian – nic nie zapisuje; zmieniona (niedomknięta) świeca – aktualizacja wiersza.
        Assert.Equal(0, indexBars.SyncFrom(_store, Index("VIX")));
        _store.SaveOhlcBars("VIX", BarInterval.Day, [day with { Close = 19.1m, High = 19.3m }], MarketDataStore.SourceBroker);
        Assert.Equal(1, indexBars.SyncFrom(_store, Index("VIX")));
        Assert.Equal([("30m", "2026-12-07 09:30", 17.2), ("D", "2026-12-07", 19.1)], Rows("vix_bars"));
        Assert.Empty(Rows("vvix_bars"));
    }

    [Fact]
    public void Read_ZwracaCzasyJakWOhlcBars()
    {
        var day = new Bar(new DateTimeOffset(2026, 7, 7, 0, 0, 0, TimeSpan.Zero), 17m, 18.5m, 16.25m, 17.75m, 0);
        var m30 = new Bar(new DateTimeOffset(2026, 7, 7, 13, 30, 0, TimeSpan.Zero), 17m, 17.5m, 16.9m, 17.2m, 0); // 9:30 EDT
        _store.SaveOhlcBars("VIX", BarInterval.Day, [day], MarketDataStore.SourceBroker);
        _store.SaveOhlcBars("VIX", BarInterval.Minutes30, [m30], MarketDataStore.SourceBroker);
        var indexBars = new IndexBarsStore(_dbPath);
        indexBars.SyncFrom(_store, Index("VIX"));

        Assert.Equal([new Volatility.SeriesPoint(day.Time, 17.75)], indexBars.Read(Index("VIX"), BarInterval.Day));
        Assert.Equal([new Volatility.SeriesPoint(m30.Time, 17.2)], indexBars.Read(Index("VIX"), BarInterval.Minutes30));
        Assert.Empty(indexBars.Read(Index("VVIX"), BarInterval.Day));
    }

    [Fact]
    public void SyncFrom_IndeksTylkoDzienny_PomijaSwiece30Min()
    {
        var day = new Bar(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), 20m, 21m, 19m, 20.5m, 0);
        _store.SaveOhlcBars("VIX3M", BarInterval.Day, [day], MarketDataStore.SourceBroker);
        _store.SaveOhlcBars("VIX3M", BarInterval.Minutes30, [day with { Time = day.Time.AddHours(15) }], MarketDataStore.SourceBroker);

        new IndexBarsStore(_dbPath).SyncFrom(_store, Index("VIX3M"));
        Assert.Equal([("D", "2026-12-07", 20.5)], Rows("vix3m_bars"));
    }
}
