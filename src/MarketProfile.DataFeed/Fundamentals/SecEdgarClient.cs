using System.Globalization;
using System.Net;
using System.Text.Json;
using MarketProfile.Core.Fundamentals;

namespace MarketProfile.DataFeed.Fundamentals;

/// <summary>Spółka w SEC: numer CIK i nazwa.</summary>
public sealed record SecCompany(string Ticker, long Cik, string Name);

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

    /// <summary>Fakty XBRL spółki złożone w kwartalne serie (<see cref="FundamentalMetrics.Build"/>).</summary>
    public async Task<SecResult<CompanySeries>> GetCompanySeriesAsync(long cik, CancellationToken token = default)
    {
        var (json, error) = await GetAsync(CompanyFactsUrl(cik), token).ConfigureAwait(false);
        return json is null ? SecResult<CompanySeries>.Fail(error!) : ParseCompanyFacts(json);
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
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }
}
