namespace MarketProfile.Core;

/// <summary>
/// Podział luki w danych na żywo na części uzupełniane z historii brokera, gdy transakcji (ticków) z luki jest za dużo,
/// żeby pobrać je wszystkie (limit stron historii ticków):
///  1) ticki od początku luki do <see cref="TicksBefore"/> (pełne minuty – ostatnia, niepełna minuta pobranych ticków
///     jest odcinana),
///  2) świece 1-min z <see cref="BarsFrom"/>–<see cref="BarsTo"/> (same pełne minuty w środku luki),
///  3) ticki od <see cref="TailFrom"/> do końca luki – początek minuty, w której wróciły dane na żywo (świeca tej minuty
///     liczyłaby podwójnie transakcje, które już przyszły na żywo).
/// Minuta, w której zaczęła się luka, nigdy nie idzie ze świecy (jej początek przyszedł już na żywo).
/// </summary>
public readonly record struct GapFillPlan(DateTimeOffset TicksBefore, DateTimeOffset BarsFrom, DateTimeOffset BarsTo,
    DateTimeOffset TailFrom)
{
    /// <summary>Czy są minuty do uzupełnienia świecami.</summary>
    public bool HasBars => BarsTo > BarsFrom;

    /// <param name="lastBefore">Czas ostatniej transakcji na żywo przed luką.</param>
    /// <param name="firstAfter">Czas pierwszej transakcji na żywo po luce (koniec luki, wyłącznie).</param>
    /// <param name="lastFetchedTick">Czas ostatniej pobranej transakcji z luki (null – nie pobrano żadnej).</param>
    public static GapFillPlan ForIncompleteTicks(DateTimeOffset lastBefore, DateTimeOffset firstAfter, DateTimeOffset? lastFetchedTick)
    {
        var firstWholeMinute = MinuteStart(lastBefore).AddMinutes(1);
        var lastMinute = MinuteStart(firstAfter);

        // Pobrane ticki obcinamy do początku minuty ostatniego z nich (ta minuta mogła zostać pobrana tylko w części).
        var cut = lastFetchedTick is { } t ? Max(firstWholeMinute, MinuteStart(t)) : firstWholeMinute;
        if (cut >= lastMinute)
        {
            // Luka mieści się w jednej-dwóch minutach – bez świec, dalej same ticki od miejsca, gdzie skończyło pobieranie.
            var tail = lastFetchedTick is { } last ? last.AddSeconds(1) : lastBefore.AddSeconds(1);
            return new GapFillPlan(DateTimeOffset.MaxValue, lastMinute, lastMinute, tail);
        }

        return new GapFillPlan(cut, cut, lastMinute, lastMinute);
    }

    /// <summary>Początek minuty (UTC) zawierającej <paramref name="time"/>.</summary>
    public static DateTimeOffset MinuteStart(DateTimeOffset time) =>
        new(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
