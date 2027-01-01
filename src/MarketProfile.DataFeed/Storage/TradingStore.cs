using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarketProfile.Core.Trading;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>Zapisana sesja tradingowa (bez dziennika).</summary>
public sealed record StoredTradingSession(long Id, string Name, string Symbol, string Currency, decimal InitialCapital,
    DateTimeOffset? Time, DateTimeOffset? MarketTime, bool IsArchived);

/// <summary>
/// Sesje tradingowe wirtualnego konta w bazie symulacji (<see cref="WeakLevelStore.SimulationPath"/>):
///  - <c>trading_sessions</c> – sesje: nazwa, instrument, kapitał początkowy, czas konta;
///  - <c>trading_events</c> – dziennik: każde zdarzenie ze stanem konta po nim. Transakcje i realizacje są zapisane
///    przyrostowo (tylko dodane przez zdarzenie), więc rozmiar rośnie liniowo;
///  - <c>trades</c> – zamknięte transakcje w czytelnej postaci, do analizy zewnętrznej.
/// Cofnięcie czasu nie kasuje wpisów, tylko je oznacza (<c>undone_at</c>) – wyniki sesji to wiersze z <c>undone_at IS NULL</c>.
/// </summary>
public sealed partial class TradingStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        IgnoreReadOnlyProperties = true, // wartości wyliczane (Sign, Size…)
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _connectionString;

    public TradingStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();
        using var connection = Open();
        Execute(connection, null, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS trading_sessions (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                name            TEXT NOT NULL,
                symbol          TEXT NOT NULL,
                currency        TEXT NOT NULL,
                initial_capital REAL NOT NULL,
                created_at      TEXT NOT NULL,              -- UTC, ISO 8601
                sim_time        TEXT,                       -- czas konta (czas symulacji, UTC)
                market_time     TEXT,                       -- do tej chwili rynek jest rozliczony (UTC)
                is_active       INTEGER NOT NULL DEFAULT 0, -- wybrana sesja instrumentu
                is_archived     INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS trading_events (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id INTEGER NOT NULL REFERENCES trading_sessions(id),
                seq        INTEGER NOT NULL,   -- kolejność w dzienniku (od 0)
                sim_time   TEXT NOT NULL,      -- UTC
                event      TEXT NOT NULL,      -- np. PLACE 1, FILL 1, BREAK EVEN
                state      TEXT NOT NULL,      -- JSON: otwarte pozycje, zlecenia, gotówka
                fills      TEXT,               -- JSON: realizacje dodane przez zdarzenie
                trades     TEXT,               -- JSON: transakcje zamknięte przez zdarzenie
                undone_at  TEXT                -- cofnięte razem z czasem symulacji (UTC)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_trading_events_live ON trading_events (session_id, seq) WHERE undone_at IS NULL;
            CREATE TABLE IF NOT EXISTS trades (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id    INTEGER NOT NULL REFERENCES trading_sessions(id),
                event_seq     INTEGER NOT NULL,  -- zdarzenie, które zamknęło transakcję
                trade_no      INTEGER NOT NULL,  -- numer w sesji (od 1)
                symbol        TEXT NOT NULL,
                direction     TEXT NOT NULL,     -- LONG / SHORT
                quantity      INTEGER NOT NULL,
                opened_at     TEXT NOT NULL,     -- UTC
                closed_at     TEXT NOT NULL,     -- UTC
                entry_price   REAL NOT NULL,
                exit_price    REAL NOT NULL,
                points        REAL NOT NULL,     -- punkty × kontrakty, bez kosztów
                commission    REAL NOT NULL,
                net_profit    REAL NOT NULL,     -- w walucie sesji, po prowizji
                initial_risk  REAL NOT NULL,     -- strata na pierwotnym SL (0 = bez SL)
                is_uncertain  INTEGER NOT NULL,  -- kolejność cen w minucie nieznana, przyjęto gorszy wariant
                origin        TEXT NOT NULL,     -- Manual / Strategy / Ai
                undone_at     TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_trades_session ON trades (session_id, event_seq);
            """);
        EnsureJournal(connection);
    }

    private sealed record StateRow(IReadOnlyList<TradingPosition> Positions, IReadOnlyList<TradingOrder> Orders, decimal Cash, int LastOrderId);

    // --- Sesje ---

    /// <summary>Nowa sesja – od razu wybrana dla swojego instrumentu.</summary>
    public StoredTradingSession Create(string name, string symbol, string currency, decimal initialCapital)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "UPDATE trading_sessions SET is_active = 0 WHERE symbol = $s", ("$s", symbol));
        Execute(connection, transaction, """
            INSERT INTO trading_sessions (name, symbol, currency, initial_capital, created_at, is_active) VALUES ($n, $s, $c, $i, $t, 1)
            """, ("$n", name), ("$s", symbol), ("$c", currency), ("$i", (double)initialCapital), ("$t", Text(DateTimeOffset.UtcNow)));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT last_insert_rowid()";
        var id = (long)command.ExecuteScalar()!;
        transaction.Commit();
        return new StoredTradingSession(id, name, symbol, currency, initialCapital, null, null, false);
    }

    /// <summary>Sesje instrumentu, od najnowszej.</summary>
    public IReadOnlyList<StoredTradingSession> List(string symbol) => Read("symbol = $v ORDER BY id DESC", symbol);

    /// <summary>Wybrana sesja instrumentu (null – żadna).</summary>
    public StoredTradingSession? Active(string symbol) => Read("symbol = $v AND is_active = 1 AND is_archived = 0", symbol).FirstOrDefault();

    /// <summary>Wybiera sesję (z archiwum też – wtedy z niego wraca).</summary>
    public void SetActive(long id)
    {
        using var connection = Open();
        Execute(connection, null, """
            UPDATE trading_sessions SET is_active = (id = $id), is_archived = CASE WHEN id = $id THEN 0 ELSE is_archived END
            WHERE symbol = (SELECT symbol FROM trading_sessions WHERE id = $id)
            """, ("$id", id));
    }

    public void Rename(long id, string name)
    {
        using var connection = Open();
        Execute(connection, null, "UPDATE trading_sessions SET name = $n WHERE id = $id", ("$n", name), ("$id", id));
    }

    public void Archive(long id)
    {
        using var connection = Open();
        Execute(connection, null, "UPDATE trading_sessions SET is_archived = 1, is_active = 0 WHERE id = $id", ("$id", id));
    }

    private IReadOnlyList<StoredTradingSession> Read(string where, string value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, name, symbol, currency, initial_capital, sim_time, market_time, is_archived FROM trading_sessions WHERE {where}";
        command.Parameters.AddWithValue("$v", value);
        using var reader = command.ExecuteReader();
        var result = new List<StoredTradingSession>();
        while (reader.Read())
        {
            result.Add(new StoredTradingSession(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                (decimal)Math.Round(reader.GetDouble(4), 8), reader.IsDBNull(5) ? null : Time(reader.GetString(5)),
                reader.IsDBNull(6) ? null : Time(reader.GetString(6)), reader.GetInt64(7) != 0));
        }

        return result;
    }

    // --- Dziennik ---

    /// <summary>
    /// Zapisuje zmiany jedną transakcją: wpisy od <paramref name="keep"/> oznacza jako cofnięte, a nowe dopisuje. Czas konta
    /// jest zapisywany razem z nimi, więc po awarii stan i czas pasują do siebie.
    /// </summary>
    /// <param name="keep">Ile początkowych wpisów dziennika jest już zapisanych bez zmian.</param>
    /// <param name="journal">Cały bieżący dziennik (null – zmienił się tylko czas).</param>
    public void Save(StoredTradingSession session, int keep, IReadOnlyList<TradingEntry>? journal, DateTimeOffset? time, DateTimeOffset? marketTime)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (journal is not null)
        {
            var now = Text(DateTimeOffset.UtcNow);
            Execute(connection, transaction, "UPDATE trading_events SET undone_at = $t WHERE session_id = $id AND seq >= $k AND undone_at IS NULL",
                ("$t", now), ("$id", session.Id), ("$k", keep));
            Execute(connection, transaction, "UPDATE trades SET undone_at = $t WHERE session_id = $id AND event_seq >= $k AND undone_at IS NULL",
                ("$t", now), ("$id", session.Id), ("$k", keep));
            for (var i = keep; i < journal.Count; i++)
            {
                Insert(connection, transaction, session, i, journal[i], i > 0 ? journal[i - 1].State : null);
            }
        }

        Execute(connection, transaction, "UPDATE trading_sessions SET sim_time = $t, market_time = $m WHERE id = $id",
            ("$t", time is { } t ? Text(t) : null), ("$m", marketTime is { } m ? Text(m) : null), ("$id", session.Id));
        transaction.Commit();
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, StoredTradingSession session, int seq,
        TradingEntry entry, TradingState? previous)
    {
        var state = entry.State;
        var fills = state.Fills.Skip(previous?.Fills.Count ?? 0).ToList();
        var trades = state.Trades.Skip(previous?.Trades.Count ?? 0).ToList();
        Execute(connection, transaction, """
            INSERT INTO trading_events (session_id, seq, sim_time, event, state, fills, trades) VALUES ($id, $q, $t, $e, $s, $f, $r)
            """, ("$id", session.Id), ("$q", seq), ("$t", Text(entry.Time)), ("$e", entry.Event),
            ("$s", JsonSerializer.Serialize(new StateRow(state.Positions, state.Orders, state.Cash, state.LastOrderId), Json)),
            ("$f", fills.Count > 0 ? JsonSerializer.Serialize(fills, Json) : null),
            ("$r", trades.Count > 0 ? JsonSerializer.Serialize(trades, Json) : null));

        foreach (var trade in trades)
        {
            Execute(connection, transaction, """
                INSERT INTO trades (session_id, event_seq, trade_no, symbol, direction, quantity, opened_at, closed_at, entry_price, exit_price,
                                    points, commission, net_profit, initial_risk, is_uncertain, origin)
                VALUES ($id, $q, $n, $s, $d, $c, $o, $x, $ep, $xp, $p, $cm, $np, $r, $u, $or)
                """, ("$id", session.Id), ("$q", seq), ("$n", trade.Id), ("$s", session.Symbol), ("$d", trade.Direction > 0 ? "LONG" : "SHORT"),
                ("$c", trade.Quantity), ("$o", Text(trade.OpenedAt)), ("$x", Text(trade.ClosedAt)), ("$ep", (double)trade.EntryPrice),
                ("$xp", (double)trade.ExitPrice), ("$p", (double)trade.Points), ("$cm", (double)trade.Commission),
                ("$np", (double)trade.NetProfit), ("$r", (double)trade.InitialRisk), ("$u", trade.IsUncertain ? 1 : 0), ("$or", trade.Origin.ToString()));
        }
    }

    /// <summary>Dziennik sesji bez cofniętych wpisów.</summary>
    public IReadOnlyList<TradingEntry> Load(long sessionId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT sim_time, event, state, fills, trades FROM trading_events WHERE session_id = $id AND undone_at IS NULL ORDER BY seq
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        using var reader = command.ExecuteReader();
        var result = new List<TradingEntry>();
        var state = new TradingState { Cash = 0 };
        while (reader.Read())
        {
            var row = JsonSerializer.Deserialize<StateRow>(reader.GetString(2), Json) ?? throw new InvalidDataException("Pusty stan konta");
            state = new TradingState
            {
                Positions = [.. row.Positions],
                Orders = [.. row.Orders],
                Cash = row.Cash,
                LastOrderId = row.LastOrderId,
                Fills = reader.IsDBNull(3) ? state.Fills : state.Fills.AddRange(JsonSerializer.Deserialize<List<TradingFill>>(reader.GetString(3), Json)!),
                Trades = reader.IsDBNull(4) ? state.Trades : state.Trades.AddRange(JsonSerializer.Deserialize<List<ClosedTrade>>(reader.GetString(4), Json)!),
            };
            result.Add(new TradingEntry(Time(reader.GetString(0)), reader.GetString(1), state));
        }

        return result;
    }

    // --- Pomocnicze ---

    private static string Text(DateTimeOffset time) => time.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) => DateTimeOffset.ParseExact(text, "o", CultureInfo.InvariantCulture);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }
}
