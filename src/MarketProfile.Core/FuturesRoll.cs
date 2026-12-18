using System.Globalization;
using MarketProfile.Core.Calendar;

namespace MarketProfile.Core;

/// <summary>Kontrakt terminowy z datą wygaśnięcia (np. ESH7, 2027-03-19).</summary>
public sealed record FuturesContract(string LocalSymbol, DateOnly Expiry);

/// <summary>Kontrakt aktywny od <see cref="From"/> do <see cref="To"/> (null = bez końca / bez początku).</summary>
public sealed record FuturesPeriod(FuturesContract Contract, DateTimeOffset? From, DateTimeOffset? To)
{
    public bool Contains(DateTimeOffset time) => (From is not { } f || time >= f) && (To is not { } t || time < t);
}

/// <summary>
/// Kontrakt ciągły z rolowaniem: na następny kontrakt przechodzimy N dni przed wygaśnięciem bieżącego (ES: 8 dni –
/// czwartek przed tygodniem wygaśnięcia, reguła CME). Nowy kontrakt obowiązuje od początku sesji handlowej dnia rolowania
/// (18:00 ET dnia poprzedniego), więc profil nocny i dzienny dnia rolowania są już z nowego kontraktu.
/// Ceny historii nie są korygowane – każdy odcinek ma ceny kontraktu, którym wtedy handlowano.
/// </summary>
public static class FuturesRoll
{
    /// <summary>Dzień rolowania: wygaśnięcie − <paramref name="days"/>; dzień bez sesji – poprzedni dzień sesji.</summary>
    public static DateOnly RollDate(DateOnly expiry, int days)
    {
        var roll = expiry.AddDays(-days);
        return UsMarketCalendar.IsClosed(roll) ? UsMarketCalendar.PreviousTradingDay(roll) : roll;
    }

    /// <summary>
    /// Chwila, od której obowiązuje następny kontrakt. Bez rolowania (0 dni) – koniec dnia wygaśnięcia (jak dotąd: kontrakt
    /// do dnia wygaśnięcia włącznie); z rolowaniem – 18:00 ET dnia przed dniem rolowania (początek jego sesji).
    /// </summary>
    public static DateTimeOffset SwitchTime(DateOnly expiry, int days) => days <= 0
        ? UsMarketCalendar.AtEastern(expiry.AddDays(1), 0, 0)
        : UsMarketCalendar.AtEastern(RollDate(expiry, days).AddDays(-1), 18, 0);

    /// <summary>Kontrakt bieżący w chwili <paramref name="now"/>: pierwszy, którego chwila rolowania jeszcze nie minęła.</summary>
    public static FuturesContract? Choose(IEnumerable<FuturesContract> contracts, DateTimeOffset now, int days) =>
        contracts.OrderBy(c => c.Expiry).FirstOrDefault(c => now < SwitchTime(c.Expiry, days));

    /// <summary>Odcinki czasu z kontraktem aktywnym w każdym z nich (najstarszy bez początku, najnowszy bez końca).</summary>
    public static IReadOnlyList<FuturesPeriod> Schedule(IEnumerable<FuturesContract> contracts, int days)
    {
        var sorted = contracts.DistinctBy(c => c.Expiry).OrderBy(c => c.Expiry).ToList();
        var periods = new List<FuturesPeriod>(sorted.Count);
        DateTimeOffset? from = null;
        for (var i = 0; i < sorted.Count; i++)
        {
            DateTimeOffset? to = i == sorted.Count - 1 ? null : SwitchTime(sorted[i].Expiry, days);
            periods.Add(new FuturesPeriod(sorted[i], from, to));
            from = to;
        }

        return periods;
    }

    /// <summary>Odcinek z kontraktem aktywnym w chwili <paramref name="time"/> (null – brak kontraktów).</summary>
    public static FuturesPeriod? PeriodAt(IReadOnlyList<FuturesPeriod> schedule, DateTimeOffset time) =>
        schedule.FirstOrDefault(p => p.Contains(time)) ?? (schedule.Count > 0 ? schedule[0] : null);

    /// <summary>Data wygaśnięcia z formatu IB „RRRRMMDD” (albo „RRRRMMDD GG:MM…”); null – nie da się odczytać.</summary>
    public static DateOnly? ParseExpiry(string? text) =>
        text is { Length: >= 8 } && DateOnly.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
}
