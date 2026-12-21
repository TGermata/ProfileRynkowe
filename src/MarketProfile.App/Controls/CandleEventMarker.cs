namespace MarketProfile.App.Controls;

/// <summary>Wydarzenie kalendarza na wykresie świecowym – pionowa linia przy świecy wydarzenia z opisem u góry.</summary>
/// <param name="Time">Chwila wydarzenia (całodniowe – północ ET).</param>
/// <param name="EtDate">Dzień wydarzenia w strefie ET.</param>
/// <param name="AllDay">Wydarzenie całodniowe (na świecach 30 min – pierwsza świeca dnia).</param>
/// <param name="Label">Opis, np. „CPI 08:30 ET” albo „SP500 92.31”.</param>
/// <param name="Importance">Waga 1–3 – gwiazdki; 4 – szczególnie ważne (★★★★, własny kolor).</param>
public sealed record CandleEventMarker(DateTimeOffset Time, DateOnly EtDate, bool AllDay, string Label, int Importance)
{
    /// <summary>Szczególnie ważne (★★★★).</summary>
    public bool IsSpecial => Importance >= 4;

    /// <summary>Opis z gwiazdkami, np. „★★☆ CPI 08:30 ET”.</summary>
    public string Text => new EventBand(default, Label, Importance: Importance).Text;
}
