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

/// <summary>Wskaźnik finansowy: nazwa, symbol do formuł wykresu (np. ROE), format, wzór, krótki opis (oba do podpowiedzi) i wyliczenie na koniec kwartału.</summary>
public sealed record RatioDefinition(string Name, string Symbol, RatioFormat Format, string Formula, string Description, Func<RatioContext, double?> Compute);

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
        new("Marża brutto (TTM)", "MARZA_BRUTTO", RatioFormat.Percent, "zysk brutto TTM / przychody TTM",
            "Ile z każdego dolara sprzedaży zostaje po bezpośrednich kosztach wytworzenia. Wysoka i stabilna marża świadczy o sile cenowej i przewadze konkurencyjnej.",
            c => Ratio(c.Ttm(FundamentalMetric.GrossProfit), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża operacyjna (TTM)", "MARZA_OPER", RatioFormat.Percent, "zysk operacyjny TTM / przychody TTM",
            "Ile ze sprzedaży zostaje po wszystkich kosztach działalności (produkcja, sprzedaż, zarząd, R&D). Pokazuje rentowność samego biznesu, przed odsetkami i podatkiem.",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża netto (TTM)", "MARZA_NETTO", RatioFormat.Percent, "zysk netto TTM / przychody TTM",
            "Jaka część przychodów staje się zyskiem dla akcjonariuszy po wszystkich kosztach, odsetkach i podatku. Bywa zaburzana przez zdarzenia jednorazowe.",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.Ttm(FundamentalMetric.Revenue))),
        new("Marża FCF (TTM)", "MARZA_FCF", RatioFormat.Percent, "(przepływy operacyjne − nakłady inwestycyjne) TTM / przychody TTM",
            "Jaka część przychodów zamienia się w wolną gotówkę po inwestycjach. Trudniej ją „upiększyć” księgowo niż zysk; wyraźnie niższa od marży netto może oznaczać słabą jakość zysku.",
            c => Ratio(c.FreeCashFlow, c.Ttm(FundamentalMetric.Revenue))),
        new("ROE", "ROE", RatioFormat.Percent, "zysk netto TTM / kapitał własny",
            "Zwrot z kapitału własnego – ile zysku spółka wypracowuje na każdego dolara kapitału akcjonariuszy. Powyżej ~15% dobrze, ale wysoki ROE może też wynikać z dużego długu lub skupu akcji.",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.At(FundamentalMetric.Equity))),
        new("ROA", "ROA", RatioFormat.Percent, "zysk netto TTM / aktywa",
            "Zwrot z aktywów – jak efektywnie spółka zarabia na całym majątku. Przydatny do porównań w branżach kapitałochłonnych (banki, przemysł, handel).",
            c => Ratio(c.Ttm(FundamentalMetric.NetIncome), c.At(FundamentalMetric.Assets))),
        new("ROIC", "ROIC", RatioFormat.Percent, "zysk operacyjny TTM × (1 − stopa podatku) / (kapitał własny + dług − gotówka)",
            "Zwrot z całego zainwestowanego kapitału (właścicieli i wierzycieli) po podatku. Trwale powyżej kosztu kapitału (~8–10%) oznacza, że spółka tworzy wartość, rosnąc.",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome) * (1 - TaxRate(c)), c.At(FundamentalMetric.Equity) + c.Debt - c.Cash)),
        new("Dług netto / EBITDA", "DLUG_NETTO_EBITDA", RatioFormat.Multiple, "(dług − gotówka) / EBITDA TTM; ujemny = więcej gotówki niż długu",
            "W ile lat spółka spłaciłaby dług netto z zysku operacyjnego przed amortyzacją. Poniżej 1–2x bezpiecznie, powyżej 3–4x wysokie zadłużenie; ujemny – gotówka przewyższa dług.",
            c => Ratio(c.Debt - c.Cash, c.Ebitda)),
        new("Dług / kapitał", "DLUG_KAPITAL", RatioFormat.Multiple, "dług / kapitał własny",
            "Na ile spółka finansuje się długiem względem kapitału właścicieli. Wysoka wartość zwiększa ryzyko i wahania zysku; zależy mocno od branży.",
            c => Ratio(c.Debt, c.At(FundamentalMetric.Equity))),
        new("Płynność bieżąca", "PLYNNOSC", RatioFormat.Multiple, "aktywa obrotowe / zobowiązania krótkoterminowe",
            "Czy majątek obrotowy (gotówka, należności, zapasy) pokrywa zobowiązania płatne w ciągu roku. Poniżej 1x może sygnalizować napięcia płynnościowe, 1,5–2x zwykle komfortowo.",
            c => Ratio(c.At(FundamentalMetric.AssetsCurrent), c.At(FundamentalMetric.LiabilitiesCurrent))),
        new("Pokrycie odsetek", "POKRYCIE_ODSETEK", RatioFormat.Multiple, "zysk operacyjny TTM / koszty odsetek TTM",
            "Ile razy zysk operacyjny pokrywa koszty odsetek. Poniżej ~3x obsługa długu może być problemem, zwłaszcza przy spadku wyników lub wzroście stóp.",
            c => Ratio(c.Ttm(FundamentalMetric.OperatingIncome), c.Ttm(FundamentalMetric.InterestExpense))),
        new("R&D / przychody", "RD", RatioFormat.Percent, "koszty badań i rozwoju TTM / przychody TTM",
            "Jaką część sprzedaży spółka przeznacza na badania i rozwój – miara inwestowania w przyszłe produkty. Wysoka w technologii i farmacji; spadek bywa sygnałem cięcia kosztów.",
            c => Ratio(c.Ttm(FundamentalMetric.ResearchAndDevelopment), c.Ttm(FundamentalMetric.Revenue))),
        new("SG&A / przychody", "SGA", RatioFormat.Percent, "koszty sprzedaży i ogólnego zarządu TTM / przychody TTM",
            "Udział kosztów sprzedaży, marketingu i ogólnego zarządu w przychodach. Spadek przy rosnącej sprzedaży oznacza efekt skali (dźwignię operacyjną).",
            c => Ratio(c.Ttm(FundamentalMetric.SellingGeneralAdministrative), c.Ttm(FundamentalMetric.Revenue))),
        new("Wynagrodzenia w akcjach / przychody", "SBC", RatioFormat.Percent, "koszt wynagrodzeń w akcjach (SBC) TTM / przychody TTM",
            "Koszt płacenia pracownikom akcjami i opcjami (SBC) względem sprzedaży. To realny koszt rozwadniający akcjonariuszy, choć nie wymaga gotówki – wysoki zawyża FCF.",
            c => Ratio(c.Ttm(FundamentalMetric.ShareBasedCompensation), c.Ttm(FundamentalMetric.Revenue))),
        new("Rotacja należności (DSO)", "DSO", RatioFormat.Days, "należności / przychody TTM × 365",
            "Średnia liczba dni, po których klienci płacą za sprzedaż. Wzrost może oznaczać luźniejsze warunki kredytu kupieckiego lub kłopoty ze ściąganiem należności.",
            c => Ratio(c.At(FundamentalMetric.Receivables), c.Ttm(FundamentalMetric.Revenue)) * 365),
        new("Rotacja zapasów", "DNI_ZAPASOW", RatioFormat.Days, "zapasy / koszt sprzedanych produktów TTM × 365",
            "Ile dni zapasy leżą w magazynie, zanim zostaną sprzedane. Wzrost bywa sygnałem słabnącego popytu lub ryzyka odpisów.",
            c => Ratio(c.At(FundamentalMetric.Inventory), c.Ttm(FundamentalMetric.CostOfRevenue)) * 365),
        new("Zmiana liczby akcji r/r", "ZMIANA_AKCJI", RatioFormat.Percent, "liczba akcji / liczba akcji rok wcześniej − 1; dodatnia = rozwodnienie",
            "O ile zmieniła się liczba akcji w ciągu roku. Dodatnia – rozwodnienie (emisje, SBC), ujemna – skup akcji zwiększa udział każdego akcjonariusza w zysku.",
            c => FundamentalAnalysis.Growth(FundamentalAnalysis.SharesAt(c.Series, c.End),
                FundamentalAnalysis.SharesAt(c.Series, c.End.AddDays(-365)))),
        new("Stopa FCF", "STOPA_FCF", RatioFormat.Percent, "FCF TTM / kapitalizacja (cena z IB)",
            "Wolna gotówka z ostatnich 4 kwartałów względem wartości rynkowej spółki – odwrotność ceny do FCF. Im wyższa, tym taniej rynek wycenia generowaną gotówkę.",
            c => Ratio(c.FreeCashFlow, c.MarketCap)),
        new("Zwrot dla akcjonariuszy", "ZWROT_AKCJONARIUSZY", RatioFormat.Percent, "(skup akcji + wypłacone dywidendy) TTM / kapitalizacja (cena z IB)",
            "Ile spółka oddaje akcjonariuszom (skup akcji + dywidendy) w relacji do kapitalizacji. Łączna „stopa zwrotu gotówki” – porównuj ze stopą FCF, czy jest finansowana z wyników.",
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
