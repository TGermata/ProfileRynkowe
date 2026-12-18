using System.Globalization;
using MarketProfile.Core;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Kontrakt ciągły (futures z rolowaniem): tabela <c>contract_rolls</c> – od kiedy dane symbolu w bazie pochodzą z którego
/// kontraktu (ceny bez korekty). Przy przejściu na nowy kontrakt dane zapisane po chwili rolowania jeszcze ze starego kontraktu
/// usuwa się (<see cref="DeleteFrom"/>), a aplikacja pobiera je ponownie z nowego.
/// </summary>
public sealed partial class MarketDataStore
{
    private static void EnsureContractRollsTable(SqliteConnection connection) => Execute(connection, """
        CREATE TABLE IF NOT EXISTS contract_rolls (
            symbol      TEXT    NOT NULL,   -- symbol w aplikacji (np. ES)
            contract    TEXT    NOT NULL,   -- kontrakt (np. ESH7)
            expiry      TEXT    NOT NULL,   -- data wygaśnięcia yyyy-MM-dd
            active_from INTEGER,            -- od kiedy dane symbolu są z tego kontraktu, ms od 1970-01-01 UTC (NULL = najstarszy)
            updated_at  TEXT    NOT NULL,   -- UTC, ISO 8601
            PRIMARY KEY (symbol, contract)
        );
        """);

    /// <summary>Kontrakt, z którego pochodzą najnowsze dane symbolu (null – brak wpisów).</summary>
    public string? LastContract(string symbol)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT contract FROM contract_rolls WHERE symbol = $s ORDER BY expiry DESC LIMIT 1";
        command.Parameters.AddWithValue("$s", symbol);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Okresy kontraktów symbolu (od najstarszego).</summary>
    public IReadOnlyList<FuturesPeriod> ReadContractRolls(string symbol)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT contract, expiry, active_from FROM contract_rolls WHERE symbol = $s ORDER BY expiry";
        command.Parameters.AddWithValue("$s", symbol);
        var rows = new List<(FuturesContract Contract, DateTimeOffset? From)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var contract = new FuturesContract(reader.GetString(0), DateOnly.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture));
                rows.Add((contract, reader.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
            }
        }

        return rows.Select((r, i) => new FuturesPeriod(r.Contract, r.From, i + 1 < rows.Count ? rows[i + 1].From : null)).ToList();
    }

    /// <summary>Zapisuje okresy kontraktów symbolu (istniejące wpisy tych kontraktów są nadpisywane).</summary>
    public void SaveContractRolls(string symbol, IEnumerable<FuturesPeriod> periods)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO contract_rolls (symbol, contract, expiry, active_from, updated_at) VALUES ($s, $c, $e, $f, $u)
            ON CONFLICT (symbol, contract) DO UPDATE SET expiry = excluded.expiry, active_from = excluded.active_from,
                updated_at = excluded.updated_at
            """;
        var pSymbol = command.Parameters.Add("$s", SqliteType.Text);
        var pContract = command.Parameters.Add("$c", SqliteType.Text);
        var pExpiry = command.Parameters.Add("$e", SqliteType.Text);
        var pFrom = command.Parameters.Add("$f", SqliteType.Integer);
        var pUpdated = command.Parameters.Add("$u", SqliteType.Text);
        foreach (var period in periods)
        {
            pSymbol.Value = symbol;
            pContract.Value = period.Contract.LocalSymbol;
            pExpiry.Value = period.Contract.Expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            pFrom.Value = period.From is { } from ? from.ToUnixTimeMilliseconds() : DBNull.Value;
            pUpdated.Value = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Usuwa dane symbolu od chwili <paramref name="from"/>: świece, ticki i pokrycie ticków (odcinek zachodzący na tę chwilę
    /// jest przycinany). Gdy podano <paramref name="backupPath"/>, usuwane wiersze trafiają najpierw do osobnego pliku bazy.
    /// Zwraca liczbę usuniętych świec i ticków.
    /// </summary>
    public (long Bars, long Ticks) DeleteFrom(string symbol, DateTimeOffset from, string? backupPath = null)
    {
        using var connection = Open();
        var fromMs = from.ToUnixTimeMilliseconds();
        if (backupPath is not null)
        {
            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }

            using var attach = connection.CreateCommand();
            attach.CommandText = """
                ATTACH DATABASE $path AS backup;
                CREATE TABLE backup.bars AS SELECT * FROM main.bars WHERE symbol = $s AND time >= $from;
                CREATE TABLE backup.ticks AS SELECT * FROM main.ticks WHERE symbol = $s AND time >= $from;
                CREATE TABLE backup.tick_coverage AS SELECT * FROM main.tick_coverage WHERE symbol = $s AND to_time > $from;
                DETACH DATABASE backup;
                """;
            attach.Parameters.AddWithValue("$path", backupPath);
            attach.Parameters.AddWithValue("$s", symbol);
            attach.Parameters.AddWithValue("$from", fromMs);
            attach.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        long Run(string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$s", symbol);
            command.Parameters.AddWithValue("$from", fromMs);
            return command.ExecuteNonQuery();
        }

        var bars = Run("DELETE FROM bars WHERE symbol = $s AND time >= $from");
        var ticks = Run("DELETE FROM ticks WHERE symbol = $s AND time >= $from");
        Run("DELETE FROM tick_coverage WHERE symbol = $s AND from_time >= $from");
        Run("UPDATE tick_coverage SET to_time = $from WHERE symbol = $s AND from_time < $from AND to_time > $from");
        transaction.Commit();
        return (bars, ticks);
    }
}
