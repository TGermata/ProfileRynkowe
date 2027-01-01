namespace MarketProfile.Core.Trading;

/// <summary>Punkt krzywej kapitału: kapitał po zamknięciu transakcji.</summary>
public sealed record EquityPoint(DateTimeOffset Time, decimal Equity, int TradeNumber);

/// <summary>
/// Wyniki zamkniętych transakcji. Pieniądze – po prowizji; punkty – na kontrakt, przed prowizją. Transakcja z wynikiem 0 nie jest ani zyskiem,
/// ani stratą, ale liczy się do skuteczności i średnich. Otwarte pozycje nie są wliczane.
/// </summary>
public sealed record TradingStatistics
{
    public static TradingStatistics Empty { get; } = new();

    public int Count { get; private init; }
    public int Wins { get; private init; }
    public int Losses { get; private init; }

    /// <summary>Udział zysków wśród wszystkich transakcji (0–1); null – brak transakcji.</summary>
    public decimal? WinRate { get; private init; }

    public decimal NetProfit { get; private init; }
    public decimal Commission { get; private init; }

    /// <summary>Średni zysk, średnia strata (ujemna) i wartość oczekiwana transakcji w walucie.</summary>
    public decimal? AverageWin { get; private init; }
    public decimal? AverageLoss { get; private init; }
    public decimal? Expectancy { get; private init; }

    /// <summary>To samo w punktach na kontrakt.</summary>
    public decimal? AverageWinPoints { get; private init; }
    public decimal? AverageLossPoints { get; private init; }
    public decimal? ExpectancyPoints { get; private init; }

    /// <summary>Suma zysków ÷ suma strat; null – nie ma strat.</summary>
    public decimal? ProfitFactor { get; private init; }

    /// <summary>Średni wynik w R (wynik ÷ ryzyko na pierwotnym SL) – tylko transakcje z SL; null – żadna go nie miała.</summary>
    public decimal? AverageR { get; private init; }
    public int CountWithRisk { get; private init; }

    /// <summary>Największy spadek kapitału od wcześniejszego szczytu (waluta, ≥ 0), liczony po zamkniętych transakcjach.</summary>
    public decimal MaxDrawdown { get; private init; }

    /// <summary>Wynik w R; null – wejście bez SL.</summary>
    public static decimal? ResultInR(ClosedTrade trade) => trade.InitialRisk > 0 ? trade.NetProfit / trade.InitialRisk : null;

    /// <summary>Punkty na kontrakt.</summary>
    public static decimal PointsPerContract(ClosedTrade trade) => trade.Quantity > 0 ? trade.Points / trade.Quantity : 0;

    public static TradingStatistics Of(IReadOnlyCollection<ClosedTrade> trades)
    {
        if (trades.Count == 0)
        {
            return Empty;
        }

        var wins = trades.Where(t => t.NetProfit > 0).ToList();
        var losses = trades.Where(t => t.NetProfit < 0).ToList();
        var withRisk = trades.Select(ResultInR).OfType<decimal>().ToList();

        decimal peak = 0, drawdown = 0;
        foreach (var point in EquityCurve(trades, 0))
        {
            peak = Math.Max(peak, point.Equity);
            drawdown = Math.Max(drawdown, peak - point.Equity);
        }

        return new TradingStatistics
        {
            Count = trades.Count,
            Wins = wins.Count,
            Losses = losses.Count,
            WinRate = (decimal)wins.Count / trades.Count,
            NetProfit = trades.Sum(t => t.NetProfit),
            Commission = trades.Sum(t => t.Commission),
            AverageWin = Average(wins, t => t.NetProfit),
            AverageLoss = Average(losses, t => t.NetProfit),
            Expectancy = Average(trades, t => t.NetProfit),
            AverageWinPoints = Average(wins, PointsPerContract),
            AverageLossPoints = Average(losses, PointsPerContract),
            ExpectancyPoints = Average(trades, PointsPerContract),
            ProfitFactor = losses.Count > 0 ? wins.Sum(t => t.NetProfit) / -losses.Sum(t => t.NetProfit) : null,
            AverageR = withRisk.Count > 0 ? withRisk.Average() : null,
            CountWithRisk = withRisk.Count,
            MaxDrawdown = drawdown,
        };
    }

    /// <summary>
    /// Kapitał po kolejnych zamknięciach (według czasu wyjścia). Transakcje zamknięte w tej samej chwili dają jeden punkt – ich kolejność
    /// nie istnieje, więc nie może tworzyć pozornych spadków.
    /// </summary>
    public static IReadOnlyList<EquityPoint> EquityCurve(IEnumerable<ClosedTrade> trades, decimal initialCapital)
    {
        var equity = initialCapital;
        var points = new List<EquityPoint>();
        foreach (var group in trades.GroupBy(t => t.ClosedAt).OrderBy(g => g.Key))
        {
            equity += group.Sum(t => t.NetProfit);
            points.Add(new EquityPoint(group.Key, equity, group.Max(t => t.Id)));
        }

        return points;
    }

    private static decimal? Average(IReadOnlyCollection<ClosedTrade> trades, Func<ClosedTrade, decimal> value) =>
        trades.Count > 0 ? trades.Average(value) : null;
}
