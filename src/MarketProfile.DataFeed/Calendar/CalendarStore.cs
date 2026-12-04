using System.Globalization;
using MarketProfile.Core.Calendar;
using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Calendar;

/// <summary>
/// Kalendarz wydarzeń aplikacji – tabela <c>calendar_events</c> w głównej bazie. Wydarzenia ze źródeł (FRED, reguły,
/// ICS, IB) są synchronizowane per źródło (<see cref="ReplaceSource"/>), własne terminy użytkownika – zapisywane osobno.
/// Ukrycie (<c>hidden</c>) i notatki użytkownika przeżywają kolejne synchronizacje.
/// </summary>
public sealed class CalendarStore
{
    private readonly string _connectionString;

    public CalendarStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS calendar_events (
                id         TEXT    NOT NULL PRIMARY KEY,   -- źródło:identyfikator (własne: user:GUID)
                source     TEXT    NOT NULL,               -- rules / fred / ics:<nazwa> / wsh / user
                title      TEXT    NOT NULL,
                category   TEXT    NOT NULL,               -- Macro / Fomc / Expiration / Earnings / Holiday / EarlyClose / User / Imported
                importance INTEGER NOT NULL,               -- 1–3 (★★★★ – kolumna special)
                start_ms   INTEGER NOT NULL,               -- początek, ms od 1970 (UTC)
                end_ms     INTEGER,                        -- koniec (opcjonalnie)
                all_day    INTEGER NOT NULL,
                symbol     TEXT,
                notes      TEXT    NOT NULL DEFAULT '',
                hidden     INTEGER NOT NULL DEFAULT 0,
                updated_at TEXT    NOT NULL,
                on_chart   INTEGER,                        -- na wykresach: NULL – wg wagi z ustawień, 1/0 – wybór użytkownika
                special    INTEGER NOT NULL DEFAULT 0      -- 1 – szczególnie ważne (★★★★), ustawia użytkownik
            );
            CREATE INDEX IF NOT EXISTS ix_calendar_events_start ON calendar_events (start_ms);
            """;
        command.ExecuteNonQuery();

        // Baza z wcześniejszej wersji – bez nowszych kolumn.
        foreach (var (column, definition) in new[] { ("on_chart", "INTEGER"), ("special", "INTEGER NOT NULL DEFAULT 0") })
        {
            command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('calendar_events') WHERE name = '{column}'";
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                command.CommandText = $"ALTER TABLE calendar_events ADD COLUMN {column} {definition}";
                command.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Kalendarz w głównej bazie danych rynkowych.</summary>
    public static string DefaultPath => MarketDataStore.DefaultPath;

    /// <summary>
    /// Synchronizacja źródła: wydarzenia źródła z okna [from, to] zastępowane podanymi (nowe dodane, zmienione
    /// nadpisane, nieobecne w źródle usunięte). Ukrycie i notatki istniejących wydarzeń zostają. Zwraca liczbę wydarzeń.
    /// </summary>
    public int ReplaceSource(string source, IEnumerable<MarketEvent> events, DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        var ids = new HashSet<string>();
        using (var upsert = connection.CreateCommand())
        {
            upsert.CommandText = """
                INSERT INTO calendar_events (id, source, title, category, importance, start_ms, end_ms, all_day, symbol, notes, hidden, updated_at)
                VALUES ($id, $src, $t, $c, $imp, $s, $e, $ad, $sym, '', 0, $u)
                ON CONFLICT (id) DO UPDATE SET
                    source = excluded.source, title = excluded.title, category = excluded.category,
                    importance = excluded.importance, start_ms = excluded.start_ms, end_ms = excluded.end_ms,
                    all_day = excluded.all_day, symbol = excluded.symbol, updated_at = excluded.updated_at
                """;
            var now = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            foreach (var e in events)
            {
                upsert.Parameters.Clear();
                AddEvent(upsert, e with { Source = source }, now);
                upsert.ExecuteNonQuery();
                ids.Add(e.Id);
            }
        }

        // Wydarzenia źródła z okna synchronizacji, których źródło już nie podaje (przesunięte / odwołane).
        var stale = new List<string>();
        using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT id FROM calendar_events WHERE source = $src AND start_ms >= $from AND start_ms <= $to";
            select.Parameters.AddWithValue("$src", source);
            select.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            select.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (!ids.Contains(id))
                {
                    stale.Add(id);
                }
            }
        }

        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM calendar_events WHERE id = $id";
            var pId = delete.Parameters.Add("$id", SqliteType.Text);
            foreach (var id in stale)
            {
                pId.Value = id;
                delete.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return ids.Count;
    }

    /// <summary>Zapisuje (dodaje albo zmienia) wydarzenie w całości – własny termin użytkownika.</summary>
    public void Save(MarketEvent e)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO calendar_events (id, source, title, category, importance, start_ms, end_ms, all_day, symbol, notes, hidden, on_chart, special, updated_at)
            VALUES ($id, $src, $t, $c, $imp, $s, $e, $ad, $sym, $n, $h, $oc, $sp, $u)
            """;
        AddEvent(command, e, DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$n", e.Notes);
        command.Parameters.AddWithValue("$h", e.Hidden ? 1 : 0);
        command.Parameters.AddWithValue("$oc", OnChartValue(e.OnChart));
        command.Parameters.AddWithValue("$sp", e.IsSpecial ? 1 : 0);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Oznacza wydarzenia jako szczególnie ważne (★★★★) albo zdejmuje oznaczenie – własne terminy i wydarzenia ze źródeł;
    /// przeżywa synchronizacje. Zwraca liczbę zmienionych.
    /// </summary>
    public int SetSpecial(IReadOnlyCollection<string> ids, bool special)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_events SET special = $sp WHERE id = $id";
        command.Parameters.AddWithValue("$sp", special ? 1 : 0);
        var pId = command.Parameters.Add("$id", SqliteType.Text);
        var changed = 0;
        foreach (var id in ids)
        {
            pId.Value = id;
            changed += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return changed;
    }

    /// <summary>
    /// Oznacza jako szczególnie ważne (★★★★) albo zdejmuje oznaczenie z całej serii: wszystkich wystąpień wydarzenia
    /// o tej samej nazwie z tego samego źródła (minionych i przyszłych). Zwraca liczbę zmienionych.
    /// </summary>
    public int SetSpecialSeries(string source, string title, bool special)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_events SET special = $sp WHERE source = $src AND title = $t";
        command.Parameters.AddWithValue("$sp", special ? 1 : 0);
        command.Parameters.AddWithValue("$src", source);
        command.Parameters.AddWithValue("$t", title);
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Ustawia „na wykresie” wydarzeń (null – wg wagi z ustawień). Wybór przeżywa synchronizacje. Zwraca liczbę zmienionych.
    /// </summary>
    public int SetOnChart(IReadOnlyCollection<string> ids, bool? onChart)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_events SET on_chart = $oc WHERE id = $id";
        command.Parameters.AddWithValue("$oc", OnChartValue(onChart));
        var pId = command.Parameters.Add("$id", SqliteType.Text);
        var changed = 0;
        foreach (var id in ids)
        {
            pId.Value = id;
            changed += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return changed;
    }

    private static object OnChartValue(bool? onChart) => onChart is { } v ? v ? 1 : 0 : DBNull.Value;

    /// <summary>Zmienia tylko pola użytkownika: ukrycie, notatkę i „szczególnie ważne” (wydarzenia ze źródeł).</summary>
    public void SetUserFields(string id, bool hidden, string notes, bool special)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_events SET hidden = $h, notes = $n, special = $sp WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$h", hidden ? 1 : 0);
        command.Parameters.AddWithValue("$n", notes);
        command.Parameters.AddWithValue("$sp", special ? 1 : 0);
        command.ExecuteNonQuery();
    }

    /// <summary>Usuwa wszystkie wydarzenia źródła. Zwraca liczbę usuniętych.</summary>
    public int DeleteSource(string source)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM calendar_events WHERE source = $src";
        command.Parameters.AddWithValue("$src", source);
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Usuwa wydarzenia wszystkich źródeł zaczynających się od <paramref name="prefix"/> (np. „ics:”), których nie ma w
    /// <paramref name="keep"/> – źródła wyłączone albo usunięte w Ustawieniach. Zwraca liczbę usuniętych wydarzeń.
    /// </summary>
    public int DeleteSourcesExcept(string prefix, IReadOnlyCollection<string> keep)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        var sources = new List<string>();
        using (var select = connection.CreateCommand())
        {
            // substr zamiast LIKE – nazwa źródła może zawierać % albo _.
            select.CommandText = "SELECT DISTINCT source FROM calendar_events WHERE substr(source, 1, length($p)) = $p";
            select.Parameters.AddWithValue("$p", prefix);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                sources.Add(reader.GetString(0));
            }
        }

        var deleted = 0;
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM calendar_events WHERE source = $src";
            var pSrc = delete.Parameters.Add("$src", SqliteType.Text);
            foreach (var source in sources.Where(s => !keep.Contains(s)))
            {
                pSrc.Value = source;
                deleted += delete.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return deleted;
    }

    /// <summary>Usuwa wydarzenie.</summary>
    public void Delete(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM calendar_events WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Wydarzenia z zakresu [from, to] (także ukryte), rosnąco wg czasu.</summary>
    public IReadOnlyList<MarketEvent> Read(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, source, title, category, importance, start_ms, end_ms, all_day, symbol, notes, hidden, on_chart, special
            FROM calendar_events WHERE start_ms >= $from AND start_ms <= $to ORDER BY start_ms, special DESC, importance DESC
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());

        var result = new List<MarketEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new MarketEvent(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                Enum.TryParse<MarketEventCategory>(reader.GetString(3), out var category) ? category : MarketEventCategory.Imported,
                reader.GetInt64(12) != 0 ? MarketEvent.SpecialImportance : reader.GetInt32(4),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                reader.GetInt64(7) != 0,
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9),
                reader.GetInt64(10) != 0,
                reader.IsDBNull(11) ? null : reader.GetInt64(11) != 0));
        }

        return result;
    }

    private static void AddEvent(SqliteCommand command, MarketEvent e, string updatedAt)
    {
        command.Parameters.AddWithValue("$id", e.Id);
        command.Parameters.AddWithValue("$src", e.Source);
        command.Parameters.AddWithValue("$t", e.Title);
        command.Parameters.AddWithValue("$c", e.Category.ToString());
        command.Parameters.AddWithValue("$imp", Math.Clamp(e.Importance, 1, 3));
        command.Parameters.AddWithValue("$s", e.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$e", (object?)e.End?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$ad", e.AllDay ? 1 : 0);
        command.Parameters.AddWithValue("$sym", (object?)e.Symbol ?? DBNull.Value);
        command.Parameters.AddWithValue("$u", updatedAt);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
