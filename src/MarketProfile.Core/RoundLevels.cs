namespace MarketProfile.Core;

/// <summary>Równy poziom cenowy; <see cref="IsMajor"/> – główny (wielokrotność 10 kroków, np. 8000 przy kroku 100).</summary>
public readonly record struct RoundLevel(decimal Price, bool IsMajor);

/// <summary>Równe poziomy cenowe: wielokrotności kroku instrumentu (np. 100 punktów), co dziesiąty jest główny.</summary>
public static class RoundLevels
{
    /// <summary>Co który poziom jest główny.</summary>
    public const int MajorEvery = 10;

    /// <summary>Najmniejszy odstęp sąsiednich poziomów na ekranie (px) – gęściej byłyby tylko szumem.</summary>
    public const double MinSpacingPx = 24;

    /// <summary>Wszystkie równe poziomy od <paramref name="low"/> do <paramref name="high"/> (włącznie), od najniższego.</summary>
    public static IEnumerable<RoundLevel> Between(decimal low, decimal high, decimal step) =>
        step <= 0 ? [] : Enumerate(low, high, step, MajorEvery);

    /// <summary>
    /// Poziomy do narysowania, gdy zakres cen zajmuje <paramref name="heightPx"/> pikseli: wszystkie, przy oddaleniu tylko
    /// główne, a gdy i one są gęściej niż co <see cref="MinSpacingPx"/> – żadne.
    /// </summary>
    public static IEnumerable<RoundLevel> Visible(decimal low, decimal high, decimal step, double heightPx)
    {
        if (step <= 0 || high <= low || heightPx <= 0)
        {
            return [];
        }

        var spacing = heightPx * (double)(step / (high - low));
        if (spacing >= MinSpacingPx)
        {
            return Enumerate(low, high, step, MajorEvery);
        }

        return spacing * MajorEvery >= MinSpacingPx ? Enumerate(low, high, step * MajorEvery, 1) : [];
    }

    // Cena liczona z numeru poziomu (bez dodawania kroku do kroku).
    private static IEnumerable<RoundLevel> Enumerate(decimal low, decimal high, decimal step, int majorEvery)
    {
        var last = Math.Floor(high / step);
        for (var number = Math.Ceiling(low / step); number <= last; number++)
        {
            yield return new RoundLevel(number * step, number % majorEvery == 0);
        }
    }
}
