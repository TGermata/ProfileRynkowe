using System.Globalization;
using MarketProfile.Core;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Słabe (istotne) poziomy cenowe – tabela <c>weak_levels</c>: poziomy, które nie zostały jeszcze unieważnione przez
/// późniejszą cenę (do analizy). Poziom unieważniony jest z tabeli usuwany.
/// Sesja na żywo i symulacja mają osobne bazy (<see cref="LivePath"/>, <see cref="SimulationPath"/>) – analiza
/// w symulacji nie zmienia poziomów sesji na żywo.
/// </summary>
public sealed class WeakLevelStore
{
    private const string OccurredFormat = "yyyy-MM-dd'T'HH:mm:ss";
    private readonly string _connectionString;

    /// <summary>Otwiera (lub tworzy) bazę poziomów w podanym pliku.</summary>
    public WeakLevelStore(string filePath)
    {
        FilePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS weak_levels (
                symbol       TEXT NOT NULL,
                kind         TEXT NOT NULL,   -- WEAK_HIGH / WEAK_LOW / WEAK_PROFILE
                side         TEXT NOT NULL,   -- HIGH / LOW
                trading_date TEXT NOT NULL,   -- yyyy-MM-dd
                price        REAL NOT NULL,   -- poziom ceny
                occurred_at  TEXT NOT NULL,   -- czas wystąpienia zdarzenia (czas giełdy), yyyy-MM-ddTHH:mm:ss
                created_at   TEXT NOT NULL,   -- kiedy zapisano (UTC, ISO 8601)
                PRIMARY KEY (symbol, kind, side, trading_date)
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Ścieżka pliku bazy.</summary>
    public string FilePath { get; }

    /// <summary>Poziomy sesji na żywo – w głównej bazie danych rynkowych.</summary>
    public static string LivePath => MarketDataStore.DefaultPath;

    /// <summary>Poziomy symulacji – osobny plik obok głównej bazy.</summary>
    public static string SimulationPath => Path.Combine(Path.GetDirectoryName(MarketDataStore.DefaultPath)!, "simulation.db");

    /// <summary>Zapisuje słaby poziom (ten sam rodzaj, strona i dzień – nadpisuje cenę i czas).</summary>
    public void Save(string symbol, WeakLevel level)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO weak_levels (symbol, kind, side, trading_date, price, occurred_at, created_at)
            VALUES ($s, $k, $sd, $d, $p, $o, $c)
            ON CONFLICT (symbol, kind, side, trading_date) DO UPDATE SET
                price = excluded.price, occurred_at = excluded.occurred_at
            """;
        AddKey(command, symbol, level);
        command.Parameters.AddWithValue("$p", (double)level.Price);
        command.Parameters.AddWithValue("$o", level.OccurredAt.ToString(OccurredFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$c", DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    /// <summary>Usuwa poziom (unieważniony przez późniejszą cenę).</summary>
    public void Delete(string symbol, WeakLevel level)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM weak_levels WHERE symbol = $s AND kind = $k AND side = $sd AND trading_date = $d
            """;
        AddKey(command, symbol, level);
        command.ExecuteNonQuery();
    }

    /// <summary>Usuwa wszystkie poziomy instrumentu. Zwraca liczbę usuniętych.</summary>
    public int DeleteAll(string symbol)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM weak_levels WHERE symbol = $s";
        command.Parameters.AddWithValue("$s", symbol);
        return command.ExecuteNonQuery();
    }

    /// <summary>Obowiązujące słabe poziomy instrumentu (wg daty handlowej).</summary>
    public IReadOnlyList<WeakLevel> Read(string symbol)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT kind, side, trading_date, price, occurred_at FROM weak_levels
            WHERE symbol = $s ORDER BY trading_date, kind, side
            """;
        command.Parameters.AddWithValue("$s", symbol);

        var result = new List<WeakLevel>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (ParseKind(reader.GetString(0)) is not { } kind)
            {
                continue; // rodzaj z nowszej wersji aplikacji
            }

            result.Add(new WeakLevel(
                kind,
                reader.GetString(1) == "LOW" ? LevelSide.Low : LevelSide.High,
                (decimal)Math.Round(reader.GetDouble(3), 8),
                DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime.ParseExact(reader.GetString(4), OccurredFormat, CultureInfo.InvariantCulture)));
        }

        return result;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void AddKey(SqliteCommand command, string symbol, WeakLevel level)
    {
        command.Parameters.AddWithValue("$s", symbol);
        command.Parameters.AddWithValue("$k", level.Name);
        command.Parameters.AddWithValue("$sd", level.Side == LevelSide.Low ? "LOW" : "HIGH");
        command.Parameters.AddWithValue("$d", level.TradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static WeakLevelKind? ParseKind(string name) => name switch
    {
        "WEAK_HIGH" => WeakLevelKind.WeakHigh,
        "WEAK_LOW" => WeakLevelKind.WeakLow,
        "WEAK_PROFILE" => WeakLevelKind.WeakProfile,
        _ => null,
    };
}
