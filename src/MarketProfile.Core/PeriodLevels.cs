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
}

/// <summary>Poziomy HIGH / LOW poprzedniego tygodnia i miesiąca (ze świec W / M zapisanych w bazie).</summary>
public static class PeriodLevels
{
    /// <summary>Wszystkie rodzaje w kolejności wyświetlania.</summary>
    public static IReadOnlyList<PeriodLevelKind> All { get; } =
        [PeriodLevelKind.MonthHigh, PeriodLevelKind.MonthLow, PeriodLevelKind.WeekHigh, PeriodLevelKind.WeekLow];

    /// <summary>Nazwa domyślna (opis linii), np. „M_LAST_HIGH”.</summary>
    public static string DefaultName(this PeriodLevelKind kind) => kind switch
    {
        PeriodLevelKind.MonthHigh => "M_LAST_HIGH",
        PeriodLevelKind.MonthLow => "M_LAST_LOW",
        PeriodLevelKind.WeekHigh => "W_LAST_HIGH",
        PeriodLevelKind.WeekLow => "W_LAST_LOW",
        _ => kind.ToString(),
    };

    /// <summary>Interwał świecy, z której pochodzi poziom.</summary>
    public static BarInterval Interval(this PeriodLevelKind kind) =>
        kind is PeriodLevelKind.MonthHigh or PeriodLevelKind.MonthLow ? BarInterval.Month : BarInterval.Week;

    /// <summary>Czy to szczyt (HIGH) okresu.</summary>
    public static bool IsHigh(this PeriodLevelKind kind) => kind is PeriodLevelKind.MonthHigh or PeriodLevelKind.WeekHigh;

    /// <summary>Cena poziomu ze świecy okresu.</summary>
    public static decimal PriceFrom(this PeriodLevelKind kind, Bar bar) => kind.IsHigh() ? bar.High : bar.Low;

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
