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
