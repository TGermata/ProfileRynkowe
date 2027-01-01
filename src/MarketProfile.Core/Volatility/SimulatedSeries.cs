namespace MarketProfile.Core.Volatility;

/// <summary>Serie zakładki „Analizy” w symulacji: tylko punkty znane w jej chwili.</summary>
public static class SimulatedSeries
{
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMinutes(15); // VIX kończy liczenie o 16:15

    /// <param name="points">Zamknięcia w interwale <paramref name="interval"/> (dzienne: 00:00 UTC dnia sesji).</param>
    /// <param name="halfHours">Zamknięcia 30 min – z nich bieżąca wartość trwającego dnia; puste, gdy indeks ich nie ma.</param>
    public static IReadOnlyList<SeriesPoint> Until(IReadOnlyList<SeriesPoint> points, IReadOnlyList<SeriesPoint> halfHours, BarInterval interval,
        Instrument instrument, DateTimeOffset now)
    {
        bool IsClosed(SeriesPoint p) => p.Time.AddMinutes(30) <= now;
        if (interval.IsIntraday())
        {
            return [.. points.Where(IsClosed)];
        }

        var open = SimulatedBars.Midnight(SimulatedBars.OpenDate(instrument, now - CloseDelay, cashOnly: true));
        var result = points.Where(p => p.Time < open).ToList();
        var today = DateOnly.FromDateTime(open.UtcDateTime);
        var last = halfHours.Where(p => CashSession.DateOf(instrument, p.Time) == today && IsClosed(p)).Select(p => (SeriesPoint?)p).LastOrDefault();
        if (last is { } current)
        {
            result.Add(new SeriesPoint(open, current.Value));
        }

        return result;
    }
}
