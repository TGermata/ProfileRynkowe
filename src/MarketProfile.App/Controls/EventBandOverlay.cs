using System.Windows.Media;

namespace MarketProfile.App.Controls;

/// <summary>Wydarzenie kalendarza na wykresie TPO: czas (lokalny czas giełdy instrumentu – jak czasy profili) i opis.</summary>
/// <param name="Time">Czas wydarzenia w strefie giełdy instrumentu (ta sama, co SessionStart / PartStart profili).</param>
/// <param name="Label">Opis, np. „CPI 08:30 ET · za 12 min”.</param>
/// <param name="Blink">Wydarzenie tuż-tuż – pas miga (ustawienia: od ilu minut przed).</param>
/// <param name="Importance">Waga 1–3 – na pasku jako gwiazdki (pełne złote, puste szare).</param>
public sealed record EventBand(DateTime Time, string Label, bool Blink = false, int Importance = 0)
{
    /// <summary>Gwiazdki wagi do opisu tekstowego, np. „★★☆”.</summary>
    public string Stars => Importance <= 0 ? string.Empty : new string('★', Math.Min(3, Importance)) + new string('☆', 3 - Math.Min(3, Importance));

    /// <summary>Pełny opis z gwiazdkami, np. „★★☆ CPI 08:30 ET · za 12 min”.</summary>
    public string Text => Importance <= 0 ? Label : $"{Stars} {Label}";
}

/// <summary>
/// Wydarzenia kalendarza na wykresie TPO: zbliżające się – pas za najnowszym profilem (w widoku Split – w godzinie
/// wydarzenia), minione – bledszy pas w profilu, w którym wypadły. Pędzle zamrożone.
/// </summary>
public sealed record EventBandOverlay(
    IReadOnlyList<EventBand> Upcoming,
    IReadOnlyList<EventBand> Past,
    Brush UpcomingFill,
    Brush PastFill,
    Brush LabelBrush,
    double Width,
    TimeSpan TpoPeriod,
    Brush? BlinkFill = null,
    int BlinkIntervalMs = 500,
    bool SoundLooping = false)
{
    /// <summary>Czy któryś pas miga.</summary>
    public bool AnyBlink => Upcoming.Any(b => b.Blink);

    public static EventBandOverlay Empty { get; } = new([], [], Brushes.Transparent, Brushes.Transparent, Brushes.White, 0,
        TimeSpan.FromMinutes(30));

    /// <summary>Miejsce zarezerwowane po prawej stronie najnowszego profilu (px).</summary>
    public double ReservedRight => Upcoming.Count > 0 ? Width + 8 : 0;

    /// <summary>Czy dwie nakładki rysują to samo (żeby nie odświeżać wykresu bez potrzeby).</summary>
    public bool SameAs(EventBandOverlay other) =>
        Width == other.Width && TpoPeriod == other.TpoPeriod && BlinkIntervalMs == other.BlinkIntervalMs &&
        SoundLooping == other.SoundLooping &&
        BlinkFill?.ToString() == other.BlinkFill?.ToString() &&
        UpcomingFill.ToString() == other.UpcomingFill.ToString() && PastFill.ToString() == other.PastFill.ToString() &&
        Upcoming.SequenceEqual(other.Upcoming) && Past.SequenceEqual(other.Past);
}
