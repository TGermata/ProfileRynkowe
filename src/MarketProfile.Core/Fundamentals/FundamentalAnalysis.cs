namespace MarketProfile.Core.Fundamentals;

/// <summary>Wyceny spółki na dzień: cena, kapitalizacja i wskaźniki (null – brak danych albo mianownik ≤ 0).</summary>
public sealed record ValuationSnapshot(
    DateOnly? QuarterEnd,
    double? Price,
    double? MarketCap,
    double? EnterpriseValue,
    double? Pe,
    double? Ps,
    double? Pb,
    double? EvEbitda,
    double? DividendYield,
    double? EpsTtm,
    double? RevenueTtm);

/// <summary>Jeden kwartał w tabeli: wyniki, marże, dynamika i wycena na koniec kwartału.</summary>
public sealed record QuarterRow(
    DateOnly End,
    double? Revenue,
    double? RevenueYoY,
    double? GrossMargin,
    double? OperatingMargin,
    double? NetMargin,
    double? NetIncome,
    double? Eps,
    double? EpsYoY,
    double? EpsTtm,
    double? FreeCashFlow,
    double? Price,
    double? Pe,
    bool Derived);

/// <summary>
/// Wyliczenia na kwartalnych seriach spółki: wartości TTM (suma 4 ostatnich kwartałów), wyceny, marże, dynamika r/r.
/// Cenę podaje wywołujący (świece dzienne z IB) – funkcja „cena zamknięcia w dniu albo ostatnia wcześniejsza”.
/// </summary>
public static class FundamentalAnalysis
{
    /// <summary>Koniec najstarszego z 4 kwartałów TTM jest ~9 miesięcy (273 dni) przed końcem ostatniego – dłużej = luka.</summary>
    private const int TtmSpanDays = 300;

    /// <summary>Stan bilansowy starszy niż ~7 miesięcy nie jest już „bieżący”.</summary>
    private const int MaxInstantAgeDays = 220;

    /// <summary>Liczba akcji z okładki raportu (dei) jest podawana kilka tygodni po końcu kwartału.</summary>
    private const int SharesCoverLagDays = 75;

    /// <summary>Suma 4 kwartałów kończących się w <paramref name="end"/> (null, gdy któregoś brakuje).</summary>
    public static double? Ttm(CompanySeries series, FundamentalMetric metric, DateOnly end)
    {
        var window = series[metric].Where(v => v.End <= end).TakeLast(4).ToList();
        return window.Count == 4 && window[^1].End == end && end.DayNumber - window[0].End.DayNumber <= TtmSpanDays
            ? window.Sum(v => v.Value)
            : null;
    }

    /// <summary>Wartość kwartału kończącego się dokładnie w <paramref name="end"/>.</summary>
    public static double? At(CompanySeries series, FundamentalMetric metric, DateOnly end) =>
        series[metric].FirstOrDefault(v => v.End == end) is { End.DayNumber: > 0 } value ? value.Value : null;

    /// <summary>Ostatni stan na dzień nie późniejszy niż <paramref name="date"/> (i nie starszy niż ~7 miesięcy).</summary>
    public static double? InstantAt(CompanySeries series, FundamentalMetric metric, DateOnly date) =>
        series[metric].LastOrDefault(v => v.End <= date) is { End.DayNumber: > 0 } value && date.DayNumber - value.End.DayNumber <= MaxInstantAgeDays
            ? value.Value
            : null;

    /// <summary>
    /// Liczba akcji na dzień <paramref name="date"/>: z okładki raportu (podana do ~75 dni po dniu), a gdy jej brak –
    /// średnia rozwodniona liczba akcji z ostatniego kwartału.
    /// </summary>
    public static double? SharesAt(CompanySeries series, DateOnly date)
    {
        var shares = series[FundamentalMetric.SharesOutstanding]
            .LastOrDefault(v => v.End.DayNumber <= date.DayNumber + SharesCoverLagDays);
        if (shares.End.DayNumber > 0 && date.DayNumber - shares.End.DayNumber <= MaxInstantAgeDays && shares.Value > 0)
        {
            return shares.Value;
        }

        return InstantAt(series, FundamentalMetric.DilutedShares, date) is > 0 and var diluted ? diluted : null;
    }

    /// <summary>Dług: łączny (LongTermDebt), a gdy go brak – długoterminowy + bieżąca część; brak tagów = 0.</summary>
    public static double DebtAt(CompanySeries series, DateOnly date) =>
        InstantAt(series, FundamentalMetric.DebtTotal, date)
        ?? (InstantAt(series, FundamentalMetric.DebtNoncurrent, date) ?? 0) + (InstantAt(series, FundamentalMetric.DebtCurrent, date) ?? 0);

    /// <summary>Koniec ostatniego kwartału z przychodami albo zyskiem netto, nie późniejszy niż <paramref name="date"/>.</summary>
    public static DateOnly? LastQuarterEnd(CompanySeries series, DateOnly date) =>
        QuarterEnds(series).LastOrDefault(e => e <= date) is { DayNumber: > 0 } end ? end : null;

    /// <summary>Końce kwartałów (przychody ∪ zysk netto), rosnąco.</summary>
    public static IReadOnlyList<DateOnly> QuarterEnds(CompanySeries series) =>
    [
        .. series[FundamentalMetric.Revenue].Select(v => v.End)
            .Union(series[FundamentalMetric.NetIncome].Select(v => v.End))
            .Order(),
    ];

    /// <summary>Wyceny na dzień <paramref name="date"/> przy cenie <paramref name="price"/> (null – tylko wartości TTM).</summary>
    public static ValuationSnapshot Valuation(CompanySeries series, DateOnly date, double? price)
    {
        if (LastQuarterEnd(series, date) is not { } end)
        {
            return new ValuationSnapshot(null, price, null, null, null, null, null, null, null, null, null);
        }

        var epsTtm = Ttm(series, FundamentalMetric.EpsDiluted, end);
        var revenueTtm = Ttm(series, FundamentalMetric.Revenue, end);
        var ebitdaTtm = Ttm(series, FundamentalMetric.OperatingIncome, end) is { } operating &&
                        Ttm(series, FundamentalMetric.DepreciationAmortization, end) is { } da
            ? operating + da
            : (double?)null;
        var dividendTtm = Ttm(series, FundamentalMetric.DividendsPerShare, end);
        var shares = SharesAt(series, date);
        var marketCap = price * shares;
        var cash = InstantAt(series, FundamentalMetric.Cash, date) ?? 0;
        var enterpriseValue = marketCap + DebtAt(series, date) - cash;
        var equity = InstantAt(series, FundamentalMetric.Equity, date);

        return new ValuationSnapshot(
            end, price, marketCap, enterpriseValue,
            Pe: Ratio(price, epsTtm),
            Ps: Ratio(marketCap, revenueTtm),
            Pb: Ratio(marketCap, equity),
            EvEbitda: Ratio(enterpriseValue, ebitdaTtm),
            DividendYield: price is > 0 && dividendTtm is { } dividend ? dividend / price : null,
            epsTtm, revenueTtm);
    }

    /// <summary>
    /// Wiersze kwartałów (od najnowszego), najwyżej <paramref name="count"/>. <paramref name="priceAt"/> – cena zamknięcia
    /// w dniu albo ostatnia wcześniejsza (null – brak notowań).
    /// </summary>
    public static IReadOnlyList<QuarterRow> Quarters(CompanySeries series, Func<DateOnly, double?> priceAt, int count = 20)
    {
        var rows = new List<QuarterRow>();
        foreach (var end in QuarterEnds(series).Reverse().Take(count))
        {
            var revenue = At(series, FundamentalMetric.Revenue, end);
            var netIncome = At(series, FundamentalMetric.NetIncome, end);
            var eps = At(series, FundamentalMetric.EpsDiluted, end);
            var epsTtm = Ttm(series, FundamentalMetric.EpsDiluted, end);
            var price = priceAt(end);
            var fcf = At(series, FundamentalMetric.OperatingCashFlow, end) is { } cfo
                ? cfo - (At(series, FundamentalMetric.Capex, end) ?? 0)
                : (double?)null;
            var derived = series[FundamentalMetric.Revenue].Concat(series[FundamentalMetric.NetIncome])
                .Any(v => v.End == end && v.Derived);

            rows.Add(new QuarterRow(
                end, revenue,
                RevenueYoY: Growth(revenue, YearAgo(series, FundamentalMetric.Revenue, end)),
                GrossMargin: Ratio(At(series, FundamentalMetric.GrossProfit, end), revenue),
                OperatingMargin: Ratio(At(series, FundamentalMetric.OperatingIncome, end), revenue),
                NetMargin: Ratio(netIncome, revenue),
                netIncome, eps,
                EpsYoY: Growth(eps, YearAgo(series, FundamentalMetric.EpsDiluted, end)),
                epsTtm, fcf, price,
                Pe: Ratio(price, epsTtm),
                derived));
        }

        return rows;
    }

    /// <summary>Wartość sprzed roku: kwartał kończący się 350–380 dni wcześniej.</summary>
    public static double? YearAgo(CompanySeries series, FundamentalMetric metric, DateOnly end) =>
        series[metric].LastOrDefault(v => end.DayNumber - v.End.DayNumber is >= 350 and <= 380) is { End.DayNumber: > 0 } value
            ? value.Value
            : null;

    /// <summary>Zmiana względna (0.1 = +10%); null przy braku danych albo bazie ≤ 0.</summary>
    public static double? Growth(double? current, double? previous) =>
        current is { } c && previous is > 0 and var p ? (c - p) / p : null;

    /// <summary>Iloraz; null przy braku danych albo mianowniku ≤ 0 (np. P/E przy stracie).</summary>
    private static double? Ratio(double? numerator, double? denominator) =>
        numerator is { } n && denominator is > 0 and var d ? n / d : null;
}
