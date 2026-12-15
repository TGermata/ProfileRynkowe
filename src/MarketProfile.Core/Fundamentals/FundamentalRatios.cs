namespace MarketProfile.Core.Fundamentals;

/// <summary>Sposób wyświetlania wskaźnika.</summary>
public enum RatioFormat
{
    /// <summary>Ułamek pokazywany w procentach (0.25 → 25%).</summary>
    Percent,

    /// <summary>Krotność (np. 2.5x).</summary>
    Multiple,

    /// <summary>Liczba dni.</summary>
    Days,
}

/// <summary>Wskaźnik finansowy: nazwa, format, wzór (do podpowiedzi) i wyliczenie na koniec kwartału.</summary>
public sealed record RatioDefinition(string Name, RatioFormat Format, string Formula, Func<RatioContext, double?> Compute);

/// <summary>Dane do wyliczenia wskaźnika: serie spółki, koniec kwartału i cena w tym dniu (null – brak notowań).</summary>
public sealed record RatioContext(CompanySeries Series, DateOnly End, double? Price)
{
    public double? Ttm(FundamentalMetric metric) => FundamentalAnalysis.Ttm(Series, metric, End);

    public double? At(FundamentalMetric metric) => FundamentalAnalysis.InstantAt(Series, metric, End);

    public double Debt => FundamentalAnalysis.DebtAt(Series, End);

    public double Cash => At(FundamentalMetric.Cash) ?? 0;

    /// <summary>EBITDA TTM = zysk operacyjny + amortyzacja.</summary>
    public double? Ebitda => Ttm(FundamentalMetric.OperatingIncome) is { } op && Ttm(FundamentalMetric.DepreciationAmortization) is { } da
        ? op + da
        : null;

    /// <summary>FCF TTM = przepływy operacyjne − nakłady inwestycyjne (brak danych o nakładach = 0).</summary>
    public double? FreeCashFlow => Ttm(FundamentalMetric.OperatingCashFlow) is { } cfo ? cfo - (Ttm(FundamentalMetric.Capex) ?? 0) : null;

    public double? MarketCap => Price * FundamentalAnalysis.SharesAt(Series, End);
}

/// <summary>
/// Wskaźniki rentowności, zadłużenia, efektywności i zwrotu dla akcjonariuszy – przepływy jako TTM (4 kwartały),
/// stany bilansowe na koniec kwartału. Null – brak danych albo mianownik ≤ 0.
/// </summary>
public static class FundamentalRatios
{
    /// <summary>Stopa podatku do NOPAT, gdy nie da się jej wyliczyć (federalna stawka CIT w USA).</summary>
    public const double DefaultTaxRate = 0.21;

    public static IReadOnlyList<RatioDefinition> All { get; } =
    [
        new("Marża brutto (TTM)", RatioFormat.Percent, "zysk brutto TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.GrossProfit), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża operacyjna (TTM)", RatioFormat.Percent, "zysk operacyjny TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża netto (TTM)", RatioFormat.Percent, "zysk netto TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża FCF (TTM)", RatioFormat.Percent, "(przepływy operacyjne − nakłady inwestycyjne) TTM / przychody TTM",
            c => Ratio(c.FreeCashFlow, c.Ttm(FundamentalMetric.Revenue))),
        new("ROE", RatioFormat.Percent, "zysk netto TTM / kapitał własny",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.At(FundamentalMetric.Equity))),
        new("ROA", RatioFormat.Percent, "zysk netto TTM / aktywa",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.At(FundamentalMetric.Assets))),
        new("ROIC", RatioFormat.Percent, "zysk operacyjny TTM × (1 − stopa podatku) / (kapitał własny + dług − gotówka)",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome) * (1 - TaxRate(c)), c.At(FundamentalMetric.Equity) + c.Debt - c.Cash)),
        new("Dług netto / EBITDA", RatioFormat.Multiple, "(dług − gotówka) / EBITDA TTM; ujemny = więcej gotówki niż długu",
            c => Ratio(c.Debt - c.Cash, c.Ebitda)),
        new("Dług / kapitał", RatioFormat.Multiple, "dług / kapitał własny",
            c => Ratio(c.Debt, c.At(FundamentalMetric.Equity))),
        new("Płynność bieżąca", RatioFormat.Multiple, "aktywa obrotowe / zobowiązania krótkoterminowe",
            c => Ratio(c.At(FundamentalMetric.AssetsCurrent), c.At(FundamentalMetric.LiabilitiesCurrent))),
        new("Pokrycie odsetek", RatioFormat.Multiple, "zysk operacyjny TTM / koszty odsetek TTM",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome), c.Ttm(FundamentalMetric.InterestExpense))),
        new("R&D / przychody", RatioFormat.Percent, "koszty badań i rozwoju TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.ResearchAndDevelopment), c.Ttm(FundamentalMetric.Revenue))),
        new("SG&A / przychody", RatioFormat.Percent, "koszty sprzedaży i ogólnego zarządu TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.SellingGeneralAdministrative), c.Ttm(FundamentalMetric.Revenue))),
        new("Wynagrodzenia w akcjach / przychody", RatioFormat.Percent, "koszt wynagrodzeń w akcjach (SBC) TTM / przychody TTM",
            c => Ratio(c.Ttm(FundamentalMetric.ShareBasedCompensation), c.Ttm(FundamentalMetric.Revenue))),
        new("Rotacja należności (DSO)", RatioFormat.Days, "należności / przychody TTM × 365",
            c => Ratio(c.At(FundamentalMetric.Receivables), c.Ttm(FundamentalMetric.Revenue)) * 365),
        new("Rotacja zapasów", RatioFormat.Days, "zapasy / koszt sprzedanych produktów TTM × 365",
            c => Ratio(c.At(FundamentalMetric.Inventory), c.Ttm(FundamentalMetric.CostOfRevenue)) * 365),
        new("Zmiana liczby akcji r/r", RatioFormat.Percent, "liczba akcji / liczba akcji rok wcześniej − 1; dodatnia = rozwodnienie",
            c => FundamentalAnalysis.Growth(FundamentalAnalysis.SharesAt(c.Series, c.End),
                FundamentalAnalysis.SharesAt(c.Series, c.End.AddDays(-365)))),
        new("Stopa FCF", RatioFormat.Percent, "FCF TTM / kapitalizacja (cena z IB)",
            c => Ratio(c.FreeCashFlow, c.MarketCap)),
        new("Zwrot dla akcjonariuszy", RatioFormat.Percent, "(skup akcji + wypłacone dywidendy) TTM / kapitalizacja (cena z IB)",
            c => c.Ttm(FundamentalMetric.Buybacks) is null && c.Ttm(FundamentalMetric.DividendsPaid) is null
                ? null
                : Ratio((c.Ttm(FundamentalMetric.Buybacks) ?? 0) + (c.Ttm(FundamentalMetric.DividendsPaid) ?? 0), c.MarketCap)),
    ];

    /// <summary>Wszystkie wskaźniki na koniec kwartału.</summary>
    public static IReadOnlyList<double?> Compute(CompanySeries series, DateOnly end, double? price)
    {
        var context = new RatioContext(series, end, price);
        return [.. All.Select(r => r.Compute(context))];
    }

    /// <summary>Stopa podatku z TTM (podatek / zysk przed opodatkowaniem), obcięta do 0–35%; inaczej 21%.</summary>
    public static double TaxRate(RatioContext c) =>
        c.Ttm(FundamentalMetric.IncomeTax) is { } tax && c.Ttm(FundamentalMetric.PretaxIncome) is > 0 and var pretax
            ? Math.Clamp(tax / pretax, 0, 0.35)
            : DefaultTaxRate;

    private static double? Ratio(double? numerator, double? denominator) =>
        numerator is { } n && denominator is > 0 and var d ? n / d : null;
}
