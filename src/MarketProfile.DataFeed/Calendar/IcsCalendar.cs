using System.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using MarketProfile.Core.Calendar;
using IcalCalendar = Ical.Net.Calendar;

namespace MarketProfile.DataFeed.Calendar;

/// <summary>Wynik importu kalendarza ICS: wydarzenia albo powód błędu.</summary>
public sealed record IcsImportResult(IReadOnlyList<MarketEvent> Events, string? Error)
{
    public static IcsImportResult Fail(string error) => new([], error);
}

/// <summary>
/// Import i eksport kalendarzy w formacie iCalendar (.ics) – Google Calendar („Adres tajny w formacie iCal”), Outlook,
/// Apple. Wydarzenia powtarzające się (RRULE) są rozwijane w zakresie dat. Strefy czasowe – wg TZID z pliku.
/// </summary>
public static class IcsCalendar
{
    private static readonly HttpClient Shared = CreateClient();

    /// <summary>Źródło wydarzeń importowanych z kalendarza o danej nazwie.</summary>
    public static string SourceFor(string name) => "ics:" + name.Trim();

    /// <summary>Pobiera kalendarz z adresu (http/https/webcal) albo pliku i zamienia na wydarzenia z zakresu [from, to].</summary>
    public static async Task<IcsImportResult> ImportAsync(string location, string name, MarketEventCategory category, int importance,
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        string text;
        try
        {
            var trimmed = location.Trim();
            if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "https://" + trimmed["webcal://".Length..];
            }

            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await Shared.GetAsync(trimmed, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return IcsImportResult.Fail($"odpowiedź serwera kalendarza {(int)response.StatusCode}");
                }

                text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (CheckIcsText(text, response.RequestMessage?.RequestUri) is { } notIcs)
                {
                    return IcsImportResult.Fail(notIcs);
                }
            }
            else if (File.Exists(trimmed))
            {
                text = await File.ReadAllTextAsync(trimmed, cancellationToken).ConfigureAwait(false);
                if (CheckIcsText(text, null) is { } notIcs)
                {
                    return IcsImportResult.Fail(notIcs);
                }
            }
            else
            {
                return IcsImportResult.Fail("nie ma takiego pliku ani adresu http(s)");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return IcsImportResult.Fail("serwer kalendarza nie odpowiada (przekroczony czas)");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return IcsImportResult.Fail($"nie udało się pobrać kalendarza ({ex.Message})");
        }

        return Parse(text, SourceFor(name), category, importance, from, to);
    }

    /// <summary>Najdłuższy fragment komunikatu parsera w błędzie (pasek zakładki, dziennik).</summary>
    private const int MaxErrorDetail = 120;

    /// <summary>
    /// Powód, dla którego pobrany tekst nie jest kalendarzem .ics (null – wygląda na kalendarz). Typowy przypadek: Google
    /// pod adresem publicznym prywatnego kalendarza przekierowuje na stronę logowania (HTML).
    /// </summary>
    /// <param name="finalUri">Adres, pod który ostatecznie trafiło zapytanie (po przekierowaniach); null – plik.</param>
    public static string? CheckIcsText(string text, Uri? finalUri)
    {
        if (text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (finalUri is null)
        {
            return "plik nie jest kalendarzem .ics (brak BEGIN:VCALENDAR)";
        }

        if (finalUri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return "Google zwrócił stronę logowania zamiast kalendarza – wklej „Adres tajny w formacie iCal” " +
                   "(Google Calendar → Ustawienia kalendarza → Integracja kalendarza)";
        }

        return text.TrimStart().StartsWith('<')
            ? "pod adresem jest strona WWW, nie plik kalendarza .ics"
            : "pod adresem nie ma kalendarza .ics (brak BEGIN:VCALENDAR)";
    }

    /// <summary>Wydarzenia z tekstu ICS w zakresie [from, to] (powtórzenia rozwinięte).</summary>
    public static IcsImportResult Parse(string text, string source, MarketEventCategory category, int importance,
        DateTimeOffset from, DateTimeOffset to)
    {
        IcalCalendar? calendar;
        try
        {
            calendar = IcalCalendar.Load(text);
        }
        catch (Exception ex)
        {
            var message = ex.Message.Length > MaxErrorDetail ? ex.Message[..MaxErrorDetail] + "…" : ex.Message;
            return IcsImportResult.Fail($"nieczytelny plik kalendarza ({message})");
        }

        if (calendar is null)
        {
            return IcsImportResult.Fail("pusty plik kalendarza");
        }

        var events = new List<MarketEvent>();
        var start = new CalDateTime(from.UtcDateTime, CalDateTime.UtcTzId);
        foreach (var occurrence in calendar.GetOccurrences(start))
        {
            if (occurrence.Source is not CalendarEvent ev)
            {
                continue;
            }

            var period = occurrence.Period;
            var begin = ToOffset(period.StartTime);
            if (begin > to)
            {
                break; // wystąpienia są rosnąco – dalej już tylko później
            }

            if (begin < from)
            {
                continue;
            }

            var allDay = !period.StartTime.HasTime;
            var end = period.EffectiveEndTime is { } e ? ToOffset(e) : (DateTimeOffset?)null;
            var uid = string.IsNullOrWhiteSpace(ev.Uid) ? $"{ev.Summary}-{begin:yyyyMMddHHmm}" : ev.Uid;
            var recurring = ev.RecurrenceRules.Count > 0 || ev.RecurrenceDates.GetAllDates().Any();
            var key = recurring ? $"{uid}@{begin.UtcDateTime:yyyyMMddTHHmm}" : uid;
            events.Add(new MarketEvent(MarketEvent.MakeId(source, key), source,
                string.IsNullOrWhiteSpace(ev.Summary) ? "(bez tytułu)" : ev.Summary.Trim(),
                category, Math.Clamp(importance, 1, 3), begin, end, allDay, Notes: string.Empty));
        }

        return new IcsImportResult(events, null);
    }

    /// <summary>Kalendarz ICS z podanych wydarzeń (eksport – np. do importu w Google Calendar).</summary>
    public static string Export(IEnumerable<MarketEvent> events)
    {
        var calendar = new IcalCalendar { ProductId = "-//MarketProfile//Kalendarz wydarzen//PL" };
        foreach (var e in events)
        {
            var ev = new CalendarEvent
            {
                Uid = e.Id.Replace(':', '-') + "@marketprofile",
                Summary = e.Title,
                Description = string.IsNullOrWhiteSpace(e.Notes)
                    ? $"{e.Category.DisplayName()} {e.Stars}"
                    : $"{e.Category.DisplayName()} {e.Stars}\n{e.Notes}",
                Categories = [e.Category.DisplayName()],
            };

            if (e.AllDay)
            {
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern).DateTime);
                ev.DtStart = new CalDateTime(date);
                ev.DtEnd = new CalDateTime(date.AddDays(1));
            }
            else
            {
                ev.DtStart = new CalDateTime(e.Start.UtcDateTime, CalDateTime.UtcTzId);
                ev.DtEnd = new CalDateTime((e.End ?? e.Start.AddMinutes(30)).UtcDateTime, CalDateTime.UtcTzId);
            }

            calendar.Events.Add(ev);
        }

        return new CalendarSerializer().SerializeToString(calendar) ?? string.Empty;
    }

    private static DateTimeOffset ToOffset(CalDateTime time)
    {
        if (!time.HasTime)
        {
            // Wydarzenie całodniowe – północ tego dnia w strefie ET (dzień giełdowy).
            return UsMarketCalendar.AtEastern(DateOnly.FromDateTime(time.Value), 0, 0);
        }

        return new DateTimeOffset(DateTime.SpecifyKind(time.AsUtc, DateTimeKind.Utc));
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MarketProfile/1.0");
        return client;
    }
}
