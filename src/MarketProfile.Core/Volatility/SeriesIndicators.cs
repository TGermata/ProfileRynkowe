namespace MarketProfile.Core.Volatility;

/// <summary>Rodzaj wskaźnika podwykresu zakładki „Analizy”.</summary>
public enum IndicatorKind
{
    /// <summary>Sama seria albo formuła (np. VIX/VIX3M, spread VIX3M-VIX).</summary>
    Formula,
    Sma,
    Ema,

    /// <summary>(x − SMA) / σ z N okresów.</summary>
    ZScore,

    /// <summary>% z N ostatnich wartości nie większych niż bieżąca.</summary>
    Percentile,
    Rsi,

    /// <summary>Zmiana % z N okresów.</summary>
    Roc,
}

/// <summary>
/// Wskaźniki na seriach (punkty w kolejności czasu): średnie, odchylenie, percentyl, RSI i ROC.
/// Punkty bez pełnego okresu są pomijane (wynik zaczyna się od pierwszego punktu z kompletem danych).
/// </summary>
public static class SeriesIndicators
{
    /// <summary>Czy rodzaj ma okres (N).</summary>
    public static bool HasPeriod(IndicatorKind kind) => kind != IndicatorKind.Formula;

    /// <summary>Krótka nazwa wskaźnika, np. „RSI(14) VIX”.</summary>
    public static string Label(IndicatorKind kind, string expression, int period) => kind switch
    {
        IndicatorKind.Formula => expression,
        IndicatorKind.Sma => $"SMA({period}) {expression}",
        IndicatorKind.Ema => $"EMA({period}) {expression}",
        IndicatorKind.ZScore => $"Z({period}) {expression}",
        IndicatorKind.Percentile => $"Pctl({period}) {expression}",
        IndicatorKind.Rsi => $"RSI({period}) {expression}",
        _ => $"ROC({period}) {expression}",
    };

    /// <summary>Domyślne poziomy odniesienia rodzaju (np. RSI 30 i 70).</summary>
    public static IReadOnlyList<double> DefaultLevels(IndicatorKind kind) => kind switch
    {
        IndicatorKind.Rsi => [30, 70],
        IndicatorKind.ZScore => [-2, 0, 2],
        IndicatorKind.Percentile => [10, 90],
        IndicatorKind.Roc => [0],
        _ => [],
    };

    /// <summary>Wylicza wskaźnik; <see cref="IndicatorKind.Formula"/> zwraca serię bez zmian.</summary>
    public static IReadOnlyList<SeriesPoint> Compute(IndicatorKind kind, IReadOnlyList<SeriesPoint> points, int period) => kind switch
    {
        IndicatorKind.Formula => points,
        IndicatorKind.Sma => Sma(points, period),
        IndicatorKind.Ema => Ema(points, period),
        IndicatorKind.ZScore => ZScore(points, period),
        IndicatorKind.Percentile => Percentile(points, period),
        IndicatorKind.Rsi => Rsi(points, period),
        _ => Roc(points, period),
    };

    public static IReadOnlyList<SeriesPoint> Sma(IReadOnlyList<SeriesPoint> points, int period)
    {
        if (period < 1 || points.Count < period)
        {
            return [];
        }

        var result = new List<SeriesPoint>(points.Count - period + 1);
        var sum = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            sum += points[i].Value;
            if (i >= period)
            {
                sum -= points[i - period].Value;
            }

            if (i >= period - 1)
            {
                result.Add(points[i] with { Value = sum / period });
            }
        }

        return result;
    }

    /// <summary>EMA z wartością startową = SMA pierwszych N punktów.</summary>
    public static IReadOnlyList<SeriesPoint> Ema(IReadOnlyList<SeriesPoint> points, int period)
    {
        if (period < 1 || points.Count < period)
        {
            return [];
        }

        var k = 2.0 / (period + 1);
        var ema = points.Take(period).Average(p => p.Value);
        var result = new List<SeriesPoint>(points.Count - period + 1) { points[period - 1] with { Value = ema } };
        for (var i = period; i < points.Count; i++)
        {
            ema += (points[i].Value - ema) * k;
            result.Add(points[i] with { Value = ema });
        }

        return result;
    }

    /// <summary>(x − SMA) / σ (odchylenie populacyjne) z N okresów; σ = 0 – punkt pominięty.</summary>
    public static IReadOnlyList<SeriesPoint> ZScore(IReadOnlyList<SeriesPoint> points, int period)
    {
        var result = new List<SeriesPoint>();
        if (period < 2)
        {
            return result;
        }

        for (var i = period - 1; i < points.Count; i++)
        {
            double sum = 0, sumSq = 0;
            for (var j = i - period + 1; j <= i; j++)
            {
                sum += points[j].Value;
                sumSq += points[j].Value * points[j].Value;
            }

            var mean = sum / period;
            var sd = Math.Sqrt(Math.Max(0, sumSq / period - mean * mean));
            if (sd > 1e-12)
            {
                result.Add(points[i] with { Value = (points[i].Value - mean) / sd });
            }
        }

        return result;
    }

    /// <summary>Percentyl bieżącej wartości wśród N ostatnich (z bieżącą): % wartości ≤ bieżąca.</summary>
    public static IReadOnlyList<SeriesPoint> Percentile(IReadOnlyList<SeriesPoint> points, int period)
    {
        var result = new List<SeriesPoint>();
        if (period < 1)
        {
            return result;
        }

        for (var i = period - 1; i < points.Count; i++)
        {
            var current = points[i].Value;
            var below = 0;
            for (var j = i - period + 1; j <= i; j++)
            {
                if (points[j].Value <= current)
                {
                    below++;
                }
            }

            result.Add(points[i] with { Value = 100.0 * below / period });
        }

        return result;
    }

    /// <summary>RSI Wildera: średnie wzrostów i spadków wygładzane (n−1)/n; pierwsza wartość po N zmianach.</summary>
    public static IReadOnlyList<SeriesPoint> Rsi(IReadOnlyList<SeriesPoint> points, int period)
    {
        var result = new List<SeriesPoint>();
        if (period < 1 || points.Count <= period)
        {
            return result;
        }

        double gain = 0, loss = 0;
        for (var i = 1; i <= period; i++)
        {
            var change = points[i].Value - points[i - 1].Value;
            gain += Math.Max(change, 0);
            loss += Math.Max(-change, 0);
        }

        gain /= period;
        loss /= period;
        result.Add(points[period] with { Value = RsiValue(gain, loss) });
        for (var i = period + 1; i < points.Count; i++)
        {
            var change = points[i].Value - points[i - 1].Value;
            gain = (gain * (period - 1) + Math.Max(change, 0)) / period;
            loss = (loss * (period - 1) + Math.Max(-change, 0)) / period;
            result.Add(points[i] with { Value = RsiValue(gain, loss) });
        }

        return result;
    }

    private static double RsiValue(double gain, double loss) =>
        loss == 0 ? (gain == 0 ? 50 : 100) : 100 - 100 / (1 + gain / loss);

    /// <summary>(x / x[−N] − 1) · 100; x[−N] = 0 – punkt pominięty.</summary>
    public static IReadOnlyList<SeriesPoint> Roc(IReadOnlyList<SeriesPoint> points, int period)
    {
        var result = new List<SeriesPoint>();
        if (period < 1)
        {
            return result;
        }

        for (var i = period; i < points.Count; i++)
        {
            var basis = points[i - period].Value;
            if (basis != 0)
            {
                result.Add(points[i] with { Value = (points[i].Value / basis - 1) * 100 });
            }
        }

        return result;
    }
}
