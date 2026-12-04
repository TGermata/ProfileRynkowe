using MarketProfile.Core;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Porządki w bazie: usuwanie starych ticków (retencja) i kompaktowanie pliku.
/// Ticki są największą częścią bazy (miliony rekordów) i bez retencji rosną bez końca.
/// </summary>
public sealed partial class MarketDataStore
{
    /// <summary>Ile ticków usuwać w jednej transakcji – rejestrator na żywo nie czeka długo na zapis.</summary>
    private const int DeleteBatchSize = 50_000;

    /// <summary>
    /// Usuwa ticki starsze niż <paramref name="cutoff"/> (wszystkich instrumentów). Najpierw dla minut, które nie mają
    /// zapisanej świecy 1-min, zapisuje świecę zbudowaną z tych ticków – profile starszych dni się nie zmieniają
    /// (historia jest i tak ładowana jako świece); znika tylko przebieg transakcji wewnątrz minuty i strona transakcji.
    /// Odcinki pokrycia historycznymi tickami są przycinane do <paramref name="cutoff"/>.
    /// </summary>
    /// <returns>Liczba usuniętych ticków.</returns>
    public long DeleteTicksBefore(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        var cutoffMs = cutoff.ToUnixTimeMilliseconds();
        long deleted = 0;

        foreach (var symbol in TickSymbols())
        {
            foreach (var source in TickSourcesBefore(symbol, cutoffMs))
            {
                cancellationToken.ThrowIfCancellationRequested();
                InsertMissingBars(symbol, ReadTickMinuteBars(symbol, DateTimeOffset.UnixEpoch, cutoff, source), source);
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DELETE FROM ticks WHERE rowid IN (
                        SELECT rowid FROM ticks WHERE symbol = $s AND time < $cutoff LIMIT $limit)
                    """;
                command.Parameters.AddWithValue("$s", symbol);
                command.Parameters.AddWithValue("$cutoff", cutoffMs);
                command.Parameters.AddWithValue("$limit", DeleteBatchSize);
                var count = command.ExecuteNonQuery();
                deleted += count;
                if (count < DeleteBatchSize)
                {
                    break;
                }
            }
        }

        using (var connection = Open())
        using (var coverage = connection.CreateCommand())
        {
            coverage.CommandText = """
                DELETE FROM tick_coverage WHERE to_time <= $cutoff;
                UPDATE tick_coverage SET from_time = $cutoff WHERE from_time < $cutoff;
                """;
            coverage.Parameters.AddWithValue("$cutoff", cutoffMs);
            coverage.ExecuteNonQuery();
        }

        return deleted;
    }

    /// <summary>
    /// Kompaktuje plik bazy: przenosi zapisy z dziennika WAL do pliku i odzyskuje miejsce po usuniętych danych (VACUUM).
    /// Przy dużej bazie trwa długo (kilkadziesiąt sekund) i potrzebuje chwilowo drugie tyle wolnego miejsca na dysku;
    /// zapis ticków na żywo w tym czasie czeka (rejestrator ponawia zapis).
    /// </summary>
    /// <returns>Rozmiar pliku przed i po (w bajtach).</returns>
    public (long Before, long After) Compact()
    {
        var before = FileSize();
        using (var connection = Open())
        {
            Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            using var vacuum = connection.CreateCommand();
            vacuum.CommandText = "VACUUM";
            vacuum.CommandTimeout = 0; // bez limitu – duża baza
            vacuum.ExecuteNonQuery();
            Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
        }

        return (before, FileSize());
    }

    /// <summary>Rozmiar pliku bazy razem z dziennikiem WAL (w bajtach).</summary>
    public long FileSize()
    {
        long size = 0;
        foreach (var path in new[] { FilePath, FilePath + "-wal" })
        {
            if (File.Exists(path))
            {
                size += new FileInfo(path).Length;
            }
        }

        return size;
    }

    /// <summary>Symbole, dla których są ticki – kolejne wartości z indeksu (szybko, bez przeglądania wszystkich ticków).</summary>
    private List<string> TickSymbols()
    {
        var result = new List<string>();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MIN(symbol) FROM ticks WHERE symbol > $after";
        var after = command.Parameters.Add("$after", SqliteType.Text);
        after.Value = string.Empty;
        while (command.ExecuteScalar() is string symbol)
        {
            result.Add(symbol);
            after.Value = symbol;
        }

        return result;
    }

    /// <summary>Źródła ticków instrumentu sprzed podanej chwili (zwykle jedno: IB albo TEST).</summary>
    private List<string> TickSourcesBefore(string symbol, long cutoffMs)
    {
        var result = new List<string>();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT source FROM ticks WHERE symbol = $s AND time < $cutoff";
        command.Parameters.AddWithValue("$s", symbol);
        command.Parameters.AddWithValue("$cutoff", cutoffMs);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    /// <summary>Zapisuje świece 1-min tylko dla minut, które nie mają jeszcze zapisanej świecy (istniejące zostają).</summary>
    private void InsertMissingBars(string symbol, IEnumerable<Bar> bars, string source)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO bars (symbol, time, open, high, low, close, volume, source)
            VALUES ($s, $t, $o, $h, $l, $c, $v, $src)
            """;
        var p = new[] { "$t", "$o", "$h", "$l", "$c", "$v" }
            .ToDictionary(n => n, n => command.Parameters.Add(n, SqliteType.Integer));
        command.Parameters.AddWithValue("$s", symbol);
        command.Parameters.AddWithValue("$src", source);

        foreach (var bar in bars)
        {
            p["$t"].Value = bar.Time.ToUnixTimeMilliseconds();
            p["$o"].Value = ToStored(bar.Open);
            p["$h"].Value = ToStored(bar.High);
            p["$l"].Value = ToStored(bar.Low);
            p["$c"].Value = ToStored(bar.Close);
            p["$v"].Value = bar.Volume;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
