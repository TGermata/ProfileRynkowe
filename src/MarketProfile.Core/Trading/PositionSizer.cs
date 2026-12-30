namespace MarketProfile.Core.Trading;

/// <summary>Przeliczenia punktów na walutę i wielkość pozycji z ryzyka.</summary>
public static class PositionSizer
{
    /// <summary>Strata 1 kontraktu, gdy SL w odległości <paramref name="stopPoints"/> zadziała – z poślizgiem stopu i prowizją w obie strony.</summary>
    public static decimal LossPerContract(TradingRules rules, decimal stopPoints) =>
        (stopPoints + rules.Slippage) * rules.PointValue + 2 * rules.Commission;

    /// <summary>Największa liczba kontraktów, przy której strata na SL nie przekracza <paramref name="risk"/>; 0 = nie mieści się ani jeden.</summary>
    public static int Contracts(TradingRules rules, decimal risk, decimal stopPoints)
    {
        if (risk <= 0 || stopPoints <= 0)
        {
            return 0;
        }

        return (int)Math.Min(100_000m, Math.Floor(risk / LossPerContract(rules, stopPoints)));
    }

    /// <summary>
    /// Dzieli kontrakty według udziałów w procentach (razem 100). Zaokrąglana jest suma narastająco, więc części zawsze dają całość;
    /// przy małej liczbie kontraktów część może dostać 0.
    /// </summary>
    public static int[] Split(int quantity, IReadOnlyList<int> percents)
    {
        var parts = new int[percents.Count];
        var (share, given) = (0, 0);
        for (var i = 0; i < parts.Length; i++)
        {
            share += percents[i];
            var upTo = i == parts.Length - 1 ? quantity : (int)Math.Round(quantity * share / 100m, MidpointRounding.AwayFromZero);
            parts[i] = upTo - given;
            given = upTo;
        }

        return parts;
    }

    public static decimal ToMoney(TradingRules rules, decimal points, int quantity) => points * rules.PointValue * quantity;

    public static decimal ToPoints(TradingRules rules, decimal money, int quantity) =>
        quantity > 0 ? money / (rules.PointValue * quantity) : 0;
}
