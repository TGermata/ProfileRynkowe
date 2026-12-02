namespace MarketProfile.Core.Calendar;

/// <summary>
/// Kalendarz giełdowy USA liczony z reguł: święta NYSE (CME zamyka się w te same dni lub skraca sesję), sesje skrócone,
/// wygasania (3. piątek, triple witching, VIX), rolowanie ES, ISM wg reguły i posiedzenia FOMC z tabeli.
/// Czasy w strefie Nowego Jorku (ET).
/// </summary>
public static class UsMarketCalendar
{
    /// <summary>Strefa giełd USA.</summary>
    public static TimeZoneInfo Eastern { get; } = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>Źródło wydarzeń liczonych z reguł.</summary>
    public const string RulesSource = "rules";

    /// <summary>Moment w ET jako DateTimeOffset.</summary>
    public static DateTimeOffset AtEastern(DateOnly date, int hour, int minute)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local));
    }

    // =====================================================================
    // Święta i sesje skrócone (NYSE)
    // =====================================================================

    /// <summary>Święta NYSE w danym roku (data → nazwa), z regułami dnia zastępczego.</summary>
    public static IReadOnlyList<(DateOnly Date, string Name)> Holidays(int year)
    {
        var list = new List<(DateOnly, string)>();

        // Nowy Rok: w sobotę – NYSE nie przenosi na piątek 31.12 (koniec roku rozliczeniowego); w niedzielę – poniedziałek.
        var newYear = new DateOnly(year, 1, 1);
        if (newYear.DayOfWeek != DayOfWeek.Saturday)
        {
            list.Add((Observed(newYear), "Nowy Rok (New Year's Day)"));
        }

        list.Add((NthWeekday(year, 1, DayOfWeek.Monday, 3), "Dzień Martina Luthera Kinga"));
        list.Add((NthWeekday(year, 2, DayOfWeek.Monday, 3), "Dzień Prezydenta (Presidents' Day)"));
        list.Add((EasterSunday(year).AddDays(-2), "Wielki Piątek (Good Friday)"));
        list.Add((LastWeekday(year, 5, DayOfWeek.Monday), "Memorial Day"));
        if (year >= 2022)
        {
            list.Add((Observed(new DateOnly(year, 6, 19)), "Juneteenth"));
        }

        list.Add((Observed(new DateOnly(year, 7, 4)), "Dzień Niepodległości (Independence Day)"));
        list.Add((NthWeekday(year, 9, DayOfWeek.Monday, 1), "Labor Day"));
        list.Add((NthWeekday(year, 11, DayOfWeek.Thursday, 4), "Święto Dziękczynienia (Thanksgiving)"));
        list.Add((Observed(new DateOnly(year, 12, 25)), "Boże Narodzenie (Christmas)"));
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    /// <summary>Czy rynek akcji USA jest zamknięty (weekend albo święto).</summary>
    public static bool IsClosed(DateOnly date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || Holidays(date.Year).Any(h => h.Date == date);

    /// <summary>Sesje skrócone NYSE (zamknięcie 13:00 ET): 3.07, piątek po Thanksgiving, 24.12 – jeśli są dniami sesji.</summary>
    public static IReadOnlyList<(DateOnly Date, string Name)> EarlyCloses(int year)
    {
        var list = new List<(DateOnly, string)>();
        void Add(DateOnly date, string name)
        {
            if (!IsClosed(date))
            {
                list.Add((date, name));
            }
        }

        // 3 lipca tylko gdy 4 lipca wypada we wtorek–piątek (dzień przed świętem jest dniem sesji).
        var july4 = new DateOnly(year, 7, 4);
        if (july4.DayOfWeek is >= DayOfWeek.Tuesday and <= DayOfWeek.Friday)
        {
            Add(new DateOnly(year, 7, 3), "Sesja skrócona przed Dniem Niepodległości");
        }

        Add(NthWeekday(year, 11, DayOfWeek.Thursday, 4).AddDays(1), "Sesja skrócona po Thanksgiving");
        Add(new DateOnly(year, 12, 24), "Sesja skrócona – Wigilia");
        return list;
    }

    /// <summary>Poprzedni dzień sesji (pomija weekendy i święta).</summary>
    public static DateOnly PreviousTradingDay(DateOnly date)
    {
        do
        {
            date = date.AddDays(-1);
        }
        while (IsClosed(date));

        return date;
    }

    /// <summary>N-ty dzień roboczy (sesji) miesiąca, licząc od 1.</summary>
    public static DateOnly NthTradingDay(int year, int month, int n)
    {
        var date = new DateOnly(year, month, 1);
        var count = 0;
        while (true)
        {
            if (!IsClosed(date) && ++count == n)
            {
                return date;
            }

            date = date.AddDays(1);
        }
    }

    // =====================================================================
    // Wygasania
    // =====================================================================

    /// <summary>Trzeci piątek miesiąca (bez przesunięcia).</summary>
    public static DateOnly ThirdFriday(int year, int month) => NthWeekday(year, month, DayOfWeek.Friday, 3);

    /// <summary>Wygasanie miesięcznych opcji: 3. piątek, a gdy to święto – poprzedni dzień sesji.</summary>
    public static DateOnly MonthlyExpiration(int year, int month)
    {
        var friday = ThirdFriday(year, month);
        return IsClosed(friday) ? PreviousTradingDay(friday) : friday;
    }

    /// <summary>Rolowanie ES (CME): czwartek 8 dni przed wygaśnięciem kontraktu kwartalnego.</summary>
    public static DateOnly EsRollDate(int year, int month)
    {
        var roll = ThirdFriday(year, month).AddDays(-8);
        return IsClosed(roll) ? PreviousTradingDay(roll) : roll;
    }

    /// <summary>
    /// Wygasanie VIX: środa 30 dni przed 3. piątkiem następnego miesiąca; gdy ten piątek albo środa jest świętem –
    /// dzień sesji wcześniej.
    /// </summary>
    public static DateOnly VixExpiration(int year, int month)
    {
        var next = new DateOnly(year, month, 1).AddMonths(1);
        var spxFriday = ThirdFriday(next.Year, next.Month);
        if (IsClosed(spxFriday))
        {
            spxFriday = PreviousTradingDay(spxFriday);
        }

        var wednesday = spxFriday.AddDays(-30);
        return IsClosed(wednesday) ? PreviousTradingDay(wednesday) : wednesday;
    }

    // =====================================================================
    // Wydarzenia z reguł
    // =====================================================================

    /// <summary>
    /// Wydarzenia liczone z reguł w zakresie dat [from, to]: święta, sesje skrócone, wygasania, rolowanie ES,
    /// ISM (wg reguły) i posiedzenia FOMC z tabeli <see cref="FomcSchedule"/>.
    /// </summary>
    public static IReadOnlyList<MarketEvent> RuleEvents(DateOnly from, DateOnly to)
    {
        var events = new List<MarketEvent>();
        void Add(string key, string title, MarketEventCategory category, int importance, DateTimeOffset start, bool allDay = false)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, Eastern).DateTime);
            if (date >= from && date <= to)
            {
                events.Add(new MarketEvent(MarketEvent.MakeId(RulesSource, key), RulesSource, title, category, importance,
                    start, AllDay: allDay));
            }
        }

        for (var year = from.Year; year <= to.Year; year++)
        {
            foreach (var (date, name) in Holidays(year))
            {
                Add($"holiday-{date:yyyy-MM-dd}", $"Rynek zamknięty – {name}", MarketEventCategory.Holiday, 2,
                    AtEastern(date, 0, 0), allDay: true);
            }

            foreach (var (date, name) in EarlyCloses(year))
            {
                Add($"early-{date:yyyy-MM-dd}", $"{name} (do 13:00 ET)", MarketEventCategory.EarlyClose, 2, AtEastern(date, 13, 0));
            }

            for (var month = 1; month <= 12; month++)
            {
                var quarterly = month % 3 == 0;
                var expiration = MonthlyExpiration(year, month);
                Add($"opex-{year}-{month:00}",
                    quarterly ? "Triple witching – wygasanie kwartalne (ES, opcje)" : "Wygasanie opcji miesięcznych",
                    MarketEventCategory.Expiration, quarterly ? 3 : 2, AtEastern(expiration, 9, 30));
                if (quarterly)
                {
                    Add($"esroll-{year}-{month:00}", "Rolowanie ES na następny kontrakt", MarketEventCategory.Expiration, 2,
                        AtEastern(EsRollDate(year, month), 9, 30));
                }

                Add($"vix-{year}-{month:00}", "Wygasanie VIX", MarketEventCategory.Expiration, 1, AtEastern(VixExpiration(year, month), 9, 30));
                Add($"ism-mfg-{year}-{month:00}", "ISM przemysł (wg reguły – 1. dzień sesji)", MarketEventCategory.Macro, 3,
                    AtEastern(NthTradingDay(year, month, 1), 10, 0));
                Add($"ism-svc-{year}-{month:00}", "ISM usługi (wg reguły – 3. dzień sesji)", MarketEventCategory.Macro, 2,
                    AtEastern(NthTradingDay(year, month, 3), 10, 0));
            }
        }

        foreach (var meeting in FomcSchedule.Meetings)
        {
            var sep = meeting.WithProjections ? " + projekcje (SEP)" : string.Empty;
            Add($"fomc-{meeting.Decision:yyyy-MM-dd}", $"FOMC – decyzja w sprawie stóp{sep}", MarketEventCategory.Fomc, 3,
                AtEastern(meeting.Decision, 14, 0));
            Add($"fomc-presser-{meeting.Decision:yyyy-MM-dd}", "FOMC – konferencja prezesa Fed", MarketEventCategory.Fomc, 3,
                AtEastern(meeting.Decision, 14, 30));
            Add($"fomc-minutes-{meeting.Decision:yyyy-MM-dd}", "FOMC – protokół (minutes)", MarketEventCategory.Fomc, 2,
                AtEastern(meeting.Decision.AddDays(21), 14, 0));
        }

        events.Sort((a, b) => a.Start.CompareTo(b.Start));
        return events;
    }

    // =====================================================================
    // Pomocnicze
    // =====================================================================

    /// <summary>Dzień wolny w sobotę → piątek, w niedzielę → poniedziałek.</summary>
    private static DateOnly Observed(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => date.AddDays(-1),
        DayOfWeek.Sunday => date.AddDays(1),
        _ => date,
    };

    /// <summary>N-ty dany dzień tygodnia w miesiącu.</summary>
    public static DateOnly NthWeekday(int year, int month, DayOfWeek day, int n)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)day - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + (n - 1) * 7);
    }

    private static DateOnly LastWeekday(int year, int month, DayOfWeek day)
    {
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var offset = ((int)last.DayOfWeek - (int)day + 7) % 7;
        return last.AddDays(-offset);
    }

    /// <summary>Niedziela Wielkanocna (kalendarz gregoriański, algorytm Meeusa/Jonesa/Butchera).</summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }
}

/// <summary>
/// Posiedzenia FOMC z oficjalnego kalendarza Fed (federalreserve.gov, sprawdzone 2.12.2026). Dzień decyzji = drugi dzień
/// posiedzenia; WithProjections – posiedzenie z projekcjami (SEP). Kolejne lata trzeba dopisać ze strony Fed.
/// </summary>
public static class FomcSchedule
{
    public sealed record Meeting(DateOnly Decision, bool WithProjections);

    public static IReadOnlyList<Meeting> Meetings { get; } =
    [
        new(new DateOnly(2026, 1, 28), false),
        new(new DateOnly(2026, 3, 18), true),
        new(new DateOnly(2026, 4, 29), false),
        new(new DateOnly(2026, 6, 17), true),
        new(new DateOnly(2026, 7, 29), false),
        new(new DateOnly(2026, 9, 16), true),
        new(new DateOnly(2026, 10, 28), false),
        new(new DateOnly(2026, 12, 9), true),

        // 2027 – terminy wstępne (strona Fed, aktualizacja 18.11.2026); projekcje (SEP) jeszcze nieoznaczone.
        new(new DateOnly(2027, 1, 27), false),
        new(new DateOnly(2027, 3, 17), false),
        new(new DateOnly(2027, 4, 28), false),
        new(new DateOnly(2027, 6, 9), false),
        new(new DateOnly(2027, 7, 28), false),
        new(new DateOnly(2027, 9, 15), false),
        new(new DateOnly(2027, 10, 27), false),
        new(new DateOnly(2027, 11, 17), false),
    ];
}
