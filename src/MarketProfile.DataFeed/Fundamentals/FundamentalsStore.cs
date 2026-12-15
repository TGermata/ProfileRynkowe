using System.Globalization;
using MarketProfile.Core.Fundamentals;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Fundamentals;

/// <summary>Spółka zapisana w bazie: CIK, nazwa i kiedy ostatnio pobrano jej dane z SEC.</summary>
public sealed record StoredCompany(string Ticker, long Cik, string Name, DateTimeOffset? UpdatedAt);

/// <summary>
/// Dane fundamentalne w głównej bazie (do zakładki „Fundamenty” i do analizy poza aplikacją):
/// <c>fund_companies</c> – ticker, CIK, nazwa; <c>fund_values</c> – kwartalne wartości pozycji (format „długi”:
/// jeden wiersz = spółka × pozycja × koniec kwartału; stany bilansowe – na dzień). Dane spółki są przy każdym
/// pobraniu zastępowane w całości (SEC poprawia wcześniejsze okresy).
/// </summary>
public sealed class FundamentalsStore
{
    private readonly string _connectionString;

    /// <summary>Otwiera (lub tworzy) tabele w podanym pliku bazy.</summary>
    public FundamentalsStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS fund_companies (
                ticker     TEXT PRIMARY KEY, -- symbol jak w SEC (klasa akcji po myślniku, np. BRK-B)
                cik        INTEGER NOT NULL, -- numer spółki w SEC EDGAR
                name       TEXT NOT NULL,
                updated_at TEXT              -- ostatnie pobranie danych z SEC (UTC, ISO 8601); NULL – jeszcze nie pobrano
            );
            CREATE TABLE IF NOT EXISTS fund_values (
                ticker     TEXT NOT NULL,
                metric     TEXT NOT NULL,    -- Revenue, NetIncome, EpsDiluted, Cash, SharesOutstanding…
                period_end TEXT NOT NULL,    -- koniec kwartału / dzień stanu, yyyy-MM-dd
                value      REAL NOT NULL,    -- USD, USD na akcję albo liczba akcji
                derived    INTEGER NOT NULL, -- 1 = wyliczone z okresów narastających (np. Q4 = rok − 9 miesięcy)
                PRIMARY KEY (ticker, metric, period_end)
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Spółka z bazy (null – jeszcze jej nie ma).</summary>
    public StoredCompany? GetCompany(string ticker)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ticker, cik, name, updated_at FROM fund_companies WHERE ticker = $t";
        command.Parameters.AddWithValue("$t", ticker);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        DateTimeOffset? updated = reader.IsDBNull(3)
            ? null
            : DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return new StoredCompany(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), updated);
    }

    /// <summary>Zapisuje spółkę (CIK i nazwę) bez zmiany daty pobrania danych.</summary>
    public void SaveCompany(string ticker, long cik, string name)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO fund_companies (ticker, cik, name) VALUES ($t, $c, $n)
            ON CONFLICT (ticker) DO UPDATE SET cik = excluded.cik, name = excluded.name
            """;
        command.Parameters.AddWithValue("$t", ticker);
        command.Parameters.AddWithValue("$c", cik);
        command.Parameters.AddWithValue("$n", name);
        command.ExecuteNonQuery();
    }

    /// <summary>Zastępuje wszystkie wartości spółki nowymi i zapisuje datę pobrania. Zwraca liczbę zapisanych wierszy.</summary>
    public int ReplaceValues(string ticker, CompanySeries series, DateTimeOffset updatedAt)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM fund_values WHERE ticker = $t";
            delete.Parameters.AddWithValue("$t", ticker);
            delete.ExecuteNonQuery();
        }

        var saved = 0;
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO fund_values (ticker, metric, period_end, value, derived) VALUES ($t, $m, $e, $v, $d)";
            insert.Parameters.AddWithValue("$t", ticker);
            var pMetric = insert.Parameters.Add("$m", SqliteType.Text);
            var pEnd = insert.Parameters.Add("$e", SqliteType.Text);
            var pValue = insert.Parameters.Add("$v", SqliteType.Real);
            var pDerived = insert.Parameters.Add("$d", SqliteType.Integer);
            foreach (var (metric, values) in series.All)
            {
                pMetric.Value = metric.ToString();
                foreach (var value in values)
                {
                    pEnd.Value = value.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    pValue.Value = value.Value;
                    pDerived.Value = value.Derived ? 1 : 0;
                    saved += insert.ExecuteNonQuery();
                }
            }
        }

        using (var update = connection.CreateCommand())
        {
            update.CommandText = "UPDATE fund_companies SET updated_at = $u WHERE ticker = $t";
            update.Parameters.AddWithValue("$t", ticker);
            update.Parameters.AddWithValue("$u", updatedAt.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
            update.ExecuteNonQuery();
        }

        transaction.Commit();
        return saved;
    }

    /// <summary>Serie spółki z bazy (puste, gdy jeszcze nie pobrano).</summary>
    public CompanySeries ReadSeries(string ticker)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT metric, period_end, value, derived FROM fund_values WHERE ticker = $t ORDER BY metric, period_end";
        command.Parameters.AddWithValue("$t", ticker);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<FundamentalMetric, List<PeriodValue>>();
        while (reader.Read())
        {
            if (!Enum.TryParse<FundamentalMetric>(reader.GetString(0), out var metric))
            {
                continue; // pozycja z nowszej wersji aplikacji
            }

            var end = DateOnly.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!result.TryGetValue(metric, out var list))
            {
                result[metric] = list = [];
            }

            list.Add(new PeriodValue(end, reader.GetDouble(2), reader.GetInt64(3) != 0));
        }

        return new CompanySeries(result.ToDictionary(p => p.Key, p => (IReadOnlyList<PeriodValue>)p.Value));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
