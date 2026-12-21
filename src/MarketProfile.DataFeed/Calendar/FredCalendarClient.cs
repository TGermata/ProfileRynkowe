using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MarketProfile.DataFeed.Calendar;

/// <summary>Wynik pobrania dat publikacji: daty albo czytelny powód błędu.</summary>
public sealed record FredDatesResult(IReadOnlyList<DateOnly> Dates, string? Error)
{
    public static FredDatesResult Fail(string error) => new([], error);
}

/// <summary>
/// Daty publikacji danych makro z FRED (St. Louis Fed): <c>fred/release/dates</c> z
/// <c>include_release_dates_with_no_data=true</c> – także zaplanowane, przyszłe publikacje. Wymaga darmowego klucza API.
/// FRED podaje same daty – godziny publikacji są w ustawieniach (np. CPI 8:30 ET). Klasa nie rzuca wyjątków na błędy sieci.
/// </summary>
public sealed class FredCalendarClient
{
    private static readonly HttpClient Shared = CreateClient();

    private readonly HttpClient _http;

    public FredCalendarClient(HttpClient? http = null) => _http = http ?? Shared;

    /// <summary>Adres zapytania o daty publikacji w zakresie [from, to].</summary>
    public static Uri UrlFor(int releaseId, string apiKey, DateOnly from, DateOnly to) => new(
        "https://api.stlouisfed.org/fred/release/dates" +
        $"?release_id={releaseId}&api_key={Uri.EscapeDataString(apiKey.Trim())}&file_type=json" +
        $"&realtime_start={from:yyyy-MM-dd}&realtime_end={to:yyyy-MM-dd}" +
        "&include_release_dates_with_no_data=true&sort_order=asc&limit=10000");

    /// <summary>Daty publikacji danego wydania FRED w zakresie [from, to].</summary>
    public async Task<FredDatesResult> GetReleaseDatesAsync(int releaseId, string apiKey, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return FredDatesResult.Fail("brak klucza FRED API w ustawieniach (Ustawienia → Kalendarz)");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await _http.GetAsync(UrlFor(releaseId, apiKey, from, to), timeout.Token).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var message = ErrorMessage(json);
                return FredDatesResult.Fail(response.StatusCode is HttpStatusCode.BadRequest && message?.Contains("api_key", StringComparison.OrdinalIgnoreCase) == true
                    ? "nieprawidłowy klucz FRED API"
                    : $"odpowiedź FRED {(int)response.StatusCode}{(message is null ? string.Empty : $": {message}")}");
            }

            return Parse(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FredDatesResult.Fail("FRED nie odpowiada (przekroczony czas)");
        }
        catch (HttpRequestException ex)
        {
            return FredDatesResult.Fail($"brak połączenia z FRED ({ex.Message})");
        }
    }

    /// <summary>Odczyt odpowiedzi: {"release_dates":[{"release_id":10,"date":"2026-12-10"},…]}.</summary>
    public static FredDatesResult Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("release_dates", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return FredDatesResult.Fail(ErrorMessage(json) ?? "nieoczekiwana odpowiedź FRED (brak release_dates)");
            }

            var dates = new SortedSet<DateOnly>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("date", out var date) &&
                    DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    dates.Add(parsed);
                }
            }

            return new FredDatesResult([.. dates], null);
        }
        catch (JsonException)
        {
            return FredDatesResult.Fail("nieczytelna odpowiedź FRED");
        }
    }

    private static string? ErrorMessage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("error_message", out var message) ? message.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MarketProfile/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }
}
