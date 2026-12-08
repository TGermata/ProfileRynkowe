using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.Controls;

/// <summary>Seria na wykresie liniowym: nazwa (formuła), kolor i punkty w kolejności czasu.</summary>
public sealed record SeriesLine(string Name, Color Color, IReadOnlyList<SeriesPoint> Points);

/// <summary>Kropka na wykresie: seria (nazwa = formuła), chwila punktu i interwał przy zaznaczeniu, kolor, promień (px).</summary>
public sealed record ChartMarker(Guid Id, string Expression, DateTimeOffset Time, BarInterval Interval, Color Color, double Radius);

/// <summary>Ctrl+klik na wykresie: nowa kropka na serii <see cref="Expression"/> w chwili <see cref="Time"/>.</summary>
public sealed class MarkerAddEventArgs(string expression, DateTimeOffset time, BarInterval interval) : EventArgs
{
    public string Expression { get; } = expression;
    public DateTimeOffset Time { get; } = time;
    public BarInterval Interval { get; } = interval;
}

/// <summary>Klik na kropce (Id) albo obok kropek (null – odznaczenie).</summary>
public sealed class MarkerSelectEventArgs(Guid? id) : EventArgs
{
    public Guid? Id { get; } = id;
}

/// <summary>
/// Wykres liniowy kilku serii (zakładka „Zmienność”) rysowany w <see cref="OnRender"/>, w stylu wykresu świecowego:
///  - oś X – kolejne chwile z danych (połączenie czasów wszystkich serii; weekendy i noce bez przerw, jak świece),
///  - oś wartości po prawej: wspólna dla wszystkich serii albo – w trybie <see cref="Normalized"/> – % zmiany od pierwszego
///    widocznego punktu każdej serii (serie o różnej skali dają się porównać),
///  - kółko myszy – zoom poziomy wokół kursora, przeciągnięcie – przesuwanie, 2× klik – cały zakres,
///  - krzyż kursora i legenda u góry: data i wartości serii pod kursorem.
/// </summary>
public sealed class SeriesChartControl : FrameworkElement
{
    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<SeriesLine>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SeriesChartControl)d).OnLinesChanged()));

    /// <summary>Serie do narysowania.</summary>
    public IReadOnlyList<SeriesLine>? Lines
    {
        get => (IReadOnlyList<SeriesLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    public static readonly DependencyProperty IntervalProperty = DependencyProperty.Register(
        nameof(Interval), typeof(BarInterval), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(BarInterval.Day, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Interwał punktów (podziałka osi dat i opis pod kursorem).</summary>
    public BarInterval Interval
    {
        get => (BarInterval)GetValue(IntervalProperty);
        set => SetValue(IntervalProperty, value);
    }

    public static readonly DependencyProperty NormalizedProperty = DependencyProperty.Register(
        nameof(Normalized), typeof(bool), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wartości jako % zmiany od pierwszego widocznego punktu serii (false – wspólna oś wartości).</summary>
    public bool Normalized
    {
        get => (bool)GetValue(NormalizedProperty);
        set => SetValue(NormalizedProperty, value);
    }

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Tekst na środku, gdy nie ma punktów.</summary>
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public static readonly DependencyProperty MarkersProperty = DependencyProperty.Register(
        nameof(Markers), typeof(IReadOnlyList<ChartMarker>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Kropki zaznaczone na wykresie.</summary>
    public IReadOnlyList<ChartMarker>? Markers
    {
        get => (IReadOnlyList<ChartMarker>?)GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public static readonly DependencyProperty SelectedMarkerIdProperty = DependencyProperty.Register(
        nameof(SelectedMarkerId), typeof(Guid?), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wybrana kropka (pierścień wokół, jej notatka w panelu obok).</summary>
    public Guid? SelectedMarkerId
    {
        get => (Guid?)GetValue(SelectedMarkerIdProperty);
        set => SetValue(SelectedMarkerIdProperty, value);
    }

    /// <summary>Ctrl+klik – prośba o nową kropkę.</summary>
    public event EventHandler<MarkerAddEventArgs>? MarkerAddRequested;

    /// <summary>Klik na kropce albo obok (odznaczenie).</summary>
    public event EventHandler<MarkerSelectEventArgs>? MarkerSelected;

    private static readonly TimeZoneInfo NewYork = Instrument.AnalysisIndices[0].Instrument.TimeZone;
    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
    private static readonly Brush DimTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94)));
    private static readonly Brush LegendBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x14, 0x17, 0x1C)));
    private static readonly Brush CrosshairLabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6A)));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2E)), 1));
    private static readonly Pen SeparatorPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x3A)), 1));
    private static readonly Pen ZeroPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0x58, 0x64)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen CrosshairPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x70, 0x78, 0x84)), 1) { DashStyle = DashStyles.Dot });
    private static readonly Pen MarkerOutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)), 1.5));
    private static readonly Pen SelectedRingPen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Typeface UiTypeface = new("Segoe UI");

    private const double AxisWidth = 64;
    private const double DateAxisHeight = 18;
    private const double TopMargin = 6;

    // Wspólna oś czasu (połączenie czasów serii) i wartości serii w jej punktach (NaN – brak punktu).
    private DateTimeOffset[] _times = [];
    private double[][] _values = [];
    private IReadOnlyList<Bar> _axisBars = [];

    private double _slot;            // px na punkt (0 – dopasuj cały zakres)
    private double _endIndex;        // indeks (ułamkowy) przy prawej krawędzi obszaru wykresu
    private int? _hover;
    private Point? _dragFrom;
    private double _dragEndIndex;
    private bool _dragMoved;

    // Z ostatniego rysowania: położenie kropek (trafienie myszą) i wartości serii z osią Y (Ctrl+klik – najbliższa seria).
    private readonly List<(Guid Id, Point Center, double Radius)> _markerHits = [];
    private double[][] _shown = [];
    private Func<double, double>? _yOf;

    public SeriesChartControl()
    {
        ClipToBounds = true;
        Focusable = false;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private void OnLinesChanged()
    {
        var lines = Lines ?? [];
        _times = [.. lines.SelectMany(l => l.Points).Select(p => p.Time).Distinct().Order()];
        var position = new Dictionary<DateTimeOffset, int>(_times.Length);
        for (var i = 0; i < _times.Length; i++)
        {
            position[_times[i]] = i;
        }

        _values = new double[lines.Count][];
        for (var s = 0; s < lines.Count; s++)
        {
            var values = new double[_times.Length];
            Array.Fill(values, double.NaN);
            foreach (var p in lines[s].Points)
            {
                values[position[p.Time]] = p.Value;
            }

            _values[s] = values;
        }

        _axisBars = [.. _times.Select(t => new Bar(t, 0, 0, 0, 0, 0))];
        FitAll();
    }

    /// <summary>Cały zakres danych na szerokości wykresu.</summary>
    public void FitAll()
    {
        _slot = 0;
        _endIndex = _times.Length - 1 + 0.5;
        InvalidateVisual();
    }

    private double PlotRight => Math.Max(10, ActualWidth - AxisWidth);

    private double Slot => _slot > 0 ? _slot : PlotRight / Math.Max(1, _times.Length);

    private double XOf(double index) => PlotRight - (_endIndex - index) * Slot;

    private double IndexAt(double x) => _endIndex - (PlotRight - x) / Slot;

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));
        var lines = Lines ?? [];
        if (_times.Length == 0 || lines.Count != _values.Length)
        {
            var empty = CreateText(string.IsNullOrEmpty(EmptyText) ? "Brak danych" : EmptyText, 12, DimTextBrush);
            empty.MaxTextWidth = Math.Max(20, width - 20);
            empty.TextAlignment = TextAlignment.Center;
            dc.DrawText(empty, new Point(10, (height - empty.Height) / 2));
            return;
        }

        var plotRight = PlotRight;
        var plotTop = TopMargin + 18; // miejsce na legendę
        var plotBottom = Math.Max(plotTop + 10, height - DateAxisHeight);
        var slot = Slot;
        var first = Math.Clamp((int)Math.Floor(IndexAt(0)), 0, _times.Length - 1);
        var last = Math.Clamp((int)Math.Ceiling(_endIndex), 0, _times.Length - 1);

        // Wartości do narysowania (w trybie % – od pierwszego widocznego punktu serii).
        var shown = new double[lines.Count][];
        for (var s = 0; s < lines.Count; s++)
        {
            shown[s] = Normalized ? NormalizeFrom(_values[s], first, last) : _values[s];
        }

        double min = double.MaxValue, max = double.MinValue;
        foreach (var values in shown)
        {
            for (var i = first; i <= last; i++)
            {
                if (!double.IsNaN(values[i]))
                {
                    min = Math.Min(min, values[i]);
                    max = Math.Max(max, values[i]);
                }
            }
        }

        if (min > max)
        {
            min = 0;
            max = 1;
        }

        var pad = (max - min) * 0.06;
        if (pad == 0)
        {
            pad = Math.Max(Math.Abs(max) * 0.01, 0.01);
        }

        var bottom = min - pad;
        var top = max + pad;
        double Y(double v) => plotTop + (top - v) / (top - bottom) * (plotBottom - plotTop);

        // Siatka wartości i oś po prawej.
        var step = CandleChartControl.NiceStep((top - bottom) / Math.Max(1, (plotBottom - plotTop) / 45));
        for (var v = Math.Ceiling(bottom / step) * step; v <= top; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(GridPen, new Point(0, y), new Point(plotRight, y));
            var label = CreateText(FormatValue(v, step), 11, DimTextBrush);
            dc.DrawText(label, new Point(plotRight + 6, y - label.Height / 2));
        }

        if (Normalized && bottom < 0 && top > 0)
        {
            var y0 = Math.Round(Y(0)) + 0.5;
            dc.DrawLine(ZeroPen, new Point(0, y0), new Point(plotRight, y0));
        }

        // Oś dat.
        CandleDateAxis.Draw(dc, _axisBars, first, last, Interval, slot, i => XOf(i), plotTop, plotBottom, plotBottom, DateAxisHeight,
            GridPen, TextBrush, DimTextBrush, (text, brush) => CreateText(text, 11, brush), NewYork);
        dc.DrawLine(SeparatorPen, new Point(plotRight + 0.5, 0), new Point(plotRight + 0.5, height));
        dc.DrawLine(SeparatorPen, new Point(0, plotBottom + 0.5), new Point(plotRight, plotBottom + 0.5));

        // Linie serii (przerwa tam, gdzie seria nie ma punktu).
        dc.PushClip(new RectangleGeometry(new Rect(0, plotTop, plotRight, plotBottom - plotTop)));
        var from = Math.Max(0, first - 1);
        var to = Math.Min(_times.Length - 1, last + 1);
        for (var s = 0; s < lines.Count; s++)
        {
            var pen = new Pen(new SolidColorBrush(lines[s].Color), 1.5) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var started = false;
                var values = shown[s];
                for (var i = from; i <= to; i++)
                {
                    if (double.IsNaN(values[i]))
                    {
                        continue; // seria nie ma tej chwili – łączymy z następnym punktem
                    }

                    var point = new Point(XOf(i), Y(values[i]));
                    if (!started)
                    {
                        ctx.BeginFigure(point, false, false);
                        started = true;
                    }
                    else
                    {
                        ctx.LineTo(point, true, false);
                    }
                }
            }

            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        dc.Pop();

        _shown = shown;
        _yOf = Y;
        DrawMarkers(dc, lines, shown, first, last, Y, plotTop, plotBottom);

        // Krzyż kursora i legenda.
        var hover = _hover is { } h && h >= first && h <= last ? h : (int?)null;
        var legendIndex = hover ?? last;
        if (hover is { } hi)
        {
            var x = Math.Round(XOf(hi)) + 0.5;
            dc.DrawLine(CrosshairPen, new Point(x, plotTop), new Point(x, plotBottom));
            var dateLabel = CreateText(CandleDateAxis.FormatDate(_times[hi], Interval, NewYork), 11, TextBrush);
            var labelX = Math.Clamp(x - dateLabel.Width / 2 - 4, 0, Math.Max(0, plotRight - dateLabel.Width - 8));
            dc.DrawRectangle(CrosshairLabelBrush, null, new Rect(labelX, plotBottom + 1, dateLabel.Width + 8, DateAxisHeight - 2));
            dc.DrawText(dateLabel, new Point(labelX + 4, plotBottom + (DateAxisHeight - dateLabel.Height) / 2));
        }

        DrawLegend(dc, lines, shown, legendIndex, plotRight);
    }

    /// <summary>Kropki na liniach serii (w widocznym zakresie); wybrana – z białym pierścieniem.</summary>
    private void DrawMarkers(DrawingContext dc, IReadOnlyList<SeriesLine> lines, double[][] shown, int first, int last,
        Func<double, double> y, double plotTop, double plotBottom)
    {
        _markerHits.Clear();
        var markers = Markers;
        if (markers is null || markers.Count == 0)
        {
            return;
        }

        var selected = SelectedMarkerId;
        foreach (var marker in markers)
        {
            var s = IndexOfLine(lines, marker.Expression);
            if (s < 0)
            {
                continue; // serii nie ma na wykresie – kropka wróci po jej dodaniu
            }

            var values = shown[s];
            if (MarkerPlacement.Find(_times, i => !double.IsNaN(values[i]), Interval, marker.Time, marker.Interval, NewYork) is not { } index ||
                index < first || index > last)
            {
                continue;
            }

            var center = new Point(XOf(index), y(values[index]));
            if (center.Y < plotTop - marker.Radius || center.Y > plotBottom + marker.Radius)
            {
                continue;
            }

            var brush = new SolidColorBrush(marker.Color);
            brush.Freeze();
            dc.DrawEllipse(brush, MarkerOutlinePen, center, marker.Radius, marker.Radius);
            if (marker.Id == selected)
            {
                dc.DrawEllipse(null, SelectedRingPen, center, marker.Radius + 3, marker.Radius + 3);
            }

            _markerHits.Add((marker.Id, center, marker.Radius));
        }
    }

    private static int IndexOfLine(IReadOnlyList<SeriesLine> lines, string expression)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (string.Equals(lines[i].Name, expression, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Kropka pod kursorem (najbliższa, w promieniu + 3 px).</summary>
    private Guid? MarkerAt(Point position)
    {
        Guid? best = null;
        var bestDistance = double.MaxValue;
        foreach (var (id, center, radius) in _markerHits)
        {
            var distance = (position - center).Length;
            if (distance <= radius + 3 && distance < bestDistance)
            {
                best = id;
                bestDistance = distance;
            }
        }

        return best;
    }

    private void DrawLegend(DrawingContext dc, IReadOnlyList<SeriesLine> lines, double[][] shown, int index, double plotRight)
    {
        var x = 6.0;
        var date = CreateText(CandleDateAxis.FormatDate(_times[index], Interval, NewYork), 11, DimTextBrush);
        var parts = new List<FormattedText> { date };
        for (var s = 0; s < lines.Count; s++)
        {
            var value = shown[s][index];
            var text = double.IsNaN(value)
                ? $"{lines[s].Name}: –"
                : Normalized
                    ? $"{lines[s].Name}: {value.ToString("+0.00;−0.00;0.00", CultureInfo.CurrentCulture)}% ({_values[s][index].ToString("0.####", CultureInfo.CurrentCulture)})"
                    : $"{lines[s].Name}: {value.ToString("0.####", CultureInfo.CurrentCulture)}";
            var brush = new SolidColorBrush(lines[s].Color);
            brush.Freeze();
            parts.Add(CreateText(text, 11, brush));
        }

        var total = parts.Sum(p => p.Width) + 14 * (parts.Count - 1) + 10;
        dc.DrawRectangle(LegendBackground, null, new Rect(2, TopMargin - 2, Math.Min(total, plotRight - 4), 18));
        foreach (var part in parts)
        {
            if (x + part.Width > plotRight - 4)
            {
                break;
            }

            dc.DrawText(part, new Point(x, TopMargin));
            x += part.Width + 14;
        }
    }

    /// <summary>% zmiany od pierwszego punktu serii w widocznym zakresie [first, last].</summary>
    private static double[] NormalizeFrom(double[] values, int first, int last)
    {
        var basis = double.NaN;
        for (var i = first; i <= last && double.IsNaN(basis); i++)
        {
            basis = values[i];
        }

        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            result[i] = double.IsNaN(basis) || basis == 0 || double.IsNaN(values[i]) ? double.NaN : (values[i] / basis - 1) * 100;
        }

        return result;
    }

    private static string FormatValue(double value, double step)
    {
        // Tyle miejsc po przecinku, ile ma krok podziałki (0,25 → 2, 0,5 → 1, 5 → 0).
        var decimals = 0;
        while (decimals < 6 && Math.Abs(step * Math.Pow(10, decimals) - Math.Round(step * Math.Pow(10, decimals))) > 1e-9)
        {
            decimals++;
        }

        return value.ToString("N" + decimals, CultureInfo.CurrentCulture);
    }

    private FormattedText CreateText(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, UiTypeface, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    // =====================================================================
    // Mysz: zoom, przesuwanie, kursor
    // =====================================================================

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_times.Length == 0)
        {
            return;
        }

        var x = Math.Min(e.GetPosition(this).X, PlotRight);
        var anchor = IndexAt(x);
        var slot = Math.Clamp(Slot * (e.Delta > 0 ? 1.25 : 0.8), PlotRight / Math.Max(2, _times.Length * 1.2), 60);
        _slot = slot;
        // Punkt pod kursorem zostaje w miejscu.
        _endIndex = anchor + (PlotRight - x) / slot;
        ClampEnd();
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            FitAll();
            e.Handled = true;
            return;
        }

        var position = e.GetPosition(this);

        // Ctrl+klik – nowa kropka na serii najbliższej kursorowi w pionie, w punkcie pod kursorem.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (SeriesPointAt(position) is { } hit)
            {
                MarkerAddRequested?.Invoke(this, new MarkerAddEventArgs(hit.Expression, hit.Time, Interval));
            }

            e.Handled = true;
            return;
        }

        if (MarkerAt(position) is { } markerId)
        {
            MarkerSelected?.Invoke(this, new MarkerSelectEventArgs(markerId));
            e.Handled = true;
            return;
        }

        _dragFrom = position;
        _dragMoved = false;
        _dragEndIndex = _endIndex;
        CaptureMouse();
        e.Handled = true;
    }

    /// <summary>Seria najbliższa kursorowi w pionie w punkcie pod kursorem (null – brak wartości).</summary>
    private (string Expression, DateTimeOffset Time)? SeriesPointAt(Point position)
    {
        var lines = Lines;
        if (lines is null || _times.Length == 0 || _yOf is null || position.X > PlotRight || _shown.Length != lines.Count)
        {
            return null;
        }

        var index = Math.Clamp((int)Math.Round(IndexAt(position.X)), 0, _times.Length - 1);
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var s = 0; s < lines.Count; s++)
        {
            var value = _shown[s][index];
            if (double.IsNaN(value))
            {
                continue;
            }

            var distance = Math.Abs(_yOf(value) - position.Y);
            if (distance < bestDistance)
            {
                best = s;
                bestDistance = distance;
            }
        }

        return best >= 0 ? (lines[best].Name, _times[index]) : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var clicked = _dragFrom is not null && !_dragMoved;
        _dragFrom = null;
        ReleaseMouseCapture();
        if (clicked && SelectedMarkerId is not null)
        {
            MarkerSelected?.Invoke(this, new MarkerSelectEventArgs(null)); // klik obok kropek – odznaczenie
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_dragFrom is { } from && e.LeftButton == MouseButtonState.Pressed)
        {
            _dragMoved |= Math.Abs(position.X - from.X) > 3 || Math.Abs(position.Y - from.Y) > 3;
            if (_slot <= 0)
            {
                _slot = Slot; // od teraz stała szerokość punktu
            }

            _endIndex = _dragEndIndex - (position.X - from.X) / Slot;
            ClampEnd();
        }

        Cursor = _dragFrom is null && MarkerAt(position) is not null ? Cursors.Hand : null;
        var index = (int)Math.Round(IndexAt(Math.Min(position.X, PlotRight)));
        _hover = position.X <= PlotRight && _times.Length > 0 ? Math.Clamp(index, 0, _times.Length - 1) : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    /// <summary>Nie dalej niż kilka punktów za ostatnim i przed pierwszym punktem.</summary>
    private void ClampEnd()
    {
        var visible = PlotRight / Slot;
        _endIndex = Math.Clamp(_endIndex, Math.Min(visible * 0.2, _times.Length) - 0.5, _times.Length - 0.5 + visible * 0.2);
    }
}
