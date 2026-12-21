namespace MarketProfile.Core;

/// <summary>Poziom poprzedniego okresu (świecy tygodniowej / miesięcznej) rysowany na wykresie TPO.</summary>
public enum PeriodLevelKind
{
    /// <summary>M_LAST_HIGH – szczyt poprzedniego miesiąca.</summary>
    MonthHigh,

    /// <summary>M_LAST_LOW – dołek poprzedniego miesiąca.</summary>
    MonthLow,

    /// <summary>W_LAST_HIGH – szczyt poprzedniego tygodnia.</summary>
    WeekHigh,

    /// <summary>W_LAST_LOW – dołek poprzedniego tygodnia.</summary>
    WeekLow,

    /// <summary>M_LAST_HB – połowa (halfback) świecy poprzedniego miesiąca.</summary>
    MonthHalfback,

    /// <summary>W_LAST_HB – połowa (halfback) świecy poprzedniego tygodnia.</summary>
    WeekHalfback,
}

/// <summary>Poziomy HIGH / HB / LOW poprzedniego tygodnia i miesiąca (ze świec W / M zapisanych w bazie).</summary>
public static class PeriodLevels
{
    /// <summary>Wszystkie rodzaje w kolejności wyświetlania.</summary>
    public static IReadOnlyList<PeriodLevelKind> All { get; } =
    [
        PeriodLevelKind.MonthHigh, PeriodLevelKind.MonthHalfback, PeriodLevelKind.MonthLow,
        PeriodLevelKind.WeekHigh, PeriodLevelKind.WeekHalfback, PeriodLevelKind.WeekLow,
    ];

    /// <summary>Nazwa domyślna (opis linii), np. „M_LAST_HIGH”.</summary>
    public static string DefaultName(this PeriodLevelKind kind) => kind switch
    {
        PeriodLevelKind.MonthHigh => "M_LAST_HIGH",
        PeriodLevelKind.MonthLow => "M_LAST_LOW",
        PeriodLevelKind.MonthHalfback => "M_LAST_HB",
        PeriodLevelKind.WeekHigh => "W_LAST_HIGH",
        PeriodLevelKind.WeekLow => "W_LAST_LOW",
        PeriodLevelKind.WeekHalfback => "W_LAST_HB",
        _ => kind.ToString(),
    };

    /// <summary>Interwał świecy, z której pochodzi poziom.</summary>
    public static BarInterval Interval(this PeriodLevelKind kind) =>
        kind is PeriodLevelKind.MonthHigh or PeriodLevelKind.MonthLow or PeriodLevelKind.MonthHalfback
            ? BarInterval.Month
            : BarInterval.Week;

    /// <summary>Czy to szczyt (HIGH) okresu.</summary>
    public static bool IsHigh(this PeriodLevelKind kind) => kind is PeriodLevelKind.MonthHigh or PeriodLevelKind.WeekHigh;

    /// <summary>Czy to połowa (halfback) świecy okresu.</summary>
    public static bool IsHalfback(this PeriodLevelKind kind) => kind is PeriodLevelKind.MonthHalfback or PeriodLevelKind.WeekHalfback;

    /// <summary>
    /// Cena poziomu ze świecy okresu. Halfback = (High + Low) / 2, zaokrąglony do ticka (gdy podany) jak HB profilu.
    /// </summary>
    public static decimal PriceFrom(this PeriodLevelKind kind, Bar bar, decimal tickSize = 0m)
    {
        if (kind.IsHalfback())
        {
            var mid = (bar.High + bar.Low) / 2;
            return tickSize > 0 ? Math.Round(mid / tickSize, MidpointRounding.AwayFromZero) * tickSize : mid;
        }

        return kind.IsHigh() ? bar.High : bar.Low;
    }

    /// <summary>Początek okresu (poniedziałek / 1. dzień miesiąca), do którego należy data handlowa.</summary>
    public static DateOnly PeriodStart(BarInterval interval, DateOnly tradingDate) =>
        DateOnly.FromDateTime(interval.PeriodStart(new DateTimeOffset(tradingDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)).UtcDateTime);

    /// <summary>Początek okresu poprzedzającego okres, do którego należy data handlowa.</summary>
    public static DateOnly PreviousPeriodStart(BarInterval interval, DateOnly tradingDate)
    {
        var currentStart = PeriodStart(interval, tradingDate);
        return interval == BarInterval.Month ? currentStart.AddMonths(-1) : currentStart.AddDays(-7);
    }

    /// <summary>
    /// Świeca poprzedniego okresu (tygodnia / miesiąca) względem daty handlowej – bieżący, niezamknięty okres nigdy
    /// nie jest brany. Świece posortowane rosnąco wg czasu (początek okresu, jak w bazie). Null – w danych brak świecy
    /// dokładnie poprzedniego okresu (starszej nie podstawiamy – opis „LAST” byłby mylący).
    /// </summary>
    public static Bar? Previous(IReadOnlyList<Bar> bars, BarInterval interval, DateOnly tradingDate)
    {
        var previousStart = PreviousPeriodStart(interval, tradingDate);
        for (var i = bars.Count - 1; i >= 0; i--)
        {
            var start = DateOnly.FromDateTime(interval.PeriodStart(bars[i].Time).UtcDateTime);
            if (start == previousStart)
            {
                return bars[i];
            }

            if (start < previousStart)
            {
                break;
            }
        }

        return null;
    }
}
