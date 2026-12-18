using System.Globalization;
using MarketProfile.Core.Fundamentals;
using Microsoft.Data.Sqlite;

namespace MarketProfile.DataFeed.Fundamentals;

/// <summary>Spółka zapisana w bazie: CIK, nazwa, kiedy ostatnio pobrano jej dane z SEC i branża (kod SIC).</summary>
public sealed record StoredCompany(string Ticker, long Cik, string Name, DateTimeOffset? UpdatedAt,
    string Sic = "", string SicDescription = "", string FiscalYearEnd = "");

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
            CREATE TABLE IF NOT EXISTS fund_filings (
                accession   TEXT PRIMARY KEY, -- numer raportu w EDGAR
                ticker      TEXT NOT NULL,
                form        TEXT NOT NULL,    -- 8-K (tylko z pozycją 2.02 – wyniki) albo 4 (transakcje insiderów)
                filing_date TEXT NOT NULL,    -- yyyy-MM-dd
                accepted_at TEXT,             -- przyjęcie przez EDGAR (UTC, ISO 8601)
                items       TEXT NOT NULL,    -- pozycje 8-K, np. 2.02,9.01
                primary_doc TEXT NOT NULL,
                processed   INTEGER NOT NULL DEFAULT 0 -- formularz 4: 1 = transakcje już odczytane
            );
            CREATE INDEX IF NOT EXISTS ix_fund_filings_ticker ON fund_filings (ticker, form);
            CREATE TABLE IF NOT EXISTS fund_insider_trades (
                accession   TEXT NOT NULL,
                seq         INTEGER NOT NULL, -- kolejna transakcja w formularzu
                ticker      TEXT NOT NULL,
                owner       TEXT NOT NULL,
                relation    TEXT NOT NULL,
                trade_date  TEXT NOT NULL,    -- yyyy-MM-dd
                code        TEXT NOT NULL,    -- P kupno, S sprzedaż, A przyznanie, M opcje, F podatek, G darowizna…
                shares      REAL NOT NULL,
                price       REAL,
                acquired    INTEGER NOT NULL, -- 1 = nabycie (A), 0 = zbycie (D)
                owned_after REAL,
                plan_10b5_1 INTEGER NOT NULL,
                PRIMARY KEY (accession, seq)
            );
            CREATE INDEX IF NOT EXISTS ix_fund_insider_ticker ON fund_insider_trades (ticker, trade_date);
            CREATE TABLE IF NOT EXISTS fund_frames (
                concept TEXT NOT NULL,        -- tag us-gaap, np. Revenues
                unit    TEXT NOT NULL,
                period  TEXT NOT NULL,        -- np. CY2025Q3
                cik     INTEGER NOT NULL,
                value   REAL NOT NULL,
                PRIMARY KEY (concept, unit, period, cik)
            );
            CREATE TABLE IF NOT EXISTS fund_sic_companies (
                sic  TEXT NOT NULL,
                cik  INTEGER NOT NULL,
                name TEXT NOT NULL,
                PRIMARY KEY (sic, cik)
            );
            CREATE TABLE IF NOT EXISTS fund_listed (
                ticker   TEXT PRIMARY KEY, -- zapis SEC (klasa akcji po myślniku, np. BRK-B)
                cik      INTEGER NOT NULL,
                name     TEXT NOT NULL,
                exchange TEXT NOT NULL     -- NYSE, Nasdaq, CBOE, OTC albo pusty
            );
            CREATE INDEX IF NOT EXISTS ix_fund_sic_companies_cik ON fund_sic_companies (cik);
            CREATE TABLE IF NOT EXISTS fund_sic_codes (
                sic    TEXT PRIMARY KEY,   -- kod SIC, np. 3674
                office TEXT NOT NULL,      -- biuro SEC (np. Office of Technology)
                title  TEXT NOT NULL       -- opis branży (ang.)
            );
            CREATE TABLE IF NOT EXISTS fund_peers (
                sic        TEXT NOT NULL,     -- kod SIC branży
                ticker     TEXT NOT NULL,     -- konkurent (zapis SEC), dane w fund_companies / fund_values
                cik        INTEGER NOT NULL,
                name       TEXT NOT NULL,
                rank       INTEGER NOT NULL,  -- 1 = największe przychody kwartału
                updated_at TEXT NOT NULL,     -- UTC, ISO 8601
                PRIMARY KEY (sic, ticker)
            );
            CREATE TABLE IF NOT EXISTS fund_meta (
                key        TEXT PRIMARY KEY,  -- np. frame:Revenues:USD:CY2025Q3, sic:3571
                fetched_at TEXT NOT NULL      -- UTC, ISO 8601
            );
            """;
        command.ExecuteNonQuery();
        Migrate(connection);
    }

    /// <summary>Migracja schematu: kolumny branży w <c>fund_companies</c> (dodane w etapie 2).</summary>
    private static void Migrate(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(fund_companies)";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        foreach (var column in new[] { "sic", "sic_description", "fiscal_year_end" })
        {
            if (!columns.Contains(column))
            {
                using var alter = connection.CreateCommand();
                alter.CommandText = $"ALTER TABLE fund_companies ADD COLUMN {column} TEXT NOT NULL DEFAULT ''";
                alter.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Spółka z bazy (null – jeszcze jej nie ma).</summary>
    public StoredCompany? GetCompany(string ticker)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ticker, cik, name, updated_at, sic, sic_description, fiscal_year_end FROM fund_companies WHERE ticker = $t";
        command.Parameters.AddWithValue("$t", ticker);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        DateTimeOffset? updated = reader.IsDBNull(3)
            ? null
            : DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return new StoredCompany(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), updated,
            reader.GetString(4), reader.GetString(5), reader.GetString(6));
    }

    /// <summary>Branża i rok obrotowy spółki (z <c>submissions</c>).</summary>
    public void SaveCompanyInfo(string ticker, string sic, string sicDescription, string fiscalYearEnd)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE fund_companies SET sic = $s, sic_description = $d, fiscal_year_end = $f WHERE ticker = $t";
        command.Parameters.AddWithValue("$t", ticker);
        command.Parameters.AddWithValue("$s", sic);
        command.Parameters.AddWithValue("$d", sicDescription);
        command.Parameters.AddWithValue("$f", fiscalYearEnd);
        command.ExecuteNonQuery();
    }

    /// <summary>Zapisuje raporty (nowe – dopisuje, znane – bez zmian, z zachowaniem znacznika odczytu).</summary>
    public void SaveFilings(string ticker, IEnumerable<SecFiling> filings)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO fund_filings (accession, ticker, form, filing_date, accepted_at, items, primary_doc)
            VALUES ($a, $t, $f, $d, $at, $i, $p)
            ON CONFLICT (accession) DO NOTHING
            """;
        command.Parameters.AddWithValue("$t", ticker);
        var pA = command.Parameters.Add("$a", SqliteType.Text);
        var pF = command.Parameters.Add("$f", SqliteType.Text);
        var pD = command.Parameters.Add("$d", SqliteType.Text);
        var pAt = command.Parameters.Add("$at", SqliteType.Text);
        var pI = command.Parameters.Add("$i", SqliteType.Text);
        var pP = command.Parameters.Add("$p", SqliteType.Text);
        foreach (var f in filings)
        {
            pA.Value = f.Accession;
            pF.Value = f.Form;
            pD.Value = f.FilingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            pAt.Value = f.AcceptedAt is { } at ? at.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : DBNull.Value;
            pI.Value = f.Items;
            pP.Value = f.PrimaryDocument;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Raporty spółki danego formularza (od najnowszego); <paramref name="unprocessedOnly"/> – tylko jeszcze nieodczytane.</summary>
    public IReadOnlyList<SecFiling> ReadFilings(string ticker, string form, bool unprocessedOnly = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT accession, form, filing_date, accepted_at, items, primary_doc FROM fund_filings " +
                              "WHERE ticker = $t AND form = $f" + (unprocessedOnly ? " AND processed = 0" : string.Empty) +
                              " ORDER BY filing_date DESC";
        command.Parameters.AddWithValue("$t", ticker);
        command.Parameters.AddWithValue("$f", form);
        using var reader = command.ExecuteReader();
        var result = new List<SecFiling>();
        while (reader.Read())
        {
            DateTimeOffset? accepted = reader.IsDBNull(3)
                ? null
                : DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            result.Add(new SecFiling(reader.GetString(0), reader.GetString(1),
                DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture), accepted,
                reader.GetString(4), reader.GetString(5)));
        }

        return result;
    }

    /// <summary>Transakcje z formularza 4 (zastępuje wcześniej zapisane z tego formularza) i oznacza formularz jako odczytany.</summary>
    public void SaveInsiderTrades(string ticker, string accession, IReadOnlyList<InsiderTrade> trades)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM fund_insider_trades WHERE accession = $a";
            delete.Parameters.AddWithValue("$a", accession);
            delete.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO fund_insider_trades (accession, seq, ticker, owner, relation, trade_date, code, shares, price, acquired, owned_after, plan_10b5_1)
                VALUES ($a, $s, $t, $o, $r, $d, $c, $sh, $p, $ac, $oa, $pl)
                """;
            foreach (var t in trades)
            {
                insert.Parameters.Clear();
                insert.Parameters.AddWithValue("$a", accession);
                insert.Parameters.AddWithValue("$s", t.Seq);
                insert.Parameters.AddWithValue("$t", ticker);
                insert.Parameters.AddWithValue("$o", t.Owner);
                insert.Parameters.AddWithValue("$r", t.Relation);
                insert.Parameters.AddWithValue("$d", t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insert.Parameters.AddWithValue("$c", t.Code);
                insert.Parameters.AddWithValue("$sh", t.Shares);
                insert.Parameters.AddWithValue("$p", t.Price is { } price ? price : DBNull.Value);
                insert.Parameters.AddWithValue("$ac", t.Acquired ? 1 : 0);
                insert.Parameters.AddWithValue("$oa", t.OwnedAfter is { } owned ? owned : DBNull.Value);
                insert.Parameters.AddWithValue("$pl", t.Plan10b51 ? 1 : 0);
                insert.ExecuteNonQuery();
            }
        }

        using (var mark = connection.CreateCommand())
        {
            mark.CommandText = "UPDATE fund_filings SET processed = 1 WHERE accession = $a";
            mark.Parameters.AddWithValue("$a", accession);
            mark.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Transakcje insiderów spółki od dnia <paramref name="from"/> (od najnowszej).</summary>
    public IReadOnlyList<InsiderTrade> ReadInsiderTrades(string ticker, DateOnly from)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT accession, seq, owner, relation, trade_date, code, shares, price, acquired, owned_after, plan_10b5_1
            FROM fund_insider_trades WHERE ticker = $t AND trade_date >= $f ORDER BY trade_date DESC, accession, seq
            """;
        command.Parameters.AddWithValue("$t", ticker);
        command.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var result = new List<InsiderTrade>();
        while (reader.Read())
        {
            result.Add(new InsiderTrade(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                DateOnly.ParseExact(reader.GetString(4), "yyyy-MM-dd", CultureInfo.InvariantCulture), reader.GetString(5),
                reader.GetDouble(6), reader.IsDBNull(7) ? null : reader.GetDouble(7), reader.GetInt64(8) != 0,
                reader.IsDBNull(9) ? null : reader.GetDouble(9), reader.GetInt64(10) != 0));
        }

        return result;
    }

    /// <summary>Kiedy pobrano dane bufora (frames, lista spółek SIC); null – jeszcze nie.</summary>
    public DateTimeOffset? GetFetchedAt(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT fetched_at FROM fund_meta WHERE key = $k";
        command.Parameters.AddWithValue("$k", key);
        return command.ExecuteScalar() is string text
            ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            : null;
    }

    /// <summary>Wartości pozycji za okres dla wszystkich spółek (zastępuje poprzednie) i data pobrania.</summary>
    public void SaveFrame(string concept, string unit, string period, IReadOnlyDictionary<long, double> values)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM fund_frames WHERE concept = $c AND unit = $u AND period = $p",
            ("$c", concept), ("$u", unit), ("$p", period));
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO fund_frames (concept, unit, period, cik, value) VALUES ($c, $u, $p, $k, $v)";
            insert.Parameters.AddWithValue("$c", concept);
            insert.Parameters.AddWithValue("$u", unit);
            insert.Parameters.AddWithValue("$p", period);
            var pK = insert.Parameters.Add("$k", SqliteType.Integer);
            var pV = insert.Parameters.Add("$v", SqliteType.Real);
            foreach (var (cik, value) in values)
            {
                pK.Value = cik;
                pV.Value = value;
                insert.ExecuteNonQuery();
            }
        }

        SetFetched(connection, $"frame:{concept}:{unit}:{period}");
        transaction.Commit();
    }

    public IReadOnlyDictionary<long, double> ReadFrame(string concept, string unit, string period)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cik, value FROM fund_frames WHERE concept = $c AND unit = $u AND period = $p";
        command.Parameters.AddWithValue("$c", concept);
        command.Parameters.AddWithValue("$u", unit);
        command.Parameters.AddWithValue("$p", period);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<long, double>();
        while (reader.Read())
        {
            result[reader.GetInt64(0)] = reader.GetDouble(1);
        }

        return result;
    }

    /// <summary>Spółki z kodem SIC (zastępuje poprzednią listę) i data pobrania.</summary>
    public void SaveSicCompanies(string sic, IReadOnlyDictionary<long, string> companies)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM fund_sic_companies WHERE sic = $s", ("$s", sic));
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO fund_sic_companies (sic, cik, name) VALUES ($s, $k, $n)";
            insert.Parameters.AddWithValue("$s", sic);
            var pK = insert.Parameters.Add("$k", SqliteType.Integer);
            var pN = insert.Parameters.Add("$n", SqliteType.Text);
            foreach (var (cik, name) in companies)
            {
                pK.Value = cik;
                pN.Value = name;
                insert.ExecuteNonQuery();
            }
        }

        SetFetched(connection, $"sic:{sic}");
        transaction.Commit();
    }

    public IReadOnlyDictionary<long, string> ReadSicCompanies(string sic)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cik, name FROM fund_sic_companies WHERE sic = $s";
        command.Parameters.AddWithValue("$s", sic);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<long, string>();
        while (reader.Read())
        {
            result[reader.GetInt64(0)] = reader.GetString(1);
        }

        return result;
    }

    /// <summary>Lista spółek notowanych (zastępuje poprzednią) i data pobrania („listed”).</summary>
    public void SaveListedCompanies(IReadOnlyList<ListedCompany> companies)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM fund_listed");
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT OR REPLACE INTO fund_listed (ticker, cik, name, exchange) VALUES ($t, $k, $n, $e)";
            var pT = insert.Parameters.Add("$t", SqliteType.Text);
            var pK = insert.Parameters.Add("$k", SqliteType.Integer);
            var pN = insert.Parameters.Add("$n", SqliteType.Text);
            var pE = insert.Parameters.Add("$e", SqliteType.Text);
            foreach (var company in companies)
            {
                pT.Value = company.Ticker;
                pK.Value = company.Cik;
                pN.Value = company.Name;
                pE.Value = company.Exchange;
                insert.ExecuteNonQuery();
            }
        }

        SetFetched(connection, ListedKey);
        transaction.Commit();
    }

    /// <summary>Klucz świeżości listy spółek w <c>fund_meta</c>.</summary>
    public const string ListedKey = "listed";

    /// <summary>Klucz świeżości listy kodów SIC w <c>fund_meta</c>.</summary>
    public const string SicCodesKey = "sic-codes";

    /// <summary>Kody SIC z opisami (zastępuje poprzednie) i data pobrania („sic-codes”).</summary>
    public void SaveSicCodes(IReadOnlyList<SicCode> codes)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM fund_sic_codes");
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT OR REPLACE INTO fund_sic_codes (sic, office, title) VALUES ($s, $o, $t)";
            var pS = insert.Parameters.Add("$s", SqliteType.Text);
            var pO = insert.Parameters.Add("$o", SqliteType.Text);
            var pT = insert.Parameters.Add("$t", SqliteType.Text);
            foreach (var code in codes)
            {
                pS.Value = code.Code;
                pO.Value = code.Office;
                pT.Value = code.Title;
                insert.ExecuteNonQuery();
            }
        }

        SetFetched(connection, SicCodesKey);
        transaction.Commit();
    }

    public IReadOnlyList<SicCode> ReadSicCodes()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sic, office, title FROM fund_sic_codes ORDER BY sic";
        using var reader = command.ExecuteReader();
        var result = new List<SicCode>();
        while (reader.Read())
        {
            result.Add(new SicCode(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return result;
    }

    /// <summary>
    /// Spółki notowane z kodem SIC: z listy EDGAR po kodzie (<c>fund_sic_companies</c>), a dla obserwowanych także z
    /// <c>fund_companies</c> (submissions); opis kodu z <c>fund_sic_codes</c>. Spółka bez znanego kodu – Sic = null.
    /// </summary>
    public IReadOnlyList<ListedCompany> ReadListedCompanies()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.ticker, l.cik, l.name, l.exchange,
                   COALESCE(NULLIF(c.sic, ''), (SELECT MIN(s.sic) FROM fund_sic_companies s WHERE s.cik = l.cik)) AS sic
            FROM fund_listed l
            LEFT JOIN fund_companies c ON c.ticker = l.ticker
            """;
        var titles = ReadSicCodes().ToDictionary(c => c.Code.TrimStart('0'), c => c.Title);
        using var reader = command.ExecuteReader();
        var result = new List<ListedCompany>();
        while (reader.Read())
        {
            var sic = reader.IsDBNull(4) ? null : reader.GetString(4);
            result.Add(new ListedCompany(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), sic,
                sic is null ? null : titles.GetValueOrDefault(sic.TrimStart('0'))));
        }

        return result;
    }

    /// <summary>Ticker spółek notowanych po CIK (pierwszy z listy SEC – główna klasa akcji).</summary>
    public IReadOnlyDictionary<long, string> ReadListedTickersByCik()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cik, ticker FROM fund_listed ORDER BY rowid";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<long, string>();
        while (reader.Read())
        {
            result.TryAdd(reader.GetInt64(0), reader.GetString(1));
        }

        return result;
    }

    /// <summary>Konkurenci branży (zastępuje poprzedni skład).</summary>
    public void SavePeers(string sic, IReadOnlyList<IndustryPeer> peers)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM fund_peers WHERE sic = $s", ("$s", sic));
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT OR REPLACE INTO fund_peers (sic, ticker, cik, name, rank, updated_at) VALUES ($s, $t, $k, $n, $r, $u)";
            insert.Parameters.AddWithValue("$s", sic);
            insert.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            var pT = insert.Parameters.Add("$t", SqliteType.Text);
            var pK = insert.Parameters.Add("$k", SqliteType.Integer);
            var pN = insert.Parameters.Add("$n", SqliteType.Text);
            var pR = insert.Parameters.Add("$r", SqliteType.Integer);
            foreach (var peer in peers)
            {
                pT.Value = peer.Ticker;
                pK.Value = peer.Cik;
                pN.Value = peer.Name;
                pR.Value = peer.Rank;
                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    /// <summary>Konkurenci branży według miejsca (pusta lista – jeszcze nie wyznaczeni).</summary>
    public IReadOnlyList<IndustryPeer> ReadPeers(string sic)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cik, ticker, name, rank FROM fund_peers WHERE sic = $s ORDER BY rank";
        command.Parameters.AddWithValue("$s", sic);
        using var reader = command.ExecuteReader();
        var result = new List<IndustryPeer>();
        while (reader.Read())
        {
            result.Add(new IndustryPeer(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3)));
        }

        return result;
    }

    private static void SetFetched(SqliteConnection connection, string key) =>
        Execute(connection, "INSERT INTO fund_meta (key, fetched_at) VALUES ($k, $f) ON CONFLICT (key) DO UPDATE SET fetched_at = excluded.fetched_at",
            ("$k", key), ("$f", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)));

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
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
