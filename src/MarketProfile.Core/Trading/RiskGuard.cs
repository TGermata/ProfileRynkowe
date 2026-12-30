namespace MarketProfile.Core.Trading;

/// <summary>Sprawdza limity ryzyka przed nowym wejściem – wspólne dla ręki, reguł i AI.</summary>
public static class RiskGuard
{
    /// <summary>Powód odrzucenia wejścia albo null, gdy wolno.</summary>
    /// <param name="order">Zlecenie wejścia.</param>
    /// <param name="state">Stan konta.</param>
    /// <param name="limits">Limity.</param>
    /// <param name="dayProfit">Wynik dnia razem z otwartymi pozycjami.</param>
    /// <param name="tradesToday">Transakcje rozpoczęte dziś.</param>
    public static string? Check(TradingOrder order, TradingState state, RiskLimits limits, decimal dayProfit, int tradesToday)
    {
        if (order.Role != OrderRole.Entry)
        {
            return null;
        }

        // Najgorszy przypadek: zrealizują się wszystkie oczekujące wejścia.
        var pending = state.Orders.Where(o => o.Role == OrderRole.Entry).ToList();
        if (limits.MaxPosition is { } max && state.Positions.Sum(p => p.Size) + pending.Sum(o => o.Quantity) + order.Quantity > max)
        {
            return $"Limit pozycji: najwyżej {max}";
        }

        if (limits.MaxDailyLoss is { } loss && dayProfit <= -loss)
        {
            return "Osiągnięto limit straty dziennej";
        }

        if (limits.MaxTradesPerDay is { } trades && tradesToday + pending.Count >= trades)
        {
            return $"Limit transakcji dziennie: {trades}";
        }

        return limits.RequireStopLoss && order.Bracket.StopLoss is null ? "Wymagany stop loss" : null;
    }
}
