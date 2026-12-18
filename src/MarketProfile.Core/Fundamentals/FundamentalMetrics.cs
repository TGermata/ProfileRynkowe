namespace MarketProfile.Core.Fundamentals;

/// <summary>Pozycja ze sprawozdań spółki (SEC EDGAR, XBRL) używana w zakładce „Fundamenty”.</summary>
public enum FundamentalMetric
{
    Revenue,
    GrossProfit,
    OperatingIncome,
    NetIncome,
    EpsDiluted,
    OperatingCashFlow,
    Capex,
    DepreciationAmortization,
    DividendsPerShare,
    DilutedShares,
    Cash,
    DebtTotal,
    DebtNoncurrent,
    DebtCurrent,
    Equity,
    SharesOutstanding,
    CostOfRevenue,
    ResearchAndDevelopment,
    SellingGeneralAdministrative,
    InterestExpense,
    IncomeTax,
    PretaxIncome,
    ShareBasedCompensation,
    Buybacks,
    DividendsPaid,
    Assets,
    Liabilities,
    AssetsCurrent,
    LiabilitiesCurrent,
    Inventory,
    Receivables,
    Goodwill,
}

/// <summary>
/// Opis pozycji: tagi XBRL w kolejności pierwszeństwa (taksonomia, nazwa), jednostka, czy to przepływ za okres
/// (<see cref="Duration"/>; inaczej stan na dzień, np. gotówka) i czy kwartał można wyliczyć jako różnicę okresów
/// narastających (<see cref="Additive"/> – nie dla średniej liczby akcji).
/// </summary>
public sealed record MetricDefinition(
    FundamentalMetric Metric, IReadOnlyList<(string Taxonomy, string Tag)> Tags, string Unit, bool Duration, bool Additive);

/// <summary>Fakt XBRL: okres (<see cref="Start"/> = null dla stanu na dzień), wartość, data złożenia raportu.</summary>
public sealed record XbrlFact(DateOnly? Start, DateOnly End, double Value, DateOnly Filed);

/// <summary>Wartość pozycji za kwartał kończący się <see cref="End"/> (albo stan na ten dzień).</summary>
/// <param name="Derived">Wyliczona jako różnica okresów narastających (np. Q4 = rok − 9 miesięcy).</param>
public readonly record struct PeriodValue(DateOnly End, double Value, bool Derived);

/// <summary>Kwartalne serie wszystkich pozycji spółki (każda posortowana po dacie końca).</summary>
public sealed class CompanySeries(IReadOnlyDictionary<FundamentalMetric, IReadOnlyList<PeriodValue>> series)
{
    public static CompanySeries Empty { get; } = new(new Dictionary<FundamentalMetric, IReadOnlyList<PeriodValue>>());

    public IReadOnlyDictionary<FundamentalMetric, IReadOnlyList<PeriodValue>> All => series;

    public IReadOnlyList<PeriodValue> this[FundamentalMetric metric] => series.TryGetValue(metric, out var values) ? values : [];

    public bool IsEmpty => series.Values.All(v => v.Count == 0);
}

/// <summary>
/// Składanie kwartałów z faktów XBRL. Raporty 10-Q podają wyniki za 3 miesiące i narastająco (6, 9 miesięcy),
/// a przepływy pieniężne zwykle tylko narastająco; 10-K – za cały rok (bez osobnego Q4). Kwartał: fakt trwający
/// 80–100 dni albo różnica kolejnych okresów narastających od tego samego początku roku (tak powstaje Q4).
/// </summary>
public static class FundamentalMetrics
{
    private const string Gaap = "us-gaap";
    private const string Dei = "dei";
    private const string Usd = "USD";
    private const string UsdPerShare = "USD/shares";
    private const string Shares = "shares";

    /// <summary>Najkrótszy i najdłuższy kwartał w dniach (lata 52/53-tygodniowe mają kwartały 84–98 dni).</summary>
    private const int MinQuarterDays = 80;
    private const int MaxQuarterDays = 100;

    public static IReadOnlyList<MetricDefinition> Definitions { get; } =
    [
        Flow(FundamentalMetric.Revenue, Usd, "Revenues", "RevenueFromContractWithCustomerExcludingAssessedTax",
            "RevenueFromContractWithCustomerIncludingAssessedTax", "SalesRevenueNet", "SalesRevenueGoodsNet"),
        Flow(FundamentalMetric.GrossProfit, Usd, "GrossProfit"),
        Flow(FundamentalMetric.OperatingIncome, Usd, "OperatingIncomeLoss"),
        Flow(FundamentalMetric.NetIncome, Usd, "NetIncomeLoss", "ProfitLoss"),
        Flow(FundamentalMetric.EpsDiluted, UsdPerShare, "EarningsPerShareDiluted", "EarningsPerShareBasicAndDiluted", "EarningsPerShareBasic"),
        Flow(FundamentalMetric.OperatingCashFlow, Usd, "NetCashProvidedByUsedInOperatingActivities",
            "NetCashProvidedByUsedInOperatingActivitiesContinuingOperations"),
        Flow(FundamentalMetric.Capex, Usd, "PaymentsToAcquirePropertyPlantAndEquipment", "PaymentsToAcquireProductiveAssets"),
        Flow(FundamentalMetric.DepreciationAmortization, Usd, "DepreciationDepletionAndAmortization", "DepreciationAndAmortization",
            "DepreciationAmortizationAndAccretionNet", "Depreciation"),
        Flow(FundamentalMetric.DividendsPerShare, UsdPerShare, "CommonStockDividendsPerShareDeclared", "CommonStockDividendsPerShareCashPaid"),
        new(FundamentalMetric.DilutedShares, [(Gaap, "WeightedAverageNumberOfDilutedSharesOutstanding")], Shares, Duration: true, Additive: false),
        Stock(FundamentalMetric.Cash, Usd, "CashAndCashEquivalentsAtCarryingValue", "CashCashEquivalentsRestrictedCashAndRestrictedCashEquivalents"),
        Stock(FundamentalMetric.DebtTotal, Usd, "LongTermDebt"),
        Stock(FundamentalMetric.DebtNoncurrent, Usd, "LongTermDebtNoncurrent"),
        Stock(FundamentalMetric.DebtCurrent, Usd, "LongTermDebtCurrent", "DebtCurrent"),
        Stock(FundamentalMetric.Equity, Usd, "StockholdersEquity", "StockholdersEquityIncludingPortionAttributableToNoncontrollingInterest"),
        new(FundamentalMetric.SharesOutstanding, [(Dei, "EntityCommonStockSharesOutstanding"), (Gaap, "CommonStockSharesOutstanding")],
            Shares, Duration: false, Additive: false),
        Flow(FundamentalMetric.CostOfRevenue, Usd, "CostOfRevenue", "CostOfGoodsAndServicesSold", "CostOfGoodsSold"),
        Flow(FundamentalMetric.ResearchAndDevelopment, Usd, "ResearchAndDevelopmentExpense",
            "ResearchAndDevelopmentExpenseExcludingAcquiredInProcessCost"),
        Flow(FundamentalMetric.SellingGeneralAdministrative, Usd, "SellingGeneralAndAdministrativeExpense"),
        Flow(FundamentalMetric.InterestExpense, Usd, "InterestExpense", "InterestExpenseNonoperating", "InterestExpenseDebt"),
        Flow(FundamentalMetric.IncomeTax, Usd, "IncomeTaxExpenseBenefit"),
        Flow(FundamentalMetric.PretaxIncome, Usd, "IncomeLossFromContinuingOperationsBeforeIncomeTaxesExtraordinaryItemsNoncontrollingInterest",
            "IncomeLossFromContinuingOperationsBeforeIncomeTaxesMinorityInterestAndIncomeLossFromEquityMethodInvestments"),
        Flow(FundamentalMetric.ShareBasedCompensation, Usd, "ShareBasedCompensation", "AllocatedShareBasedCompensationExpense"),
        Flow(FundamentalMetric.Buybacks, Usd, "PaymentsForRepurchaseOfCommonStock"),
        Flow(FundamentalMetric.DividendsPaid, Usd, "PaymentsOfDividends", "PaymentsOfDividendsCommonStock"),
        Stock(FundamentalMetric.Assets, Usd, "Assets"),
        Stock(FundamentalMetric.Liabilities, Usd, "Liabilities"),
        Stock(FundamentalMetric.AssetsCurrent, Usd, "AssetsCurrent"),
        Stock(FundamentalMetric.LiabilitiesCurrent, Usd, "LiabilitiesCurrent"),
        Stock(FundamentalMetric.Inventory, Usd, "InventoryNet"),
        Stock(FundamentalMetric.Receivables, Usd, "AccountsReceivableNetCurrent"),
        Stock(FundamentalMetric.Goodwill, Usd, "Goodwill"),
    ];

    public static MetricDefinition Definition(FundamentalMetric metric) => Definitions.First(d => d.Metric == metric);

    private static MetricDefinition Flow(FundamentalMetric metric, string unit, params string[] tags) =>
        new(metric, [.. tags.Select(t => (Gaap, t))], unit, Duration: true, Additive: true);

    private static MetricDefinition Stock(FundamentalMetric metric, string unit, params string[] tags) =>
        new(metric, [.. tags.Select(t => (Gaap, t))], unit, Duration: false, Additive: false);

    /// <summary>
    /// Serie wszystkich pozycji. <paramref name="factsOf"/> – fakty danego tagu w jednostce pozycji (pusta lista, gdy brak).
    /// Tagi zapasowe uzupełniają okresy, których brak w tagach wcześniejszych na liście.
    /// </summary>
    public static CompanySeries Build(Func<string, string, string, IReadOnlyList<XbrlFact>> factsOf)
    {
        var result = new Dictionary<FundamentalMetric, IReadOnlyList<PeriodValue>>();
        foreach (var definition in Definitions)
        {
            var merged = new SortedDictionary<DateOnly, PeriodValue>();
            foreach (var (taxonomy, tag) in definition.Tags)
            {
                var facts = factsOf(taxonomy, tag, definition.Unit);
                var values = definition.Duration ? Quarters(facts, definition.Additive) : Instants(facts);
                foreach (var value in values)
                {
                    merged.TryAdd(value.End, value);
                }
            }

            result[definition.Metric] = [.. merged.Values];
        }

        result[FundamentalMetric.GrossProfit] = FillGrossProfit(
            result[FundamentalMetric.GrossProfit], result[FundamentalMetric.Revenue], result[FundamentalMetric.CostOfRevenue]);
        return new CompanySeries(result);
    }

    /// <summary>
    /// Zysk brutto uzupełniony o kwartały, w których spółka go nie podaje, a podaje przychody i koszt sprzedaży
    /// (przychody − koszt sprzedaży, <see cref="PeriodValue.Derived"/>). Zysk brutto z raportu ma pierwszeństwo.
    /// </summary>
    public static IReadOnlyList<PeriodValue> FillGrossProfit(
        IReadOnlyList<PeriodValue> grossProfit, IReadOnlyList<PeriodValue> revenue, IReadOnlyList<PeriodValue> costOfRevenue)
    {
        var merged = new SortedDictionary<DateOnly, PeriodValue>(grossProfit.ToDictionary(v => v.End));
        var revenueByEnd = revenue.ToDictionary(v => v.End);
        foreach (var cost in costOfRevenue)
        {
            if (!merged.ContainsKey(cost.End) && revenueByEnd.TryGetValue(cost.End, out var sales))
            {
                merged[cost.End] = new PeriodValue(cost.End, sales.Value - cost.Value, true);
            }
        }

        return [.. merged.Values];
    }

    /// <summary>Kwartały z faktów o czasie trwania: bezpośrednie (80–100 dni) i – gdy <paramref name="additive"/> – wyliczone z narastających.</summary>
    public static IReadOnlyList<PeriodValue> Quarters(IReadOnlyList<XbrlFact> facts, bool additive = true)
    {
        // Ten sam okres w kilku raportach (dane porównawcze, korekty) – najnowsze zgłoszenie.
        var periods = facts.Where(f => f.Start is not null && f.End > f.Start)
            .GroupBy(f => (Start: f.Start!.Value, f.End))
            .Select(g => g.MaxBy(f => f.Filed)!)
            .ToList();

        var quarters = new SortedDictionary<DateOnly, PeriodValue>();
        foreach (var fact in periods.Where(f => IsQuarter(f.Start!.Value, f.End)))
        {
            quarters[fact.End] = new PeriodValue(fact.End, fact.Value, false);
        }

        if (!additive)
        {
            return [.. quarters.Values];
        }

        foreach (var group in periods.GroupBy(f => f.Start!.Value))
        {
            XbrlFact? previous = null;
            foreach (var fact in group.OrderBy(f => f.End))
            {
                if (previous is not null && IsQuarter(previous.End, fact.End) && !quarters.ContainsKey(fact.End))
                {
                    quarters[fact.End] = new PeriodValue(fact.End, fact.Value - previous.Value, true);
                }

                previous = fact;
            }
        }

        return [.. quarters.Values];
    }

    /// <summary>Stany na dzień: dla każdej daty najnowsze zgłoszenie.</summary>
    public static IReadOnlyList<PeriodValue> Instants(IReadOnlyList<XbrlFact> facts) =>
    [
        .. facts.GroupBy(f => f.End)
            .Select(g => g.MaxBy(f => f.Filed)!)
            .OrderBy(f => f.End)
            .Select(f => new PeriodValue(f.End, f.Value, false)),
    ];

    private static bool IsQuarter(DateOnly start, DateOnly end)
    {
        var days = end.DayNumber - start.DayNumber;
        return days is >= MinQuarterDays and <= MaxQuarterDays;
    }
}
