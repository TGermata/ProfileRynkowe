using System.Globalization;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Tabele analityczne indeksów (<see cref="Instrument.AnalysisIndices"/>: spx_bars, vix_bars, vvix_bars, vix9d_bars, skew_bars…)
/// w głównej bazie – świece dzienne i 30 min w prostym formacie do analizy poza aplikacją: ceny jako liczby (REAL),
/// czas jako tekst (świece dzienne: data sesji, 30 min: początek świecy w strefie indeksu – Nowy Jork).
/// Dane są kopią świec z <c>ohlc_bars</c> (tam pobiera je <see cref="OhlcBarDownloader"/>) – <see cref="SyncFrom"/>.
/// </summary>
public sealed class IndexBarsStore
{
    private readonly string _connectionString;

    /// <summary>Otwiera (lub tworzy) tabele wszystkich indeksów analitycznych w podanym pliku bazy.</summary>
    public IndexBarsStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();

        using var connection = Open();
        foreach (var index in Instrument.AnalysisIndices)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {index.TableName} (
                    interval   TEXT NOT NULL,   -- D / 30m
                    time       TEXT NOT NULL,   -- D: yyyy-MM-dd; 30m: yyyy-MM-dd HH:mm (początek świecy, czas Nowego Jorku)
                    open       REAL NOT NULL,
                    high       REAL NOT NULL,
                    low        REAL NOT NULL,
                    close      REAL NOT NULL,
                    updated_at TEXT NOT NULL,   -- kiedy zapisano (UTC, ISO 8601)
                    PRIMARY KEY (interval, time)
                );
                """;
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Kopiuje świece dzienne i (gdy <see cref="AnalysisIndex.Intraday"/>) 30 min indeksu z <c>ohlc_bars</c> do jego tabeli
    /// – nowe wiersze są dopisywane, istniejące (np. niedomknięta świeca) aktualizowane. Zwraca liczbę zapisanych wierszy.
    /// </summary>
    public int SyncFrom(MarketDataStore store, AnalysisIndex index)
    {
        var symbol = index.Instrument.Symbol;
        var zone = index.Instrument.TimeZone;
        var rows = store.ReadOhlcBars(symbol, BarInterval.Day)
            .Select(b => (Interval: BarInterval.Day.Code(), Time: b.Time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Bar: b))
            .ToList();
        if (index.Intraday)
        {
            rows.AddRange(store.ReadOhlcBars(symbol, BarInterval.Minutes30)
                .Select(b => (Interval: BarInterval.Minutes30.Code(),
                    Time: TimeZoneInfo.ConvertTime(b.Time, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Bar: b)));
        }

        if (rows.Count == 0)
        {
            return 0;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO {index.TableName} (interval, time, open, high, low, close, updated_at)
            VALUES ($i, $t, $o, $h, $l, $c, $u)
            ON CONFLICT (interval, time) DO UPDATE SET
                open = excluded.open, high = excluded.high, low = excluded.low, close = excluded.close, updated_at = excluded.updated_at
            WHERE open <> excluded.open OR high <> excluded.high OR low <> excluded.low OR close <> excluded.close
            """;
        var pInterval = command.Parameters.Add("$i", SqliteType.Text);
        var pTime = command.Parameters.Add("$t", SqliteType.Text);
        var pOpen = command.Parameters.Add("$o", SqliteType.Real);
        var pHigh = command.Parameters.Add("$h", SqliteType.Real);
        var pLow = command.Parameters.Add("$l", SqliteType.Real);
        var pClose = command.Parameters.Add("$c", SqliteType.Real);
        command.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));

        var saved = 0;
        foreach (var (interval, time, bar) in rows)
        {
            pInterval.Value = interval;
            pTime.Value = time;
            pOpen.Value = (double)bar.Open;
            pHigh.Value = (double)bar.High;
            pLow.Value = (double)bar.Low;
            pClose.Value = (double)bar.Close;
            saved += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return saved;
    }

    /// <summary>
    /// Zamknięcia świec indeksu z jego tabeli (w kolejności czasu): świece dzienne – czas 00:00 UTC dnia sesji
    /// (jak w <c>ohlc_bars</c>), 30 min – początek świecy (czas Nowego Jorku z tabeli przeliczony na UTC).
    /// </summary>
    public IReadOnlyList<SeriesPoint> Read(AnalysisIndex index, BarInterval interval)
    {
        var zone = index.Instrument.TimeZone;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT time, close FROM {index.TableName} WHERE interval = $i ORDER BY time";
        command.Parameters.AddWithValue("$i", interval.Code());
        using var reader = command.ExecuteReader();
        var points = new List<SeriesPoint>();
        while (reader.Read())
        {
            var text = reader.GetString(0);
            DateTimeOffset time;
            if (interval == BarInterval.Day)
            {
                var date = DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                time = new DateTimeOffset(date, TimeSpan.Zero);
            }
            else
            {
                var local = DateTime.ParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                time = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
            }

            points.Add(new SeriesPoint(time, reader.GetDouble(1)));
        }

        return points;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
