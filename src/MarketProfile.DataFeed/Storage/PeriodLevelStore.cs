using System.Globalization;
using MarketProfile.Core;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Poziomy HIGH / LOW zamkniętych tygodni i miesięcy – tabela <c>period_levels</c> w głównej bazie (do analizy:
/// które M_LAST_HIGH / W_LAST_LOW… obowiązywały w danym dniu). Wiersz = jeden zamknięty okres; poziom „ostatni”
/// dla dnia D to wiersz okresu poprzedzającego okres dnia D. Bieżący, niezamknięty okres nie jest zapisywany.
/// Seria ze świec pełnej doby i seria sesji kasowej (<c>cash_only</c>) to osobne wiersze – klucz zawiera cash_only.
/// </summary>
public sealed class PeriodLevelStore
{
    private readonly string _connectionString;

    /// <summary>Otwiera (lub tworzy) tabelę poziomów w podanym pliku bazy.</summary>
    public PeriodLevelStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = CreateTableSql("period_levels");
        command.ExecuteNonQuery();
        MigrateKey(connection);
    }

    private static string CreateTableSql(string name) => $"""
        CREATE TABLE IF NOT EXISTS {name} (
            symbol       TEXT    NOT NULL,
            interval     TEXT    NOT NULL,   -- W / M
            period_start TEXT    NOT NULL,   -- yyyy-MM-dd: poniedziałek tygodnia / 1. dzień miesiąca
            high         REAL    NOT NULL,
            low          REAL    NOT NULL,
            cash_only    INTEGER NOT NULL,   -- 1 = ze świec sesji kasowej
            updated_at   TEXT    NOT NULL,   -- kiedy zapisano (UTC, ISO 8601)
            PRIMARY KEY (symbol, interval, period_start, cash_only)
        );
        """;

    /// <summary>
    /// Tabele z wcześniejszych wersji miały klucz bez <c>cash_only</c> – zapis serii kasowej nadpisywał serię pełnej doby
    /// (i odwrotnie). Przebudowujemy tabelę z nowym kluczem, zachowując zapisane wiersze.
    /// </summary>
    private static void MigrateKey(SqliteConnection connection)
    {
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT pk FROM pragma_table_info('period_levels') WHERE name = 'cash_only'";
        if (check.ExecuteScalar() is long pk && pk > 0)
        {
            return; // klucz już zawiera cash_only
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        using var rebuild = connection.CreateCommand();
        rebuild.CommandText = CreateTableSql("period_levels_new") + """
            INSERT OR IGNORE INTO period_levels_new SELECT symbol, interval, period_start, high, low, cash_only, updated_at
                FROM period_levels;
            DROP TABLE period_levels;
            ALTER TABLE period_levels_new RENAME TO period_levels;
            """;
        rebuild.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Tabela w głównej bazie danych rynkowych.</summary>
    public static string DefaultPath => MarketDataStore.DefaultPath;

    /// <summary>
    /// Zapisuje (nadpisuje) poziomy zamkniętych okresów ze świec W / M – świece okresu, do którego należy
    /// <paramref name="today"/>, i późniejsze są pomijane. Zwraca liczbę zapisanych okresów.
    /// </summary>
    public int SaveClosed(string symbol, BarInterval interval, IEnumerable<Bar> bars, bool cashOnly, DateOnly today)
    {
        var currentStart = PeriodLevels.PeriodStart(interval, today);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO period_levels (symbol, interval, period_start, high, low, cash_only, updated_at)
            VALUES ($s, $i, $p, $h, $l, $c, $u)
            ON CONFLICT (symbol, interval, period_start, cash_only) DO UPDATE SET
                high = excluded.high, low = excluded.low, updated_at = excluded.updated_at
            WHERE high <> excluded.high OR low <> excluded.low
            """;
        command.Parameters.AddWithValue("$s", symbol);
        command.Parameters.AddWithValue("$i", interval.Code());
        command.Parameters.AddWithValue("$c", cashOnly ? 1 : 0);
        command.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        var pStart = command.Parameters.Add("$p", SqliteType.Text);
        var pHigh = command.Parameters.Add("$h", SqliteType.Real);
        var pLow = command.Parameters.Add("$l", SqliteType.Real);

        var count = 0;
        foreach (var bar in bars)
        {
            var start = DateOnly.FromDateTime(interval.PeriodStart(bar.Time).UtcDateTime);
            if (start >= currentStart)
            {
                continue; // okres jeszcze trwa
            }

            pStart.Value = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            pHigh.Value = (double)bar.High;
            pLow.Value = (double)bar.Low;
            command.ExecuteNonQuery();
            count++;
        }

        transaction.Commit();
        return count;
    }

    /// <summary>Zapisane okresy instrumentu z jednej serii: początek okresu, HIGH, LOW (rosnąco wg daty).</summary>
    /// <param name="cashOnly">Seria sesji kasowej (true) albo pełnej doby (false).</param>
    public IReadOnlyList<(DateOnly PeriodStart, decimal High, decimal Low)> Read(string symbol, BarInterval interval, bool cashOnly)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT period_start, high, low FROM period_levels
            WHERE symbol = $s AND interval = $i AND cash_only = $c ORDER BY period_start
            """;
        command.Parameters.AddWithValue("$s", symbol);
        command.Parameters.AddWithValue("$i", interval.Code());
        command.Parameters.AddWithValue("$c", cashOnly ? 1 : 0);

        var result = new List<(DateOnly, decimal, decimal)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add((DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                (decimal)Math.Round(reader.GetDouble(1), 8), (decimal)Math.Round(reader.GetDouble(2), 8)));
        }

        return result;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
