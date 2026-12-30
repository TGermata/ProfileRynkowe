using System.Windows;
using System.Windows.Media;
using MarketProfile.Core;

namespace MarketProfile.App.Controls;

/// <summary>
/// Warstwy rysowane nad profilami (osobne <see cref="DrawingVisual"/>), żeby częste zmiany nie przerysowywały całego
/// wykresu z literami:
///  1. linie – linie cenowe, poziomy alarmowe, średnie, ostatnia cena i ich etykiety na osi
///     (miganie alarmów i średnich, przeciąganie linii, zmiana listy linii),
///  2. handel – pozycja i zlecenia wirtualnego konta (wynik zmienia się co tick, przeciąganie poziomów),
///  3. HUD – zegar okresu TPO i wskaźnik tempa (zmieniają się kilka razy na sekundę),
///  4. kursor z liniami (ruch myszy).
/// Główna warstwa (OnRender) rysuje tylko tło, profile, wydarzenia i podziałkę osi; po każdym jej przerysowaniu
/// warstwy są odświeżane, bo zależą od położenia i powiększenia wykresu.
/// </summary>
public sealed partial class ProfileChartControl
{
    private readonly OverlayVisual _linesLayer = new();
    private readonly OverlayVisual _hudLayer = new();
    private readonly OverlayVisual _crosshairLayer = new();

    /// <summary>Najnowszy profil z ostatniego przerysowania (ostatnia cena) – null, gdy brak danych.</summary>
    private ProfileSnapshot? _latest;

    private void AddLayers()
    {
        AddVisualChild(_linesLayer);
        AddVisualChild(_tradingLayer);
        AddVisualChild(_hudLayer);
        AddVisualChild(_crosshairLayer);
    }

    protected override int VisualChildrenCount => 4;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _linesLayer,
        1 => _tradingLayer,
        2 => _hudLayer,
        3 => _crosshairLayer,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    private static void OnLinesLayerPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ProfileChartControl)d).UpdateLinesLayer();

    private static void OnHudPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ProfileChartControl)d).UpdateHud();

    /// <summary>Odświeża wszystkie warstwy nad profilami (po przerysowaniu głównej warstwy).</summary>
    private void UpdateOverlayLayers()
    {
        UpdateHud(); // przed liniami – opisy linii omijają zegar i wskaźnik tempa
        UpdateLinesLayer();
        UpdateTradingLayer(); // po liniach – etykiety omijają ich opisy
        UpdateCrosshair(); // etykiety kursora (cena, słupek) na nowo
    }

    /// <summary>Przerysowuje linie cenowe, średnie i ostatnią cenę – bez przerysowania profili.</summary>
    private void UpdateLinesLayer()
    {
        using var dc = _linesLayer.RenderOpen();
        if (!_hasData || _latest is not { } latest || ActualWidth <= AxisWidth)
        {
            return;
        }

        var chartRight = ActualWidth - AxisWidth;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, chartRight, ActualHeight)));
        var averageLabels = DrawAverageLines(dc, chartRight);
        DrawPriceLines(dc, chartRight);
        DrawAverageLabels(dc, averageLabels, chartRight);
        DrawVixRange(dc, chartRight);
        DrawTradeMarkers(dc);
        dc.Pop();

        DrawAxisMarkers(dc, chartRight, latest);
    }

    /// <summary>Przerysowuje zegar okresu TPO i wskaźnik tempa.</summary>
    private void UpdateHud()
    {
        using var dc = _hudLayer.RenderOpen();
        if (!_hasData || ActualWidth <= AxisWidth)
        {
            return;
        }

        var chartRight = ActualWidth - AxisWidth;
        _timerRect = DrawPeriodTimer(dc, chartRight);
        DrawTempoGauge(dc, chartRight, _timerRect);
    }
}
