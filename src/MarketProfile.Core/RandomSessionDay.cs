namespace MarketProfile.Core;

/// <summary>Losowanie dnia symulacji z zakresu zapisanych danych.</summary>
public static class RandomSessionDay
{
    /// <summary>Tyle danych sprzed losowanego dnia zostaje jako historia; przy krótkim zakresie – jego ćwiartka.</summary>
    private static readonly TimeSpan History = TimeSpan.FromDays(7);

    /// <summary>
    /// Dni robocze, których sesja dzienna zaczyna się w zakresie danych, w losowej kolejności. Czy dany dzień ma dane (święta, przerwy
    /// w nagraniach), sprawdza wywołujący – po kolei, do pierwszego dobrego.
    /// </summary>
    /// <param name="except">Dzień, którego nie losować (bieżący).</param>
    public static IReadOnlyList<DateOnly> Candidates(Instrument instrument, DateTimeOffset from, DateTimeOffset to, DateOnly? except, Random random)
    {
        if (to <= from)
        {
            return [];
        }

        var quarter = (to - from) / 4;
        var earliest = from + (quarter < History ? quarter : History);
        var days = new List<DateOnly>();
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, instrument.TimeZone).DateTime);
        for (var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(earliest, instrument.TimeZone).DateTime); day <= last; day = day.AddDays(1))
        {
            var start = SimulatedBars.DayStart(instrument, day, cashOnly: true);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && day != except && start >= earliest && start < to)
            {
                days.Add(day);
            }
        }

        var shuffled = days.ToArray();
        random.Shuffle(shuffled);
        return shuffled;
    }
}
