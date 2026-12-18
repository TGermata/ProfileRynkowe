using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MarketProfile.Core.Fundamentals;

namespace MarketProfile.DataFeed.Fundamentals;

/// <summary>Spółka w SEC: numer CIK i nazwa.</summary>
public sealed record SecCompany(string Ticker, long Cik, string Name);

/// <summary>Dane spółki z <c>submissions</c>: kod i opis branży (SIC), koniec roku obrotowego (MMDD) i ostatnie raporty.</summary>
public sealed record SecSubmissions(string Sic, string SicDescription, string FiscalYearEnd, IReadOnlyList<SecFiling> Filings);

/// <summary>Kod SIC z listy SEC: kod (np. 3674), biuro SEC i opis (po angielsku).</summary>
public sealed record SicCode(string Code, string Office, string Title);

/// <summary>Wynik pobrania: wartość albo czytelny powód błędu.</summary>
public sealed record SecResult<T>(T? Value, string? Error) where T : class
{
    public static SecResult<T> Fail(string error) => new(null, error);
}

/// <summary>
/// Dane fundamentalne spółek z USA z SEC EDGAR (darmowe, bez klucza): mapa ticker → CIK (<c>company_tickers.json</c>)
/// i wszystkie fakty XBRL spółki (<c>companyfacts</c>). SEC wymaga nagłówka User-Agent z nazwą i adresem e-mail
/// (wpisywanym przez użytkownika w ustawieniach) i ogranicza ruch do 10 zapytań na sekundę – zapytania idą
/// pojedynczo, co najmniej 150 ms jedno po drugim. Klasa nie rzuca wyjątków na błędy sieci.
/// </summary>
public sealed class SecEdgarClient
{
    private const string TickersUrl = "https://www.sec.gov/files/company_tickers.json";
    private const string TickersExchangeUrl = "https://www.sec.gov/files/company_tickers_exchange.json";
    private const string SicCodesUrl = "https://www.sec.gov/search-filings/standard-industrial-classification-sic-code-list";
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(150);
    private static readonly HttpClient Shared = CreateClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;

    private readonly HttpClient _http;
    private readonly string _userAgent;

    public SecEdgarClient(string userAgent, HttpClient? http = null)
    {
        _userAgent = userAgent.Trim();
        _http = http ?? Shared;
    }

    /// <summary>Adres faktów XBRL spółki.</summary>
    public static Uri CompanyFactsUrl(long cik) => new($"https://data.sec.gov/api/xbrl/companyfacts/CIK{cik:D10}.json");

    /// <summary>Ticker w zapisie SEC: wielkie litery, klasa akcji po myślniku (IB „BRK B” → „BRK-B”).</summary>
    public static string NormalizeTicker(string ticker) => ticker.Trim().ToUpperInvariant().Replace(' ', '-').Replace('.', '-');

    /// <summary>Wszystkie spółki z mapy SEC (klucz – ticker w zapisie <see cref="NormalizeTicker"/>).</summary>
    public async Task<SecResult<IReadOnlyDictionary<string, SecCompany>>> GetTickersAsync(CancellationToken token = default)
    {
        var (json, error) = await GetAsync(new Uri(TickersUrl), token).ConfigureAwait(false);
        return json is null ? SecResult<IReadOnlyDictionary<string, SecCompany>>.Fail(error!) : ParseTickers(json);
    }

    /// <summary>Spółki notowane z giełdą (company_tickers_exchange.json, ok. 10 tys.) – bez kodu SIC.</summary>
    public async Task<SecResult<IReadOnlyList<ListedCompany>>> GetListedCompaniesAsync(CancellationToken token = default)
    {
        var (json, error) = await GetAsync(new Uri(TickersExchangeUrl), token).ConfigureAwait(false);
        return json is null ? SecResult<IReadOnlyList<ListedCompany>>.Fail(error!) : ParseListedCompanies(json);
    }

    /// <summary>Lista kodów SIC (strona SEC z tabelą: kod, biuro, opis).</summary>
    public async Task<SecResult<IReadOnlyList<SicCode>>> GetSicCodesAsync(CancellationToken token = default)
    {
        var (html, error) = await GetAsync(new Uri(SicCodesUrl), token).ConfigureAwait(false);
        if (html is null)
        {
            return SecResult<IReadOnlyList<SicCode>>.Fail(error!);
        }

        var codes = ParseSicCodes(html);
        return codes.Count > 0 ? new SecResult<IReadOnlyList<SicCode>>(codes, null) : SecResult<IReadOnlyList<SicCode>>.Fail("nieczytelna lista kodów SIC z SEC");
    }

    /// <summary>Odczyt {"fields":["cik","name","ticker","exchange"],"data":[[320193,"Apple Inc.","AAPL","Nasdaq"],…]} (kolejność pól z „fields”).</summary>
    public static SecResult<IReadOnlyList<ListedCompany>> ParseListedCompanies(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var fields = root.GetProperty("fields").EnumerateArray().Select(f => f.GetString() ?? string.Empty).ToList();
            int Index(string name) => fields.FindIndex(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
            var (iCik, iName, iTicker, iExchange) = (Index("cik"), Index("name"), Index("ticker"), Index("exchange"));
            if (iCik < 0 || iTicker < 0)
            {
                return SecResult<IReadOnlyList<ListedCompany>>.Fail("nieczytelna lista spółek z SEC (brak pól cik/ticker)");
            }

            static string Text(JsonElement row, int i) =>
                i >= 0 && i < row.GetArrayLength() && row[i].ValueKind == JsonValueKind.String ? row[i].GetString() ?? string.Empty : string.Empty;

            var result = new Dictionary<string, ListedCompany>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in root.GetProperty("data").EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || iCik >= row.GetArrayLength() || row[iCik].ValueKind != JsonValueKind.Number || !row[iCik].TryGetInt64(out var cik) ||
                    Text(row, iTicker) is not { Length: > 0 } ticker)
                {
                    continue;
                }

                var key = NormalizeTicker(ticker);
                result.TryAdd(key, new ListedCompany(key, cik, Text(row, iName), Text(row, iExchange), null, null));
            }

            return new SecResult<IReadOnlyList<ListedCompany>>([.. result.Values], null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return SecResult<IReadOnlyList<ListedCompany>>.Fail("nieczytelna lista spółek z SEC");
        }
    }

    /// <summary>Odczyt tabeli kodów SIC ze strony SEC: wiersze &lt;tr&gt;&lt;td&gt;kod&lt;/td&gt;&lt;td&gt;biuro&lt;/td&gt;&lt;td&gt;opis&lt;/td&gt;.</summary>
    public static IReadOnlyList<SicCode> ParseSicCodes(string html)
    {
        var result = new List<SicCode>();
        foreach (Match m in Regex.Matches(html, @"<tr[^>]*>\s*<td[^>]*>\s*(\d{3,4})\s*</td>\s*<td[^>]*>(.*?)</td>\s*<td[^>]*>(.*?)</td>",
                     RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            static string Clean(string s) => WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", string.Empty)).Trim();
            result.Add(new SicCode(m.Groups[1].Value, Clean(m.Groups[2].Value), Clean(m.Groups[3].Value)));
        }

        return [.. result.DistinctBy(c => c.Code)];
    }

    /// <summary>Fakty XBRL spółki złożone w kwartalne serie (<see cref="FundamentalMetrics.Build"/>).</summary>
    public async Task<SecResult<CompanySeries>> GetCompanySeriesAsync(long cik, CancellationToken token = default)
    {
        var (json, error) = await GetAsync(CompanyFactsUrl(cik), token).ConfigureAwait(false);
        return json is null ? SecResult<CompanySeries>.Fail(error!) : ParseCompanyFacts(json);
    }

    /// <summary>Kod SIC, rok obrotowy i ostatnie raporty spółki (około 1000 ostatnich).</summary>
    public async Task<SecResult<SecSubmissions>> GetSubmissionsAsync(long cik, CancellationToken token = default)
    {
        var (json, error) = await GetAsync(new Uri($"https://data.sec.gov/submissions/CIK{cik:D10}.json"), token).ConfigureAwait(false);
        return json is null ? SecResult<SecSubmissions>.Fail(error!) : ParseSubmissions(json);
    }

    /// <summary>Adres pliku XML formularza 4 (plik główny bez katalogu arkusza stylów „xslF345X0n/”).</summary>
    public static Uri Form4Url(long issuerCik, SecFiling filing)
    {
        var file = filing.PrimaryDocument[(filing.PrimaryDocument.LastIndexOf('/') + 1)..];
        return new Uri($"https://www.sec.gov/Archives/edgar/data/{issuerCik}/{filing.Accession.Replace("-", string.Empty)}/{file}");
    }

    /// <summary>Transakcje z formularza 4 (tabela akcji).</summary>
    public async Task<SecResult<IReadOnlyList<InsiderTrade>>> GetForm4Async(long issuerCik, SecFiling filing, CancellationToken token = default)
    {
        var (xml, error) = await GetAsync(Form4Url(issuerCik, filing), token).ConfigureAwait(false);
        return xml is null ? SecResult<IReadOnlyList<InsiderTrade>>.Fail(error!) : ParseForm4(xml, filing.Accession);
    }

    /// <summary>Wartości pozycji XBRL dla wszystkich spółek za okres (np. CY2025Q3): CIK → wartość.</summary>
    public async Task<SecResult<IReadOnlyDictionary<long, double>>> GetFrameAsync(string tag, string unit, string period,
        CancellationToken token = default)
    {
        var url = new Uri($"https://data.sec.gov/api/xbrl/frames/us-gaap/{tag}/{unit}/{period}.json");
        var (json, error) = await GetAsync(url, token).ConfigureAwait(false);
        return json is null ? SecResult<IReadOnlyDictionary<long, double>>.Fail(error!) : ParseFrame(json);
    }

    /// <summary>Spółki z kodem SIC (lista EDGAR, strony po 100, najwyżej <paramref name="maxPages"/>): CIK → nazwa.</summary>
    public async Task<SecResult<IReadOnlyDictionary<long, string>>> GetSicCompaniesAsync(string sic, int maxPages = 40,
        CancellationToken token = default)
    {
        var result = new Dictionary<long, string>();
        for (var page = 0; page < maxPages; page++)
        {
            var url = new Uri("https://www.sec.gov/cgi-bin/browse-edgar?action=getcompany" +
                              $"&SIC={Uri.EscapeDataString(sic)}&type=&dateb=&owner=include&start={page * 100}&count=100&output=atom");
            var (xml, error) = await GetAsync(url, token).ConfigureAwait(false);
            if (xml is null)
            {
                return result.Count > 0 ? new SecResult<IReadOnlyDictionary<long, string>>(result, null) : SecResult<IReadOnlyDictionary<long, string>>.Fail(error!);
            }

            var companies = ParseSicAtom(xml);
            foreach (var (cik, name) in companies)
            {
                result.TryAdd(cik, name);
            }

            if (companies.Count < 100)
            {
                break;
            }
        }

        return new SecResult<IReadOnlyDictionary<long, string>>(result, null);
    }

    /// <summary>
    /// Odczyt <c>submissions</c>: sic, sicDescription, fiscalYearEnd i filings.recent – tablice równoległe
    /// (accessionNumber, filingDate, acceptanceDateTime, form, items, primaryDocument).
    /// </summary>
    public static SecResult<SecSubmissions> ParseSubmissions(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            string Text(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

            var filings = new List<SecFiling>();
            if (root.TryGetProperty("filings", out var all) && all.TryGetProperty("recent", out var recent))
            {
                static List<string> Column(JsonElement recent, string name) =>
                    recent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
                        ? [.. array.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty)]
                        : [];

                var accession = Column(recent, "accessionNumber");
                var filed = Column(recent, "filingDate");
                var accepted = Column(recent, "acceptanceDateTime");
                var form = Column(recent, "form");
                var items = Column(recent, "items");
                var primary = Column(recent, "primaryDocument");
                for (var i = 0; i < accession.Count; i++)
                {
                    if (!DateOnly.TryParseExact(At(filed, i), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var filingDate))
                    {
                        continue;
                    }

                    DateTimeOffset? acceptedAt = DateTimeOffset.TryParse(At(accepted, i), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var a) ? a : null;
                    filings.Add(new SecFiling(accession[i], At(form, i), filingDate, acceptedAt, At(items, i), At(primary, i)));
                }
            }

            return new SecResult<SecSubmissions>(
                new SecSubmissions(Text(root, "sic"), Text(root, "sicDescription"), Text(root, "fiscalYearEnd"), filings), null);
        }
        catch (JsonException)
        {
            return SecResult<SecSubmissions>.Fail("nieczytelna odpowiedź SEC (submissions)");
        }

        static string At(List<string> column, int i) => i < column.Count ? column[i] : string.Empty;
    }

    /// <summary>
    /// Odczyt formularza 4: osoby składające (imię i nazwisko, rola), znacznik 10b5-1 (element <c>aff10b5One</c> albo
    /// wzmianka „10b5-1” w przypisach) i transakcje z <c>nonDerivativeTable</c>. Kwoty są w elementach <c>&lt;value&gt;</c>.
    /// </summary>
    public static SecResult<IReadOnlyList<InsiderTrade>> ParseForm4(string xml, string accession)
    {
        try
        {
            var root = XDocument.Parse(xml).Root!;
            static IEnumerable<XElement> All(XElement e, string name) => e.Descendants().Where(d => d.Name.LocalName == name);
            static XElement? One(XElement e, string name) => All(e, name).FirstOrDefault();
            static string Plain(XElement? e) => e?.Value.Trim() ?? string.Empty;
            static string Valued(XElement? e) => e is null ? string.Empty : Plain(One(e, "value") ?? e);
            static bool Flag(XElement? e) => Plain(e) is "1" or "true" or "TRUE" or "True";
            static double? Number(XElement? e) =>
                double.TryParse(Valued(e), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

            var owners = All(root, "reportingOwner").ToList();
            var names = string.Join(" / ", owners.Select(o => Plain(One(o, "rptOwnerName"))).Where(n => n.Length > 0));
            var relation = string.Join(" / ", owners.Select(o =>
            {
                var parts = new List<string>();
                if (Flag(One(o, "isOfficer")))
                {
                    parts.Add(Plain(One(o, "officerTitle")) is { Length: > 0 } title ? title : "członek zarządu");
                }

                if (Flag(One(o, "isDirector")))
                {
                    parts.Add("dyrektor (rada)");
                }

                if (Flag(One(o, "isTenPercentOwner")))
                {
                    parts.Add("akcjonariusz 10%");
                }

                if (Flag(One(o, "isOther")))
                {
                    parts.Add(Plain(One(o, "otherText")) is { Length: > 0 } other ? other : "inna");
                }

                return string.Join(", ", parts);
            }).Where(r => r.Length > 0).Distinct());

            var plan = Flag(One(root, "aff10b5One")) ||
                       All(root, "footnote").Any(f => f.Value.Contains("10b5-1", StringComparison.OrdinalIgnoreCase));

            var trades = new List<InsiderTrade>();
            var seq = 0;
            foreach (var t in All(root, "nonDerivativeTransaction"))
            {
                seq++;
                var dateText = Valued(One(t, "transactionDate"));
                if (!DateOnly.TryParseExact(dateText[..Math.Min(10, dateText.Length)], "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                    Number(One(t, "transactionShares")) is not { } shares)
                {
                    continue;
                }

                trades.Add(new InsiderTrade(accession, seq, names, relation, date,
                    Plain(One(t, "transactionCode")), shares, Number(One(t, "transactionPricePerShare")),
                    Valued(One(t, "transactionAcquiredDisposedCode")) == "A",
                    Number(One(t, "sharesOwnedFollowingTransaction")), plan));
            }

            return new SecResult<IReadOnlyList<InsiderTrade>>(trades, null);
        }
        catch (System.Xml.XmlException)
        {
            return SecResult<IReadOnlyList<InsiderTrade>>.Fail("nieczytelny formularz 4");
        }
    }

    /// <summary>Odczyt „frames”: {"data":[{"cik":320193,"val":…},…]} – CIK → wartość.</summary>
    public static SecResult<IReadOnlyDictionary<long, double>> ParseFrame(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var result = new Dictionary<long, double>();
            if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("cik", out var cik) && cik.TryGetInt64(out var number) &&
                        item.TryGetProperty("val", out var val) && val.TryGetDouble(out var value))
                    {
                        result[number] = value;
                    }
                }
            }

            return new SecResult<IReadOnlyDictionary<long, double>>(result, null);
        }
        catch (JsonException)
        {
            return SecResult<IReadOnlyDictionary<long, double>>.Fail("nieczytelna odpowiedź SEC (frames)");
        }
    }

    /// <summary>Odczyt listy spółek (Atom): entry → content → company-info → cik, name (zapasowo – id i title).</summary>
    public static IReadOnlyList<(long Cik, string Name)> ParseSicAtom(string xml)
    {
        try
        {
            var root = XDocument.Parse(xml).Root!;
            var result = new List<(long, string)>();
            foreach (var entry in root.Elements().Where(e => e.Name.LocalName == "entry"))
            {
                string Find(string name) => entry.Descendants().FirstOrDefault(d => d.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
                var cikText = Find("cik");
                if (cikText.Length == 0 && Regex.Match(Find("id"), @"cik=(\d+)", RegexOptions.IgnoreCase) is { Success: true } m)
                {
                    cikText = m.Groups[1].Value;
                }

                if (long.TryParse(cikText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cik))
                {
                    var name = Find("name");
                    result.Add((cik, name.Length > 0 ? name : Find("title")));
                }
            }

            return result;
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }

    /// <summary>Odczyt mapy: {"0":{"cik_str":320193,"ticker":"AAPL","title":"Apple Inc."},…}.</summary>
    public static SecResult<IReadOnlyDictionary<string, SecCompany>> ParseTickers(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var result = new Dictionary<string, SecCompany>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in document.RootElement.EnumerateObject())
            {
                var value = item.Value;
                if (value.TryGetProperty("ticker", out var ticker) && ticker.GetString() is { Length: > 0 } symbol &&
                    value.TryGetProperty("cik_str", out var cik) && cik.TryGetInt64(out var number))
                {
                    var name = value.TryGetProperty("title", out var title) ? title.GetString() ?? string.Empty : string.Empty;
                    var key = NormalizeTicker(symbol);
                    result.TryAdd(key, new SecCompany(key, number, name)); // pierwszy wpis – główna klasa akcji
                }
            }

            return new SecResult<IReadOnlyDictionary<string, SecCompany>>(result, null);
        }
        catch (JsonException)
        {
            return SecResult<IReadOnlyDictionary<string, SecCompany>>.Fail("nieczytelna lista spółek z SEC");
        }
    }

    /// <summary>
    /// Odczyt <c>companyfacts</c>: facts → taksonomia (us-gaap, dei) → tag → units → jednostka → lista faktów
    /// {start?, end, val, filed, …}. Czyta tylko tagi z <see cref="FundamentalMetrics.Definitions"/>.
    /// </summary>
    public static SecResult<CompanySeries> ParseCompanyFacts(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("facts", out var facts))
            {
                return SecResult<CompanySeries>.Fail("nieoczekiwana odpowiedź SEC (brak „facts”)");
            }

            var series = FundamentalMetrics.Build((taxonomy, tag, unit) => ReadFacts(facts, taxonomy, tag, unit));
            return new SecResult<CompanySeries>(series, null);
        }
        catch (JsonException)
        {
            return SecResult<CompanySeries>.Fail("nieczytelna odpowiedź SEC (companyfacts)");
        }
    }

    private static IReadOnlyList<XbrlFact> ReadFacts(JsonElement facts, string taxonomy, string tag, string unit)
    {
        if (!facts.TryGetProperty(taxonomy, out var group) || !group.TryGetProperty(tag, out var concept) ||
            !concept.TryGetProperty("units", out var units) || !units.TryGetProperty(unit, out var items) ||
            items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<XbrlFact>();
        foreach (var item in items.EnumerateArray())
        {
            if (Date(item, "end") is not { } end || Date(item, "filed") is not { } filed ||
                !item.TryGetProperty("val", out var val) || !val.TryGetDouble(out var value))
            {
                continue;
            }

            result.Add(new XbrlFact(Date(item, "start"), end, value, filed));
        }

        return result;
    }

    private static DateOnly? Date(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) &&
        DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private async Task<(string? Json, string? Error)> GetAsync(Uri url, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(_userAgent) || !_userAgent.Contains('@'))
        {
            return (null, "brak kontaktu dla SEC w ustawieniach (Ustawienia → Kalendarz → „Kontakt dla SEC”, np. „Jan Kowalski jan@example.com”)");
        }

        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var wait = _lastRequestUtc + MinInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, token).ConfigureAwait(false);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            _lastRequestUtc = DateTime.UtcNow;
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (null, "SEC nie ma danych XBRL tej spółki");
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, response.StatusCode == HttpStatusCode.Forbidden
                    ? "SEC odrzucił zapytanie (403) – sprawdź „Kontakt dla SEC” w ustawieniach (nazwa i e-mail)"
                    : $"odpowiedź SEC {(int)response.StatusCode}");
            }

            return (await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return (null, "SEC nie odpowiada (przekroczony czas)");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"brak połączenia z SEC ({ex.Message})");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        });
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, application/xml, application/atom+xml, */*");
        return client;
    }
}
