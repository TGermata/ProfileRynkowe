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
public sealed record IndustryStat(IndustryMetric Metric, string Name, RatioFormat Format, double? Company, double? Median, double? Percentile, int Count);

/// <summary>Wskaźnik porównania z branżą (wiersze tabeli „Branża” i wykres słupkowy).</summary>
public enum IndustryMetric
{
    RevenueYoY,
    GrossMargin,
    OperatingMargin,
    NetMargin,
    Rnd,
    Revenue,
}

/// <summary>Rodzaj słupka: wybrana spółka, mediana branży albo konkurent.</summary>
public enum IndustryBarKind
{
    Company,
    Median,
    Peer,
}

/// <summary>Słupek wykresu porównania: nazwa, wartość i rodzaj.</summary>
public sealed record IndustryBar(string Name, double Value, IndustryBarKind Kind);

/// <summary>Słupki wykresu (od największej wartości) i liczba spółek branży pominiętych z braku danych wskaźnika.</summary>
public sealed record IndustryBars(IReadOnlyList<IndustryBar> Bars, int SkippedWithoutData);

/// <summary>Konkurent z pełnymi danymi: CIK, ticker (zapis SEC), nazwa i miejsce według przychodów kwartału (1 = największy).</summary>
public sealed record IndustryPeer(long Cik, string Ticker, string Name, int Rank);

/// <summary>Wskaźnik spółki wobec konkurentów: wartość, mediana konkurentów, miejsce (od najwyższej wartości) i percentyl.</summary>
public sealed record PeerRatioStat(int Index, string Name, RatioFormat Format, double? Company, double? Median, int? Rank,
    int Count, double? Percentile);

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
            .. StatMetrics.Select(metric => Stat(metric, peers, company)),
        ];
    }

    /// <summary>Wskaźniki tabeli statystyk (bez przychodów – te tylko na wykresie).</summary>
    public static IReadOnlyList<IndustryMetric> StatMetrics { get; } =
        [IndustryMetric.RevenueYoY, IndustryMetric.GrossMargin, IndustryMetric.OperatingMargin, IndustryMetric.NetMargin, IndustryMetric.Rnd];

    /// <summary>Nazwa wskaźnika (wiersz tabeli, tytuł wykresu).</summary>
    public static string Name(IndustryMetric metric) => metric switch
    {
        IndustryMetric.RevenueYoY => "Dynamika przychodów r/r",
        IndustryMetric.GrossMargin => "Marża brutto",
        IndustryMetric.OperatingMargin => "Marża operacyjna",
        IndustryMetric.NetMargin => "Marża netto",
        IndustryMetric.Rnd => "R&D / przychody",
        _ => "Przychody (kwartał)",
    };

    /// <summary>Wartość wskaźnika spółki (udziały jako ułamek, przychody w USD).</summary>
    public static double? Value(PeerCompany peer, IndustryMetric metric) => metric switch
    {
        IndustryMetric.RevenueYoY => peer.RevenueYoY,
        IndustryMetric.GrossMargin => peer.GrossMargin,
        IndustryMetric.OperatingMargin => peer.OperatingMargin,
        IndustryMetric.NetMargin => peer.NetMargin,
        IndustryMetric.Rnd => peer.RndShare,
        _ => peer.Revenue,
    };

    private static IndustryStat Stat(IndustryMetric metric, IReadOnlyList<PeerCompany> peers, PeerCompany? company)
    {
        var values = peers.Select(p => Value(p, metric)).OfType<double>().ToList();
        var own = company is null ? null : Value(company, metric);
        return new IndustryStat(metric, Name(metric), RatioFormat.Percent, own, Median(values), own is { } v ? Percentile(values, v) : null, values.Count);
    }

    /// <summary>
    /// Słupki wykresu: <paramref name="top"/> największych spółek branży (według przychodów, <paramref name="peers"/> są już tak
    /// posortowane), wybrana spółka (dołożona, gdy spoza czołówki) i mediana całej branży; od największej wartości.
    /// Spółki bez wartości wskaźnika są pomijane (liczone w <see cref="IndustryBars.SkippedWithoutData"/> – w całej branży).
    /// <paramref name="only"/> – zawęża czołówkę do tych CIK (np. spółek notowanych); mediana zostaje z całej branży.
    /// </summary>
    public static IndustryBars Bars(IReadOnlyList<PeerCompany> peers, long cik, IndustryMetric metric, int top = 10,
        IReadOnlySet<long>? only = null)
    {
        var values = peers.Select(p => Value(p, metric)).OfType<double>().ToList();
        var candidates = only is null ? peers : peers.Where(p => only.Contains(p.Cik));
        var shown = candidates.Where(p => p.Cik != cik).Take(top).Concat(peers.Where(p => p.Cik == cik)).DistinctBy(p => p.Cik);
        var bars = shown
            .Select(p => (Peer: p, Value: Value(p, metric)))
            .Where(p => p.Value is { } v && double.IsFinite(v))
            .Select(p => new IndustryBar(p.Peer.Name, p.Value!.Value, p.Peer.Cik == cik ? IndustryBarKind.Company : IndustryBarKind.Peer))
            .ToList();
        if (Median(values) is { } median)
        {
            bars.Add(new IndustryBar("Mediana branży", median, IndustryBarKind.Median));
        }

        return new IndustryBars([.. bars.OrderByDescending(b => b.Value)], peers.Count - values.Count);
    }

    /// <summary>
    /// Konkurenci do pełnego porównania: <paramref name="count"/> największych spółek branży (według przychodów kwartału,
    /// <paramref name="peers"/> są już tak posortowane) notowanych na giełdzie (z tickerem), bez spółki <paramref name="excludeCik"/>.
    /// </summary>
    public static IReadOnlyList<IndustryPeer> TopListed(IReadOnlyList<PeerCompany> peers, IReadOnlyDictionary<long, string> tickerByCik,
        long excludeCik, int count = 10) =>
    [
        .. peers
            .Where(p => p.Cik != excludeCik && tickerByCik.ContainsKey(p.Cik))
            .Take(count)
            .Select((p, i) => new IndustryPeer(p.Cik, tickerByCik[p.Cik], p.Name, i + 1)),
    ];

    /// <summary>
    /// Wskaźniki z <see cref="FundamentalRatios.All"/> spółki na tle konkurentów (te same indeksy co w
    /// <see cref="FundamentalRatios.Compute"/>): mediana konkurentów, miejsce spółki wśród konkurentów i jej (1 = najwyższa
    /// wartość) oraz percentyl (część konkurentów z niższą wartością). Konkurenci bez wartości są pomijani.
    /// </summary>
    public static IReadOnlyList<PeerRatioStat> PeerRatios(IReadOnlyList<double?> company, IReadOnlyList<IReadOnlyList<double?>> peers)
    {
        var result = new List<PeerRatioStat>();
        for (var i = 0; i < FundamentalRatios.All.Count; i++)
        {
            var definition = FundamentalRatios.All[i];
            var values = peers.Select(p => p.ElementAtOrDefault(i)).OfType<double>().Where(double.IsFinite).ToList();
            var own = company.ElementAtOrDefault(i) is { } v && double.IsFinite(v) ? v : (double?)null;
            result.Add(new PeerRatioStat(i, definition.Name, definition.Format, own, Median(values),
                own is { } o ? values.Count(x => x > o) + 1 : null, values.Count, own is { } p ? Percentile(values, p) : null));
        }

        return result;
    }

    /// <summary>Słupki wskaźnika <paramref name="index"/>: konkurenci, spółka i mediana konkurentów; od największej wartości.</summary>
    public static IndustryBars RatioBars(string companyName, IReadOnlyList<double?> company,
        IReadOnlyList<(string Name, IReadOnlyList<double?> Ratios)> peers, int index)
    {
        static double? At(IReadOnlyList<double?> ratios, int i) => ratios.ElementAtOrDefault(i) is { } v && double.IsFinite(v) ? v : null;
        var bars = new List<IndustryBar>();
        foreach (var (name, ratios) in peers)
        {
            if (At(ratios, index) is { } v)
            {
                bars.Add(new IndustryBar(name, v, IndustryBarKind.Peer));
            }
        }

        var peerValues = bars.Select(b => b.Value).ToList();
        if (At(company, index) is { } own)
        {
            bars.Add(new IndustryBar(companyName, own, IndustryBarKind.Company));
        }

        if (Median(peerValues) is { } median)
        {
            bars.Add(new IndustryBar("Mediana konkurentów", median, IndustryBarKind.Median));
        }

        return new IndustryBars([.. bars.OrderByDescending(b => b.Value)], peers.Count - peerValues.Count);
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

    /// <summary>
    /// Wartości spółki za kwartał kalendarzowy z jej własnych serii (gdy brak jej we „frames” – np. czwarty kwartał roku
    /// obrotowego jest tylko w raporcie rocznym, a serie wyliczają go z roku minus trzy kwartały): kwartał obrachunkowy
    /// kończący się najbliżej końca kwartału kalendarzowego (najwyżej 45 dni różnicy). Null – brak takiego kwartału albo przychodów.
    /// </summary>
    public static PeerCompany? FromSeries(long cik, string name, CompanySeries series, int year, int quarter)
    {
        var calendarEnd = new DateOnly(year, quarter * 3, 1).AddMonths(1).AddDays(-1);
        var ends = FundamentalAnalysis.QuarterEnds(series)
            .Where(e => Math.Abs(e.DayNumber - calendarEnd.DayNumber) <= 45)
            .OrderBy(e => Math.Abs(e.DayNumber - calendarEnd.DayNumber))
            .ToList();
        if (ends.Count == 0 || FundamentalAnalysis.At(series, FundamentalMetric.Revenue, ends[0]) is not { } revenue || revenue <= 0)
        {
            return null;
        }

        var end = ends[0];
        double? Share(FundamentalMetric metric) => FundamentalAnalysis.At(series, metric, end) is { } v ? v / revenue : null;
        return new PeerCompany(cik, name, revenue,
            FundamentalAnalysis.Growth(revenue, FundamentalAnalysis.YearAgo(series, FundamentalMetric.Revenue, end)),
            Share(FundamentalMetric.GrossProfit), Share(FundamentalMetric.OperatingIncome), Share(FundamentalMetric.NetIncome),
            Share(FundamentalMetric.ResearchAndDevelopment));
    }

    /// <summary>Nazwa okresu „frames”, np. CY2025Q3.</summary>
    public static string FramePeriod(int year, int quarter) => $"CY{year}Q{quarter}";

    private static double? Share(IReadOnlyDictionary<long, double> values, long cik, double revenue) =>
        values.TryGetValue(cik, out var value) ? value / revenue : null;
}
