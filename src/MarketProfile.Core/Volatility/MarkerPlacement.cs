namespace MarketProfile.Core.Volatility;

/// <summary>
/// Gdzie narysować punkt (kropkę) zaznaczony na wykresie zakładki „Analizy”: punkt serii w tej samej chwili, a gdy
/// wykres ma inny interwał niż przy zaznaczeniu (D ↔ 30 min) – punkt tego samego dnia sesji: na wykresie 30 min
/// ostatni punkt dnia (zamknięcie), na wykresie dziennym punkt dnia.
/// </summary>
public static class MarkerPlacement
{
    /// <summary>
    /// Dzień sesji chwili: świeca dzienna – data UTC (świece D mają czas 00:00 UTC dnia sesji), świeca wewnątrzdzienna –
    /// data w strefie indeksu (Nowy Jork).
    /// </summary>
    public static DateOnly SessionDate(DateTimeOffset time, BarInterval interval, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(interval == BarInterval.Day ? time.UtcDateTime : TimeZoneInfo.ConvertTime(time, zone).DateTime);

    /// <summary>
    /// Indeks punktu dla kropki (null – brak punktu, np. poza danymi). <paramref name="times"/> rosnąco,
    /// <paramref name="hasValue"/> – czy seria ma wartość w danym indeksie.
    /// </summary>
    public static int? Find(IReadOnlyList<DateTimeOffset> times, Func<int, bool> hasValue, BarInterval chartInterval,
        DateTimeOffset markerTime, BarInterval markerInterval, TimeZoneInfo zone)
    {
        if (times.Count == 0)
        {
            return null;
        }

        if (chartInterval == markerInterval)
        {
            var exact = BinarySearch(times, markerTime);
            return exact >= 0 && hasValue(exact) ? exact : null;
        }

        var date = SessionDate(markerTime, markerInterval, zone);
        int? found = null;
        // Punkty dnia leżą obok siebie – szukamy od pierwszego punktu nie wcześniejszego niż dzień przed datą.
        var search = BinarySearch(times, new DateTimeOffset(date.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        var start = search >= 0 ? search : ~search;
        for (var i = start; i < times.Count; i++)
        {
            var pointDate = SessionDate(times[i], chartInterval, zone);
            if (pointDate > date)
            {
                break;
            }

            if (pointDate == date && hasValue(i))
            {
                found = i; // ostatni punkt dnia
            }
        }

        return found;
    }

    /// <summary>
    /// Indeks pionowej linii (znacznika czasu): ta sama chwila, a przy innym interwale niż przy dodaniu – pierwszy punkt
    /// tego dnia sesji (na wykresie 30 min początek sesji). Null – dnia nie ma na osi.
    /// </summary>
    public static int? FindTime(IReadOnlyList<DateTimeOffset> times, BarInterval chartInterval, DateTimeOffset lineTime,
        BarInterval lineInterval, TimeZoneInfo zone)
    {
        if (times.Count == 0)
        {
            return null;
        }

        if (chartInterval == lineInterval)
        {
            var exact = BinarySearch(times, lineTime);
            return exact >= 0 ? exact : null;
        }

        var date = SessionDate(lineTime, lineInterval, zone);
        var search = BinarySearch(times, new DateTimeOffset(date.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        for (var i = search >= 0 ? search : ~search; i < times.Count; i++)
        {
            var pointDate = SessionDate(times[i], chartInterval, zone);
            if (pointDate == date)
            {
                return i;
            }

            if (pointDate > date)
            {
                break;
            }
        }

        return null;
    }

    private static int BinarySearch(IReadOnlyList<DateTimeOffset> times, DateTimeOffset time)
    {
        int lo = 0, hi = times.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var cmp = times[mid].CompareTo(time);
            if (cmp == 0)
            {
                return mid;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return ~lo;
    }
}
