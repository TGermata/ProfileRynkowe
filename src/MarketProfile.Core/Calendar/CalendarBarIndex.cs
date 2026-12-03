namespace MarketProfile.Core.Calendar;

/// <summary>Świeca, na której wykres świecowy pokazuje wydarzenie kalendarza.</summary>
public static class CalendarBarIndex
{
    /// <summary>Wydarzenie dnia wolnego (weekend, święto) trafia na najbliższą świecę dzienną najwyżej tyle dni później.</summary>
    private const int MaxDayShift = 4;

    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Indeks świecy wydarzenia albo null (poza zakresem świec / w przerwie bez świec).
    /// D/W/M – świeca okresu z datą wydarzenia (dzień wolny – najbliższa następna świeca dzienna);
    /// 30 min – świeca zawierająca godzinę wydarzenia (w przerwie – następna tego samego dnia ET),
    /// wydarzenie całodniowe – pierwsza świeca tego dnia (ET).
    /// </summary>
    /// <param name="bars">Świece w kolejności czasu (D/W/M – data okresu o północy UTC, 30 min – czas początku).</param>
    /// <param name="etDate">Dzień wydarzenia w strefie ET.</param>
    public static int? Find(IReadOnlyList<Bar> bars, BarInterval interval, DateTimeOffset time, DateOnly etDate, bool allDay)
    {
        if (bars.Count == 0)
        {
            return null;
        }

        if (!interval.IsIntraday())
        {
            var target = interval.PeriodStart(new DateTimeOffset(etDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
            var index = LowerBound(bars, b => b.Time >= target);
            if (index >= bars.Count)
            {
                return null;
            }

            var shift = DateOnly.FromDateTime(bars[index].Time.UtcDateTime).DayNumber - DateOnly.FromDateTime(target.UtcDateTime).DayNumber;
            return interval == BarInterval.Day ? shift <= MaxDayShift ? index : null : shift == 0 ? index : null;
        }

        // 30 min: pierwsza świeca, która kończy się po chwili wydarzenia (całodniowe – po północy ET).
        var start = allDay ? UsMarketCalendar.AtEastern(etDate, 0, 0) : time;
        var i = LowerBound(bars, b => b.Time + HalfHour > start);
        if (i >= bars.Count || EtDate(bars[i].Time) != etDate)
        {
            return null;
        }

        return i;
    }

    private static DateOnly EtDate(DateTimeOffset time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, UsMarketCalendar.Eastern).DateTime);

    /// <summary>Pierwszy indeks, dla którego warunek (monotoniczny) jest spełniony; Count – żaden.</summary>
    private static int LowerBound(IReadOnlyList<Bar> bars, Func<Bar, bool> predicate)
    {
        int lo = 0, hi = bars.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (predicate(bars[mid]))
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }
}
