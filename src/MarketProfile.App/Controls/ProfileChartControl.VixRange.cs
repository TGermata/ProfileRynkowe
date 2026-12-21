using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.Controls;

/// <summary>
/// Pasek oczekiwanego ruchu dziennego VIX/16: pionowy, przezroczysty pasek o wysokości jednego ruchu
/// (cena × VIX/16 / 100 w punktach instrumentu) z opisem % i zakresu cen. Przeciągany myszą jak linijka (w pionie
/// i poziomie); 2× klik – powrót do bieżącej ceny. Wygląd i włączanie – Ustawienia → Profile → Linie i znaczniki.
/// </summary>
public sealed partial class ProfileChartControl
{
    public static readonly DependencyProperty VixRangeProperty = DependencyProperty.Register(
        nameof(VixRange), typeof(VixRangeStyle), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, OnLinesLayerPropertyChanged));

    public static readonly DependencyProperty VixValueProperty = DependencyProperty.Register(
        nameof(VixValue), typeof(decimal?), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, OnLinesLayerPropertyChanged));

    public static readonly DependencyProperty VixSourceTextProperty = DependencyProperty.Register(
        nameof(VixSourceText), typeof(string), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(string.Empty, OnLinesLayerPropertyChanged));

    public static readonly DependencyProperty VixRangePriceProperty = DependencyProperty.Register(
        nameof(VixRangePrice), typeof(decimal?), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, OnLinesLayerPropertyChanged));

    /// <summary>Wygląd i położenie poziome paska; null – pasek wyłączony.</summary>
    public VixRangeStyle? VixRange
    {
        get => (VixRangeStyle?)GetValue(VixRangeProperty);
        set => SetValue(VixRangeProperty, value);
    }

    /// <summary>Bieżąca wartość VIX (null – brak; pasek ukryty).</summary>
    public decimal? VixValue
    {
        get => (decimal?)GetValue(VixValueProperty);
        set => SetValue(VixValueProperty, value);
    }

    /// <summary>Skąd wartość VIX (np. „na żywo”, „zamkn. 05.12 22:00”) – w opisie paska.</summary>
    public string VixSourceText
    {
        get => (string)GetValue(VixSourceTextProperty);
        set => SetValue(VixSourceTextProperty, value);
    }

    /// <summary>Cena dolnego końca paska (null albo daleko od ceny – pasek wyśrodkowany na bieżącej cenie).</summary>
    public decimal? VixRangePrice
    {
        get => (decimal?)GetValue(VixRangePriceProperty);
        set => SetValue(VixRangePriceProperty, value);
    }

    /// <summary>Pasek przesunięty myszą: odległość od prawej krawędzi wykresu (px) i cena dolnego końca (null – na cenie).</summary>
    public event Action<double, decimal?>? VixRangeMoved;

    private const double VixRangeHitMargin = 3;

    private bool _vixDragging;
    private Point _vixDragStart;
    private double _vixDragOffsetX;
    private decimal _vixDragPrice;
    private double? _vixDraftOffsetX;   // w trakcie przeciągania
    private decimal? _vixDraftPrice;
    private Rect? _vixRangeRect;        // ostatnio narysowany pasek (trafienie myszą)

    /// <summary>Ruch w punktach, cena dolnego końca i odległość od prawej krawędzi – null, gdy paska nie rysujemy.</summary>
    private (decimal Move, decimal Bottom, double OffsetX)? VixRangeGeometry()
    {
        if (VixRange is not { Enabled: true } style || VixValue is not { } vix || vix <= 0 || _latest is not { } latest ||
            latest.LastPrice <= 0)
        {
            return null;
        }

        var move = ExpectedMove.DailyPoints(latest.LastPrice, vix);
        if (move <= 0)
        {
            return null;
        }

        var tick = latest.TickSize > 0 ? latest.TickSize : 0.01m;
        var centered = Math.Round((latest.LastPrice - move / 2) / tick) * tick;
        var bottom = _vixDraftPrice ?? VixRangePrice ?? centered;
        if (Math.Abs(bottom + move / 2 - latest.LastPrice) > move * 5)
        {
            bottom = centered; // zapamiętane położenie daleko od ceny (np. inny dzień) – na cenę
        }

        return (move, bottom, _vixDraftOffsetX ?? style.OffsetX);
    }

    /// <summary>Y dolnej krawędzi ceny (ceny w wierszach – <see cref="PriceToY"/> to środek wiersza).</summary>
    private double PriceEdgeY(decimal price) => PriceToY(price) + _rowPx / 2;

    private void DrawVixRange(DrawingContext dc, double chartRight)
    {
        _vixRangeRect = null;
        if (VixRange is not { } style || VixRangeGeometry() is not var (move, bottom, offsetX))
        {
            return;
        }

        var width = Math.Clamp(style.Width, 4, 60);
        var x = Math.Clamp(chartRight - offsetX - width / 2.0, 0, Math.Max(0, chartRight - width));
        var yTop = PriceEdgeY(bottom + move);
        var yBottom = PriceEdgeY(bottom);
        var rect = new Rect(x, Math.Min(yTop, yBottom), width, Math.Max(1, Math.Abs(yBottom - yTop)));
        _vixRangeRect = rect;

        var fill = ColorUtil.ToBrush(style.Color, Math.Clamp(style.Opacity, 5, 100), "#4FC3F7");
        var solid = ColorUtil.ToBrush(style.Color, 100, "#4FC3F7");
        var edge = new Pen(solid, 1.5);
        dc.DrawRectangle(fill, null, rect);
        dc.DrawLine(edge, new Point(rect.Left - 4, rect.Top), new Point(rect.Right + 4, rect.Top));
        dc.DrawLine(edge, new Point(rect.Left - 4, rect.Bottom), new Point(rect.Right + 4, rect.Bottom));

        // Opis: VIX → % = punkty, w drugim wierszu zakres cen (i źródło VIX).
        var vix = VixValue ?? 0;
        var culture = CultureInfo.CurrentCulture;
        var line1 = $"VIX {vix.ToString("0.00", culture)} → {ExpectedMove.DailyPercent(vix).ToString("0.00", culture)} % = " +
                    $"{FormatPrice(move)} pkt";
        var line2 = $"{FormatPrice(bottom)} – {FormatPrice(bottom + move)}" +
                    (string.IsNullOrEmpty(VixSourceText) ? string.Empty : $"   ({VixSourceText})");
        var t1 = CreateText(line1, 11, solid, UiTypeface);
        var t2 = CreateText(line2, 10.5, Brushes.Gainsboro, UiTypeface);
        // Opis pionowo (od dołu do góry) z prawej strony paska; bez miejsca przy prawej krawędzi – z lewej.
        var length = Math.Max(t1.Width, t2.Width);   // długość tekstu = wysokość na ekranie
        var column = t1.Height + t2.Height;           // dwa wiersze obok siebie = szerokość na ekranie
        var left = rect.Right + 6 + column + 2 <= chartRight ? rect.Right + 6 : Math.Max(0, rect.Left - 6 - column);
        var labelBottom = Math.Clamp(rect.Top + rect.Height / 2 + length / 2,
            Math.Min(HeaderHeight + length + 4, ActualHeight - 4), Math.Max(HeaderHeight + length + 4, ActualHeight - 4));
        var origin = new Point(left, labelBottom);
        dc.PushTransform(new RotateTransform(-90, origin.X, origin.Y));
        dc.DrawRoundedRectangle(VixLabelBackground, null, new Rect(origin.X - 4, origin.Y - 2, length + 8, column + 4), 3, 3);
        dc.DrawText(t1, origin);
        dc.DrawText(t2, new Point(origin.X, origin.Y + t1.Height));
        dc.Pop();
    }

    private static readonly Brush VixLabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0x14, 0x17, 0x1C)));

    private bool HitTestVixRange(Point position) =>
        _vixRangeRect is { } rect && Rect.Inflate(rect, VixRangeHitMargin, VixRangeHitMargin).Contains(position);

    /// <summary>Wciśnięcie na pasku: początek przeciągania (true – obsłużone), 2× klik – powrót do bieżącej ceny.</summary>
    private bool TryStartVixDrag(Point position, int clickCount)
    {
        if (!HitTestVixRange(position) || VixRangeGeometry() is not var (_, bottom, offsetX))
        {
            return false;
        }

        if (clickCount == 2)
        {
            VixRangeMoved?.Invoke(offsetX, null);
            return true;
        }

        _vixDragging = true;
        _vixDragStart = position;
        _vixDragOffsetX = offsetX;
        _vixDragPrice = bottom;
        CaptureMouse();
        return true;
    }

    /// <summary>Ruch myszy przy przeciąganiu paska (true – obsłużone).</summary>
    private bool TrackVixDrag(Point position)
    {
        if (!_vixDragging)
        {
            return false;
        }

        var dy = position.Y - _vixDragStart.Y;
        var tick = _lastTickSize > 0 ? _lastTickSize : 0.01m;
        var price = _vixDragPrice - (decimal)(dy / _rowPx) * _lastRowHeight;
        _vixDraftPrice = Math.Round(price / tick) * tick;
        _vixDraftOffsetX = Math.Max(0, _vixDragOffsetX - (position.X - _vixDragStart.X));
        UpdateLinesLayer();
        return true;
    }

    /// <summary>Puszczenie przycisku po przeciągnięciu paska (true – obsłużone): zapis położenia.</summary>
    private bool EndVixDrag()
    {
        if (!_vixDragging)
        {
            return false;
        }

        _vixDragging = false;
        ReleaseMouseCapture();
        if (_vixDraftPrice is { } price && _vixDraftOffsetX is { } offsetX)
        {
            VixRangeMoved?.Invoke(Math.Round(offsetX), price);
        }

        _vixDraftPrice = null;
        _vixDraftOffsetX = null;
        UpdateLinesLayer();
        return true;
    }

    private Cursor? VixHoverCursor(Point position) => HitTestVixRange(position) ? Cursors.SizeAll : null;
}
