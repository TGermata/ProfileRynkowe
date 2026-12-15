using System.Globalization;
using System.IO;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Calendar;
using MarketProfile.DataFeed.Calendar;
using MarketProfile.DataFeed.IB;

namespace MarketProfile.App.ViewModels;

/// <summary>Stan synchronizacji jednego źródła kalendarza.</summary>
public sealed record CalendarSourceStatus(string Name, int Count, string? Error, DateTimeOffset At)
{
    public override string ToString() => Error is null ? $"{Name}: {Count}" : $"{Name}: błąd – {Error}";
}

/// <summary>
/// Synchronizacja źródeł kalendarza z tabelą <c>calendar_events</c>: reguły (święta, wygasania, FOMC z tabeli),
/// publikacje FRED (każda jako osobne źródło – błąd jednej nie kasuje pozostałych) i kalendarze ICS.
/// Błąd źródła zostawia jego wcześniej pobrane wydarzenia bez zmian.
/// </summary>
public static class CalendarSync
{
    /// <summary>Źródło jednej publikacji FRED.</summary>
    public static string FredSource(int releaseId) => $"fred:{releaseId}";

    /// <summary>„FOMC Press Release” w FRED – publikacja codzienna (nie terminy posiedzeń), pomijana.</summary>
    public const int FredDailyFomcRelease = 101;

    /// <summary>Źródło wyników spółek z IB (Wall Street Horizon).</summary>
    public const string WshSource = "wsh";

    /// <param name="earnings">Pobranie wyników spółek z IB (null – IB nie jest źródłem danych / brak połączenia).</param>
    public static async Task<IReadOnlyList<CalendarSourceStatus>> SyncAllAsync(CalendarSettings settings, CalendarStore store,
        Func<DateOnly, DateOnly, CancellationToken, Task<WshEarningsResult>>? earnings = null, CancellationToken token = default)
    {
        var now = DateTimeOffset.UtcNow;
        var from = now.AddDays(-Math.Clamp(settings.DaysBack, 1, 3650));
        var to = now.AddDays(Math.Clamp(settings.DaysAhead, 1, 730));
        var fromDate = DateOnly.FromDateTime(from.UtcDateTime);
        var toDate = DateOnly.FromDateTime(to.UtcDateTime);
        var statuses = new List<CalendarSourceStatus>();

        // Reguły (święta, wygasania, ISM, FOMC z tabeli).
        if (settings.IncludeRules)
        {
            var count = await Task.Run(() => store.ReplaceSource(UsMarketCalendar.RulesSource,
                UsMarketCalendar.RuleEvents(fromDate, toDate), from, to), token);
            statuses.Add(new CalendarSourceStatus("Reguły (święta, wygasania, FOMC)", count, null, now));
        }

        // FRED – każda publikacja osobno.
        var fred = new FredCalendarClient();
        // „FOMC Press Release” w FRED to publikacja codzienna, nie terminy posiedzeń – pomijamy ją i usuwamy jej wydarzenia,
        // jeśli zostały zapisane przez wcześniejszą wersję (posiedzenia FOMC – z tabeli w aplikacji).
        await Task.Run(() => store.DeleteSource(FredSource(FredDailyFomcRelease)), token);
        foreach (var release in settings.FredReleases.Where(r => r.Enabled && r.ReleaseId > 0 && r.ReleaseId != FredDailyFomcRelease))
        {
            if (string.IsNullOrWhiteSpace(settings.FredApiKey))
            {
                statuses.Add(new CalendarSourceStatus("FRED", 0, "brak klucza FRED API (Ustawienia → Kalendarz)", now));
                break;
            }

            var result = await fred.GetReleaseDatesAsync(release.ReleaseId, settings.FredApiKey, fromDate, toDate, token);
            if (result.Error is { } error)
            {
                statuses.Add(new CalendarSourceStatus(release.Name, 0, error, now));
                AppLog.Warning("Kalendarz", $"FRED {release.Name} (rid {release.ReleaseId}): {error}");
                continue;
            }

            var (hour, minute) = ParseTime(release.TimeEt);
            var source = FredSource(release.ReleaseId);
            var events = result.Dates
                .Select(d => new MarketEvent(MarketEvent.MakeId(source, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), source,
                    release.Name, MarketEventCategory.Macro,
                    release.Importance, UsMarketCalendar.AtEastern(d, hour, minute)))
                .ToList();
            var count = await Task.Run(() => store.ReplaceSource(source, events, from, to), token);
            statuses.Add(new CalendarSourceStatus(release.Name, count, null, now));
        }

        // Kalendarze ICS. Wydarzenia źródeł wyłączonych albo usuniętych w Ustawieniach są kasowane – inaczej zostałyby
        // w kalendarzu na stałe (bez aktualizacji) i dublowałyby źródło o tej samej zawartości.
        var activeIcs = settings.IcsSources.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Location)).ToList();
        var activeIcsSources = activeIcs.Select(s => IcsCalendar.SourceFor(IcsName(s.Name))).ToHashSet(StringComparer.Ordinal);
        var removed = await Task.Run(() => store.DeleteSourcesExcept(IcsCalendar.SourceFor(string.Empty), activeIcsSources), token);
        if (removed > 0)
        {
            AppLog.Info("Kalendarz", $"usunięto {removed} wydarzeń wyłączonych kalendarzy ICS");
        }

        foreach (var ics in activeIcs)
        {
            var name = IcsName(ics.Name);
            var result = await IcsCalendar.ImportAsync(ics.Location, name, MarketEventCategory.Imported, ics.Importance, from, to, token);
            if (result.Error is { } error)
            {
                statuses.Add(new CalendarSourceStatus(name, 0, error, now));
                AppLog.Warning("Kalendarz", $"ICS {name}: {error}");
                continue;
            }

            var count = await Task.Run(() => store.ReplaceSource(IcsCalendar.SourceFor(name), result.Events, from, to), token);
            statuses.Add(new CalendarSourceStatus(name, count, null, now));
        }

        // Wyniki spółek z IB (Wall Street Horizon) – tylko przyszłe (WSH i tak podaje głównie zapowiedzi).
        if (settings.IncludeEarnings && settings.EarningsSymbols.Count > 0)
        {
            if (earnings is null)
            {
                statuses.Add(new CalendarSourceStatus("Wyniki spółek (IB)", 0, "źródłem danych nie jest TWS – wyniki z IB niedostępne", now));
            }
            else
            {
                try
                {
                    var today = DateOnly.FromDateTime(now.UtcDateTime);
                    var result = await earnings(today.AddDays(-7), toDate, token);
                    var events = result.Earnings.Select(EarningEvent(settings.EarningsImportance)).ToList();
                    if (events.Count > 0 || result.Errors.Count == 0)
                    {
                        // Okno zastępowania – tylko to, o co pytaliśmy (starsze wyniki zostają w kalendarzu).
                        await Task.Run(() => store.ReplaceSource(WshSource, events,
                            UsMarketCalendar.AtEastern(today.AddDays(-7), 0, 0), to), token);
                    }

                    statuses.Add(new CalendarSourceStatus("Wyniki spółek (IB)", events.Count,
                        result.Errors.Count == 0 ? null : string.Join("; ", result.Errors.Take(3)), now));
                    foreach (var error in result.Errors)
                    {
                        AppLog.Warning("Kalendarz", $"WSH: {error}");
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
                {
                    statuses.Add(new CalendarSourceStatus("Wyniki spółek (IB)", 0, ex.Message, now));
                    AppLog.Warning("Kalendarz", $"WSH: {ex.Message}");
                }
            }
        }

        AppLog.Info("Kalendarz", "synchronizacja: " + string.Join("; ", statuses));
        return statuses;
    }

    /// <summary>Wydarzenie z terminu wyników: przed otwarciem – 8:00 ET, po zamknięciu – 16:05 ET, nieznana pora – cały dzień.</summary>
    public static Func<WshEarning, MarketEvent> EarningEvent(int importance) => e =>
    {
        var (time, hour, minute) = e.BeforeOpen ? ("przed otwarciem", 8, 0) : e.AfterClose ? ("po zamknięciu", 16, 5) : ("pora nieznana", 0, 0);
        var allDay = !e.BeforeOpen && !e.AfterClose;
        return new MarketEvent(MarketEvent.MakeId(WshSource, $"{e.Symbol}-{e.Date:yyyy-MM-dd}"), WshSource,
            $"{e.Symbol} – wyniki ({time})", MarketEventCategory.Earnings, Math.Clamp(importance, 1, 3),
            UsMarketCalendar.AtEastern(e.Date, hour, minute), AllDay: allDay, Symbol: e.Symbol);
    };

    /// <summary>Nazwa kalendarza ICS (pusta – „Kalendarz”).</summary>
    private static string IcsName(string? name) => string.IsNullOrWhiteSpace(name) ? "Kalendarz" : name.Trim();

    /// <summary>Godzina "HH:mm" (błędna – 08:30).</summary>
    public static (int Hour, int Minute) ParseTime(string text) =>
        TimeOnly.TryParseExact(text?.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? (time.Hour, time.Minute)
            : (8, 30);

    /// <summary>Grupa źródła do filtrów wykresów: wszystkie publikacje FRED – „fred”, pozostałe bez zmian.</summary>
    public static string SourceGroup(string source) =>
        source.StartsWith("fred:", StringComparison.Ordinal) ? "fred"
        : source.StartsWith(SecSourcePrefix, StringComparison.Ordinal) ? SecSourceGroup
        : source;

    /// <summary>Daty wyników spółek z SEC EDGAR (8-K 2.02, zakładka „Fundamenty”) – źródło „sec:TICKER”.</summary>
    public const string SecSourcePrefix = "sec:";

    /// <summary>Grupa źródeł SEC w filtrach.</summary>
    public const string SecSourceGroup = "sec";

    public static string SecSource(string ticker) => SecSourcePrefix + ticker;

    /// <summary>Nazwa źródła do wyświetlenia.</summary>
    public static string SourceDisplayName(string source, CalendarSettings settings)
    {
        if (source == MarketEvent.UserSource)
        {
            return "Własne";
        }

        if (source == UsMarketCalendar.RulesSource)
        {
            return "Reguły";
        }

        if (source == SecSourceGroup || source.StartsWith(SecSourcePrefix, StringComparison.Ordinal))
        {
            return "SEC (wyniki)";
        }

        if (source.StartsWith("fred:", StringComparison.Ordinal))
        {
            return "FRED";
        }

        if (source.StartsWith("ics:", StringComparison.Ordinal))
        {
            return source[4..];
        }

        return source == "wsh" ? "IB (WSH)" : source;
    }
}
