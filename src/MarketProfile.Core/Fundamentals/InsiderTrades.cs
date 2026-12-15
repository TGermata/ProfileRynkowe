namespace MarketProfile.Core.Fundamentals;

/// <summary>
/// Transakcja insidera z formularza 4 (tabela akcji, bez instrumentów pochodnych): osoba, rola, data, kod transakcji,
/// liczba akcji, cena, nabycie (A) albo zbycie (D), stan po transakcji, plan 10b5-1 (transakcja z góry zaplanowana).
/// </summary>
public sealed record InsiderTrade(
    string Accession,
    int Seq,
    string Owner,
    string Relation,
    DateOnly Date,
    string Code,
    double Shares,
    double? Price,
    bool Acquired,
    double? OwnedAfter,
    bool Plan10b51)
{
    /// <summary>Wartość transakcji (akcje × cena); null przy braku ceny (np. przyznanie akcji).</summary>
    public double? Value => Price is > 0 ? Shares * Price : null;

    /// <summary>Kupno albo sprzedaż na rynku (kody P / S) – sygnał decyzji insidera, w odróżnieniu od przyznań i opcji.</summary>
    public bool IsOpenMarket => Code is "P" or "S";
}

/// <summary>Podsumowanie kupna (P) i sprzedaży (S) na rynku w okresie.</summary>
public sealed record InsiderSummary(int Months, int BuyCount, double BuyValue, int SellCount, double SellValue, int Buyers)
{
    public double Net => BuyValue - SellValue;
}

/// <summary>Transakcje insiderów na rynku z jednego dnia (suma): kupno, sprzedaż i część sprzedaży z planu 10b5-1.</summary>
public sealed record InsiderDay(DateOnly Date, int BuyCount, double BuyValue, int SellCount, double SellValue, double PlannedSellValue)
{
    /// <summary>Sprzedaż wyłącznie z planów 10b5-1 (zaplanowana z góry – słabszy sygnał).</summary>
    public bool OnlyPlannedSells => SellCount > 0 && PlannedSellValue >= SellValue;
}

public static class InsiderTrades
{
    /// <summary>Polska nazwa kodu transakcji z formularza 4.</summary>
    public static string CodeName(string code) => code switch
    {
        "P" => "kupno na rynku",
        "S" => "sprzedaż na rynku",
        "A" => "przyznanie (grant)",
        "M" => "wykonanie opcji",
        "F" => "akcje na podatek",
        "G" => "darowizna",
        "D" => "zbycie do spółki",
        "C" => "zamiana instrumentu",
        "X" => "wykonanie opcji (rynkowej)",
        "J" => "inna",
        _ => code,
    };

    /// <summary>
    /// Kupno i sprzedaż na rynku (P / S) zsumowane na dzień – znaczniki na wykresie ceny. Sprzedaż z planu 10b5-1
    /// liczona też osobno (<see cref="InsiderDay.PlannedSellValue"/> ⊆ <see cref="InsiderDay.SellValue"/>).
    /// </summary>
    public static IReadOnlyList<InsiderDay> Daily(IEnumerable<InsiderTrade> trades) =>
    [
        .. trades.Where(t => t.IsOpenMarket)
            .GroupBy(t => t.Date)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var buys = g.Where(t => t.Code == "P").ToList();
                var sells = g.Where(t => t.Code == "S").ToList();
                return new InsiderDay(g.Key,
                    buys.Count, buys.Sum(t => t.Value ?? 0),
                    sells.Count, sells.Sum(t => t.Value ?? 0),
                    sells.Where(t => t.Plan10b51).Sum(t => t.Value ?? 0));
            }),
    ];

    /// <summary>Kupno i sprzedaż na rynku w ostatnich <paramref name="months"/> miesiącach przed <paramref name="today"/>.</summary>
    public static InsiderSummary Summary(IEnumerable<InsiderTrade> trades, DateOnly today, int months)
    {
        var from = today.AddMonths(-months);
        var recent = trades.Where(t => t.Date > from && t.Date <= today && t.IsOpenMarket).ToList();
        var buys = recent.Where(t => t.Code == "P").ToList();
        var sells = recent.Where(t => t.Code == "S").ToList();
        return new InsiderSummary(months,
            buys.Count, buys.Sum(t => t.Value ?? 0),
            sells.Count, sells.Sum(t => t.Value ?? 0),
            buys.Select(t => t.Owner).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
