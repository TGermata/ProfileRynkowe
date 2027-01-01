namespace MarketProfile.Core;

/// <summary>
/// Dane szerszej perspektywy w symulacji: tylko to, co było znane w chwili symulacji. Zamknięte okresy zostają z bazy,
/// trwający dzień jest liczony z danych do tej chwili, a trwający tydzień i miesiąc – z zamkniętych dni i trwającego.
/// </summary>
public static class SimulatedBars
{
    private static readonly TimeOnly FuturesDayStart = new(18, 0); // CME: doba 18:00–17:00 czasu nowojorskiego

    /// <summary>Data pierwszego dnia, który w chwili <paramref name="now"/> jeszcze się nie zamknął.</summary>
    /// <param name="cashOnly">Świece tylko z sesji kasowej (indeksy i akcje mają tylko takie).</param>
    public static DateOnly OpenDate(Instrument instrument, DateTimeOffset now, bool cashOnly)
    {
        var (zone, rollover) = DayOf(instrument, cashOnly);
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var date = DateOnly.FromDateTime(local);
        if (rollover is { } time && TimeOnly.FromDateTime(local) >= time)
        {
            date = date.AddDays(1);
        }

        return date.DayOfWeek switch
        {
            DayOfWeek.Saturday => date.AddDays(2),
            DayOfWeek.Sunday => date.AddDays(1),
            _ => date,
        };
    }

    /// <summary>Początek danych świecy dziennej o tej dacie.</summary>
    public static DateTimeOffset DayStart(Instrument instrument, DateOnly date, bool cashOnly)
    {
        var (zone, rollover) = DayOf(instrument, cashOnly);
        var local = IsCash(instrument, cashOnly) ? date.ToDateTime(instrument.DayStart)
            : rollover is { } time ? date.AddDays(-1).ToDateTime(time)
            : date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>Świece znane w chwili, gdy trwa dzień <paramref name="openDate"/>.</summary>
    /// <param name="stored">Świece z bazy w interwale <paramref name="interval"/> (także późniejsze).</param>
    /// <param name="daily">Świece dzienne z bazy – z nich powstaje trwający tydzień / miesiąc.</param>
    /// <param name="today">Trwający dzień z danych do tej chwili; null – nie ma jeszcze żadnych.</param>
    public static IReadOnlyList<Bar> Until(IReadOnlyList<Bar> stored, IReadOnlyList<Bar> daily, BarInterval interval, DateOnly openDate, Bar? today)
    {
        var open = Midnight(openDate);
        var period = interval.PeriodStart(open);
        var result = stored.Where(b => b.Time < period).ToList();
        Bar? current = null;
        if (interval != BarInterval.Day)
        {
            foreach (var day in daily.Where(b => b.Time >= period && b.Time < open))
            {
                current = Join(current, day);
            }
        }

        if (today is { } running)
        {
            current = Join(current, running);
        }

        if (current is { } last)
        {
            result.Add(last with { Time = period });
        }

        return result;
    }

    /// <summary>Świece 30 min zamknięte do chwili <paramref name="now"/>.</summary>
    public static IReadOnlyList<Bar> ClosedHalfHours(IEnumerable<Bar> bars, DateTimeOffset now) =>
        [.. bars.Where(b => b.Time.AddMinutes(30) <= now)];

    /// <summary>Świeca obejmująca obie, podane w kolejności czasu.</summary>
    public static Bar Join(Bar? first, Bar next) => first is not { } bar ? next : bar with
    {
        High = Math.Max(bar.High, next.High),
        Low = Math.Min(bar.Low, next.Low),
        Close = next.Close,
        Volume = bar.Volume + next.Volume,
    };

    /// <summary>Data świecy dziennej jako czas: 00:00 UTC, jak w bazie.</summary>
    public static DateTimeOffset Midnight(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static bool IsCash(Instrument instrument, bool cashOnly) => cashOnly || instrument.Type != InstrumentType.Future;

    /// <summary>Strefa i godzina, o której zaczyna się następna data (null – o północy).</summary>
    private static (TimeZoneInfo Zone, TimeOnly? Rollover) DayOf(Instrument instrument, bool cashOnly)
    {
        var zone = instrument.TimeZone;
        return IsCash(instrument, cashOnly) ? (zone, instrument.DayEnd)
            : zone.BaseUtcOffset < TimeSpan.Zero ? (Instrument.TryFindTimeZone("America/New_York") ?? zone, FuturesDayStart)
            : (zone, null);
    }
}
