namespace MarketProfile.Core.Volatility;

/// <summary>
/// Oczekiwany ruch dzienny z VIX: VIX/16 ≈ 1σ zmiany dziennej w % (√252 ≈ 16), w punktach – cena × VIX/16 / 100.
/// </summary>
public static class ExpectedMove
{
    /// <summary>Dzielnik roczny → dzienny (√252 ≈ 15,87, w praktyce 16).</summary>
    public const decimal DailyDivisor = 16m;

    /// <summary>Oczekiwany ruch dzienny w % (np. VIX 22,4 → 1,4).</summary>
    public static decimal DailyPercent(decimal vix) => vix / DailyDivisor;

    /// <summary>Oczekiwany ruch dzienny w punktach ceny (np. 7264 przy VIX 22,4 → 101,696).</summary>
    public static decimal DailyPoints(decimal price, decimal vix) => price * DailyPercent(vix) / 100m;
}
