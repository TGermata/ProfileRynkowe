using System.Globalization;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>Wpisy użytkownika przy transakcji.</summary>
/// <param name="FollowedPlan">Czy transakcja była zgodna z planem; null – nie oceniono.</param>
public sealed record TradeNote(string Setup, string Text, bool? FollowedPlan)
{
    public static TradeNote Empty { get; } = new(string.Empty, string.Empty, null);
}

/// <summary>Transakcja w dzienniku: wynik, wyliczenia z danych rynku (null – jeszcze niepoliczone) i wpisy użytkownika.</summary>
/// <param name="Id">Klucz w tabeli <c>trades</c>.</param>
public sealed record JournalTrade(long Id, ClosedTrade Trade, TradeContext? Context, TradeExcursion? Excursion, TradeNote Note);

/// <summary>
/// Dziennik transakcji: tabela <c>trades</c> i dopisane do niej szczegóły (<c>trade_details</c>). Wyliczenia i wpisy użytkownika zapisują się osobno,
/// więc ponowne przeliczenie nie rusza notatek. Transakcje cofnięte razem z czasem symulacji nie są zwracane.
/// </summary>
public sealed partial class TradingStore
{
    private static void EnsureJournal(SqliteConnection connection) => Execute(connection, null, """
        CREATE TABLE IF NOT EXISTS trade_details (
            trade_id          INTEGER PRIMARY KEY REFERENCES trades(id),
            mae               REAL,     -- największy ruch przeciw pozycji, punkty na kontrakt (>= 0)
            mfe               REAL,     -- największy ruch na korzyść, punkty na kontrakt (>= 0)
            is_approximate    INTEGER,  -- 1 = część danych to świece 1-min
            session           TEXT,     -- kontekst TPO w chwili wejścia (NULL = poza sesją albo niepoliczony)
            trading_date      TEXT,     -- RRRR-MM-DD
            letter            TEXT,
            tpo_minutes       INTEGER,
            poc               REAL,
            vah               REAL,
            val               REAL,
            entry_vs_va       TEXT,     -- AboveValue / InValue / BelowValue / None
            prev_poc          REAL,
            prev_vah          REAL,
            prev_val          REAL,
            entry_vs_prev_va  TEXT,     -- także AboveRange / BelowRange
            open_vs_prev_va   TEXT,
            open_type         TEXT,     -- None przed końcem litery B
            open_direction    INTEGER,
            nearest_level     TEXT,
            nearest_price     REAL,
            setup             TEXT NOT NULL DEFAULT '',
            note              TEXT NOT NULL DEFAULT '',
            followed_plan     INTEGER   -- 1 = tak, 0 = nie, NULL = nie oceniono
        );
        """);

    /// <summary>Transakcje sesji według czasu wejścia.</summary>
    public IReadOnlyList<JournalTrade> Trades(long sessionId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.id, t.trade_no, t.direction, t.quantity, t.opened_at, t.closed_at, t.entry_price, t.exit_price, t.points, t.commission,
                   t.net_profit, t.initial_risk, t.is_uncertain, t.origin,
                   d.mae, d.mfe, d.is_approximate, d.session, d.trading_date, d.letter, d.tpo_minutes, d.poc, d.vah, d.val, d.entry_vs_va,
                   d.prev_poc, d.prev_vah, d.prev_val, d.entry_vs_prev_va, d.open_vs_prev_va, d.open_type, d.open_direction,
                   d.nearest_level, d.nearest_price, d.setup, d.note, d.followed_plan
            FROM trades t LEFT JOIN trade_details d ON d.trade_id = t.id
            WHERE t.session_id = $id AND t.undone_at IS NULL ORDER BY t.opened_at, t.trade_no
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        using var r = command.ExecuteReader();

        decimal Number(string name) => (decimal)Math.Round(r.GetDouble(r.GetOrdinal(name)), 8);
        decimal? NumberOrNull(string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Number(name);
        string? TextOrNull(string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetString(r.GetOrdinal(name));
        int? IntOrNull(string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetInt32(r.GetOrdinal(name));
        T Value<T>(string name) where T : struct, Enum => Enum.TryParse<T>(TextOrNull(name), out var value) ? value : default;

        var result = new List<JournalTrade>();
        while (r.Read())
        {
            var trade = new ClosedTrade
            {
                Id = IntOrNull("trade_no")!.Value,
                Direction = TextOrNull("direction") == "LONG" ? 1 : -1,
                Quantity = IntOrNull("quantity")!.Value,
                OpenedAt = Time(TextOrNull("opened_at")!),
                ClosedAt = Time(TextOrNull("closed_at")!),
                EntryPrice = Number("entry_price"),
                ExitPrice = Number("exit_price"),
                Points = Number("points"),
                Commission = Number("commission"),
                NetProfit = Number("net_profit"),
                InitialRisk = Number("initial_risk"),
                IsUncertain = IntOrNull("is_uncertain") == 1,
                Origin = Value<OrderOrigin>("origin"),
            };
            var excursion = NumberOrNull("mae") is { } mae && NumberOrNull("mfe") is { } mfe
                ? new TradeExcursion(mae, mfe, IntOrNull("is_approximate") == 1)
                : null;
            var context = TextOrNull("session") is { } session && TextOrNull("trading_date") is { } date && TextOrNull("letter") is { Length: 1 } letter
                ? new TradeContext
                {
                    Session = session,
                    TradingDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Letter = letter[0],
                    TpoMinutes = IntOrNull("tpo_minutes") ?? 0,
                    Poc = NumberOrNull("poc"),
                    ValueAreaHigh = NumberOrNull("vah"),
                    ValueAreaLow = NumberOrNull("val"),
                    EntryVsValue = Value<ValueLocation>("entry_vs_va"),
                    PreviousPoc = NumberOrNull("prev_poc"),
                    PreviousValueAreaHigh = NumberOrNull("prev_vah"),
                    PreviousValueAreaLow = NumberOrNull("prev_val"),
                    EntryVsPreviousValue = Value<ValueLocation>("entry_vs_prev_va"),
                    OpenVsPreviousValue = Value<ValueLocation>("open_vs_prev_va"),
                    OpenType = Value<OpenType>("open_type"),
                    OpenDirection = IntOrNull("open_direction") ?? 0,
                    NearestLevel = TextOrNull("nearest_level"),
                    NearestLevelPrice = NumberOrNull("nearest_price"),
                }
                : null;
            var note = new TradeNote(TextOrNull("setup") ?? string.Empty, TextOrNull("note") ?? string.Empty,
                IntOrNull("followed_plan") is { } plan ? plan == 1 : null);
            result.Add(new JournalTrade(r.GetInt64(0), trade, context, excursion, note));
        }

        return result;
    }

    /// <summary>Zapisuje wyliczenia; wpisy użytkownika zostają.</summary>
    public void SaveAnalysis(long tradeId, TradeContext? context, TradeExcursion excursion)
    {
        (string Column, object? Value)[] values =
        [
            ("mae", (double)excursion.Adverse), ("mfe", (double)excursion.Favorable), ("is_approximate", excursion.IsApproximate ? 1 : 0),
            ("session", context?.Session), ("trading_date", context?.TradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("letter", context?.Letter.ToString()), ("tpo_minutes", context?.TpoMinutes),
            ("poc", (double?)context?.Poc), ("vah", (double?)context?.ValueAreaHigh), ("val", (double?)context?.ValueAreaLow),
            ("entry_vs_va", context?.EntryVsValue.ToString()),
            ("prev_poc", (double?)context?.PreviousPoc), ("prev_vah", (double?)context?.PreviousValueAreaHigh),
            ("prev_val", (double?)context?.PreviousValueAreaLow), ("entry_vs_prev_va", context?.EntryVsPreviousValue.ToString()),
            ("open_vs_prev_va", context?.OpenVsPreviousValue.ToString()), ("open_type", context?.OpenType.ToString()),
            ("open_direction", context?.OpenDirection), ("nearest_level", context?.NearestLevel), ("nearest_price", (double?)context?.NearestLevelPrice),
        ];
        Upsert(tradeId, values);
    }

    /// <summary>Zapisuje wpisy użytkownika; wyliczenia zostają.</summary>
    public void SaveNote(long tradeId, TradeNote note) => Upsert(tradeId,
        [("setup", note.Setup), ("note", note.Text), ("followed_plan", note.FollowedPlan is { } plan ? plan ? 1 : 0 : null)]);

    /// <summary>Użyte już nazwy setupów, od najczęstszej.</summary>
    public IReadOnlyList<string> Setups()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT setup FROM trade_details WHERE setup <> '' GROUP BY setup ORDER BY COUNT(*) DESC, setup";
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private void Upsert(long tradeId, (string Column, object? Value)[] values)
    {
        using var connection = Open();
        var columns = string.Join(", ", values.Select(v => v.Column));
        var names = string.Join(", ", values.Select(v => "$" + v.Column));
        var updates = string.Join(", ", values.Select(v => $"{v.Column} = excluded.{v.Column}"));
        Execute(connection, null, $"INSERT INTO trade_details (trade_id, {columns}) VALUES ($trade, {names}) ON CONFLICT (trade_id) DO UPDATE SET {updates}",
            [("$trade", tradeId), .. values.Select(v => ("$" + v.Column, v.Value))]);
    }
}
