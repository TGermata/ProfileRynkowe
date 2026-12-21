namespace MarketProfile.Core.Fundamentals;

/// <summary>Spółka z branży (ten sam kod SIC) z wartościami za kwartał kalendarzowy z SEC „frames”.</summary>
public sealed record PeerCompany(
    long Cik,
    string Name,
    double Revenue,
    double? RevenueYoY,
    double? GrossMargin,
    double? OperatingMargin,
    double? NetMargin,
    double? RndShare);

/// <summary>Wskaźnik spółki na tle branży: wartość, mediana, percentyl (0–1, część spółek z gorszym wynikiem) i liczba spółek.</summary>
public sealed record IndustryStat(string Name, RatioFormat Format, double? Company, double? Median, double? Percentile, int Count);

/// <summary>Wartości pozycji za jeden kwartał kalendarzowy dla wszystkich spółek (CIK → wartość).</summary>
public sealed record FrameData(
    IReadOnlyDictionary<long, double> Revenue,
    IReadOnlyDictionary<long, double> RevenueYearAgo,
    IReadOnlyDictionary<long, double> GrossProfit,
    IReadOnlyDictionary<long, double> OperatingIncome,
    IReadOnlyDictionary<long, double> NetIncome,
    IReadOnlyDictionary<long, double> Rnd);

/// <summary>Porównanie spółki z branżą (spółki z tym samym kodem SIC, które raportowały ten kwartał).</summary>
public static class IndustryComparison
{
    /// <summary>Spółki z branży, które mają przychody w kwartale (od największej).</summary>
    public static IReadOnlyList<PeerCompany> Peers(IReadOnlyDictionary<long, string> sicCompanies, FrameData frames) =>
    [
        .. sicCompanies
            .Where(c => frames.Revenue.TryGetValue(c.Key, out var revenue) && revenue > 0)
            .Select(c =>
            {
                var revenue = frames.Revenue[c.Key];
                return new PeerCompany(c.Key, c.Value, revenue,
                    frames.RevenueYearAgo.TryGetValue(c.Key, out var ago) && ago > 0 ? revenue / ago - 1 : null,
                    Share(frames.GrossProfit, c.Key, revenue),
                    Share(frames.OperatingIncome, c.Key, revenue),
                    Share(frames.NetIncome, c.Key, revenue),
                    Share(frames.Rnd, c.Key, revenue));
            })
            .OrderByDescending(p => p.Revenue),
    ];

    /// <summary>Statystyki wskaźników spółki <paramref name="cik"/> na tle <paramref name="peers"/>.</summary>
    public static IReadOnlyList<IndustryStat> Stats(IReadOnlyList<PeerCompany> peers, long cik)
    {
        var company = peers.FirstOrDefault(p => p.Cik == cik);
        return
        [
            Stat("Dynamika przychodów r/r", peers, company, p => p.RevenueYoY),
            Stat("Marża brutto", peers, company, p => p.GrossMargin),
            Stat("Marża operacyjna", peers, company, p => p.OperatingMargin),
            Stat("Marża netto", peers, company, p => p.NetMargin),
            Stat("R&D / przychody", peers, company, p => p.RndShare),
        ];
    }

    private static IndustryStat Stat(string name, IReadOnlyList<PeerCompany> peers, PeerCompany? company, Func<PeerCompany, double?> value)
    {
        var values = peers.Select(value).OfType<double>().ToList();
        var own = company is null ? null : value(company);
        return new IndustryStat(name, RatioFormat.Percent, own, Median(values), own is { } v ? Percentile(values, v) : null, values.Count);
    }

    /// <summary>Mediana (null dla pustej listy).</summary>
    public static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>Percentyl wartości: (liczba mniejszych + ½ równych) / liczba wszystkich.</summary>
    public static double? Percentile(IReadOnlyList<double> values, double value) =>
        values.Count == 0 ? null : (values.Count(v => v < value) + 0.5 * values.Count(v => v == value)) / values.Count;

    /// <summary>
    /// Ostatni kwartał kalendarzowy zakończony co najmniej 60 dni temu – większość spółek zdążyła już złożyć 10-Q
    /// (termin 40–45 dni). Q4 bywa opóźniony (10-K do 90 dni), wtedy we „frames” jest mniej spółek.
    /// </summary>
    public static (int Year, int Quarter) LatestReportedQuarter(DateOnly today)
    {
        var date = today.AddDays(-60);
        var quarter = (date.Month - 1) / 3 + 1;  // kwartał, w którym leży data – jeszcze niezakończony
        // Q4 we „frames” jest prawie pusty: spółki z rokiem kalendarzowym podają go tylko w raporcie rocznym (12 miesięcy),
        // więc zamiast Q4 – Q3 tego roku.
        return quarter == 1 ? (date.Year - 1, 3) : (date.Year, quarter - 1);
    }

    /// <summary>Nazwa okresu „frames”, np. CY2025Q3.</summary>
    public static string FramePeriod(int year, int quarter) => $"CY{year}Q{quarter}";

    private static double? Share(IReadOnlyDictionary<long, double> values, long cik, double revenue) =>
        values.TryGetValue(cik, out var value) ? value / revenue : null;
}
