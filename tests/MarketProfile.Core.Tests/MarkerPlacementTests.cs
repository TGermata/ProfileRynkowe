using MarketProfile.Core.Volatility;

namespace MarketProfile.Core.Tests;

/// <summary>Kropki na wykresach zakładki „Zmienność”: punkt w tej samej chwili albo tego samego dnia sesji (D ↔ 30 min).</summary>
public sealed class MarkerPlacementTests
{
    private static readonly TimeZoneInfo NewYork = Instrument.AnalysisIndices[0].Instrument.TimeZone;

    private static readonly DateTimeOffset[] Days =
    [
        new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero), new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
    ];

    // 30 min (UTC): 4.12 9:30 i 15:30 ET, 7.12 9:30 ET.
    private static readonly DateTimeOffset[] Halves =
    [
        new(2026, 12, 4, 14, 30, 0, TimeSpan.Zero), new(2026, 12, 4, 20, 30, 0, TimeSpan.Zero), new(2026, 12, 7, 14, 30, 0, TimeSpan.Zero),
    ];

    [Fact]
    public void TenSamInterwal_DokladnaChwila()
    {
        Assert.Equal(1, MarkerPlacement.Find(Days, _ => true, BarInterval.Day, Days[1], BarInterval.Day, NewYork));
        Assert.Null(MarkerPlacement.Find(Days, i => i != 1, BarInterval.Day, Days[1], BarInterval.Day, NewYork));
        Assert.Null(MarkerPlacement.Find(Days, _ => true, BarInterval.Day, Days[1].AddHours(1), BarInterval.Day, NewYork));
    }

    [Fact]
    public void KropkaDzienna_NaWykresie30Min_OstatniPunktDnia() =>
        Assert.Equal(1, MarkerPlacement.Find(Halves, _ => true, BarInterval.Minutes30, Days[1], BarInterval.Day, NewYork));

    [Fact]
    public void Kropka30Min_NaWykresieDziennym_PunktDnia()
    {
        Assert.Equal(1, MarkerPlacement.Find(Days, _ => true, BarInterval.Day, Halves[0], BarInterval.Minutes30, NewYork));
        Assert.Equal(2, MarkerPlacement.Find(Days, _ => true, BarInterval.Day, Halves[2], BarInterval.Minutes30, NewYork));
    }

    [Fact]
    public void LiniaPionowa_TaSamaChwilaAlboPoczatekDnia()
    {
        Assert.Equal(1, MarkerPlacement.FindTime(Days, BarInterval.Day, Days[1], BarInterval.Day, NewYork));
        Assert.Equal(0, MarkerPlacement.FindTime(Halves, BarInterval.Minutes30, Days[1], BarInterval.Day, NewYork)); // początek sesji
        Assert.Equal(2, MarkerPlacement.FindTime(Days, BarInterval.Day, Halves[2], BarInterval.Minutes30, NewYork));
        Assert.Null(MarkerPlacement.FindTime(Halves, BarInterval.Minutes30, Days[0], BarInterval.Day, NewYork));
    }

    [Fact]
    public void BrakPunktuDnia_BrakKropki()
    {
        Assert.Null(MarkerPlacement.Find(Halves, _ => true, BarInterval.Minutes30, Days[0], BarInterval.Day, NewYork));
        Assert.Null(MarkerPlacement.Find([], _ => true, BarInterval.Day, Days[0], BarInterval.Day, NewYork));
    }
}
