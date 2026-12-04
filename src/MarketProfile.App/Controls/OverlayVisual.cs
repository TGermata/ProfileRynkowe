using System.Windows.Media;

namespace MarketProfile.App.Controls;

/// <summary>
/// Warstwa rysowana nad wykresem (krzyż kursora, linie, zegar), która nie bierze udziału w trafieniach myszy:
/// mysz zawsze trafia samą kontrolkę – przerysowanie warstwy pod kursorem nie zmienia wyniku trafienia (bez migania).
/// </summary>
internal sealed class OverlayVisual : DrawingVisual
{
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
}
