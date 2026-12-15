namespace MarketProfile.Core.Fundamentals;

/// <summary>
/// Raport spółki w SEC (z <c>submissions</c>): numer (accession), formularz (8-K, 4, 10-Q…), data złożenia,
/// moment przyjęcia przez EDGAR (UTC), pozycje 8-K (np. „2.02,9.01”) i plik główny.
/// </summary>
public sealed record SecFiling(
    string Accession,
    string Form,
    DateOnly FilingDate,
    DateTimeOffset? AcceptedAt,
    string Items,
    string PrimaryDocument);

/// <summary>Pora publikacji wyników względem sesji w Nowym Jorku.</summary>
public enum ReleaseTiming
{
    BeforeOpen,
    DuringSession,
    AfterClose,
    Unknown,
}

/// <summary>Publikacja wyników: dzień i godzina (ET), pora, sesja reakcji i zmiana ceny na zamknięciu tej sesji.</summary>
public sealed record EarningsRelease(
    DateOnly Date,
    TimeOnly? TimeEt,
    ReleaseTiming Timing,
    DateOnly? ReactionDay,
    double? ReactionPercent);

/// <summary>
/// Daty wyników z raportów 8-K z pozycją 2.02 („Results of Operations and Financial Condition”): pora publikacji
/// z momentu przyjęcia przez EDGAR i reakcja ceny – zamknięcie pierwszej sesji po publikacji względem poprzedniej sesji.
/// </summary>
public static class EarningsReleases
{
    private static readonly TimeZoneInfo NewYork = Instrument.TryFindTimeZone("America/New_York")!;
    private static readonly TimeOnly Open = new(9, 30);
    private static readonly TimeOnly Close = new(16, 0);

    /// <summary>Czy raport to publikacja wyników (8-K z pozycją 2.02; bez korekt 8-K/A).</summary>
    public static bool IsEarnings(SecFiling filing) =>
        filing.Form == "8-K" && filing.Items.Split(',', StringSplitOptions.TrimEntries).Contains("2.02");

    /// <summary>
    /// Publikacje (od najnowszej). <paramref name="closes"/> – zamknięcia sesji rosnąco (świece dzienne); pusta lista = bez reakcji.
    /// </summary>
    public static IReadOnlyList<EarningsRelease> From(IEnumerable<SecFiling> filings, IReadOnlyList<(DateOnly Date, double Close)> closes)
    {
        var releases = new List<EarningsRelease>();
        foreach (var filing in filings.Where(IsEarnings))
        {
            DateOnly date;
            TimeOnly? time = null;
            var timing = ReleaseTiming.Unknown;
            if (filing.AcceptedAt is { } accepted)
            {
                var et = TimeZoneInfo.ConvertTime(accepted, NewYork);
                date = DateOnly.FromDateTime(et.DateTime);
                time = TimeOnly.FromDateTime(et.DateTime);
                timing = time < Open ? ReleaseTiming.BeforeOpen : time >= Close ? ReleaseTiming.AfterClose : ReleaseTiming.DuringSession;
            }
            else
            {
                date = filing.FilingDate;
            }

            if (releases.Any(r => r.Date == date))
            {
                continue; // kilka 8-K 2.02 jednego dnia – liczy się jedna publikacja
            }

            var (reactionDay, reaction) = Reaction(date, timing, closes);
            releases.Add(new EarningsRelease(date, time, timing, reactionDay, reaction));
        }

        return [.. releases.OrderByDescending(r => r.Date)];
    }

    /// <summary>
    /// Sesja reakcji: po zamknięciu – pierwsza sesja po dniu publikacji, inaczej – pierwsza sesja od dnia publikacji;
    /// zmiana = zamknięcie tej sesji / zamknięcie sesji poprzedniej − 1.
    /// </summary>
    public static (DateOnly? Day, double? Percent) Reaction(DateOnly date, ReleaseTiming timing, IReadOnlyList<(DateOnly Date, double Close)> closes)
    {
        var index = -1;
        for (var i = 0; i < closes.Count; i++)
        {
            if (timing == ReleaseTiming.AfterClose ? closes[i].Date > date : closes[i].Date >= date)
            {
                index = i;
                break;
            }
        }

        if (index <= 0 || closes[index].Date.DayNumber - date.DayNumber > 5)
        {
            return (null, null);
        }

        var previous = closes[index - 1].Close;
        return (closes[index].Date, previous > 0 ? closes[index].Close / previous - 1 : null);
    }

    /// <summary>
    /// Szacunek następnej publikacji: ostatnia + mediana odstępów między ostatnimi (do 8) publikacjami;
    /// null, gdy publikacji jest mniej niż 2 albo odstęp nie wygląda na kwartalny (60–120 dni).
    /// </summary>
    public static DateOnly? NextEstimate(IReadOnlyList<EarningsRelease> releases)
    {
        var dates = releases.Select(r => r.Date).OrderDescending().Take(9).ToList();
        if (dates.Count < 2)
        {
            return null;
        }

        var gaps = dates.Zip(dates.Skip(1), (a, b) => a.DayNumber - b.DayNumber).Order().ToList();
        var median = gaps[gaps.Count / 2];
        return median is >= 60 and <= 120 ? dates[0].AddDays(median) : null;
    }
}
