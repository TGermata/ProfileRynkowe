using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;

namespace MarketProfile.App.Controls;

/// <summary>
/// Wykres szerszej perspektywy (świece dzienne, tygodniowe albo miesięczne) rysowany ręcznie w <see cref="OnRender"/> –
/// w tym samym stylu co wykres profili.
///  - świece japońskie albo słupki OHLC, wolumen w dolnej części, średnie kroczące (SMA) z ustawień,
///  - oś cen po prawej, oś dat na dole (podziałka dobierana do szerokości świec),
///  - skala pozioma: kółko (wokół kursora) albo przyciski −/+; skala pionowa: automatyczna (do widocznych świec)
///    albo ręczna – przeciągnięcie osi cen, Shift+kółko lub kółko nad osią cen; 2× klik na osi cen = skala automatyczna,
///  - przeciągnięcie wykresu – przesuwanie (przy ręcznej skali także w pionie), 2× klik – najnowsze świece,
///  - krzyż kursora i opis świecy pod kursorem (OHLC, zmiana, wolumen, wartości SMA) u góry wykresu.
/// </summary>
public sealed class CandleChartControl : FrameworkElement
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(
        nameof(Bars), typeof(IReadOnlyList<Bar>), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) =>
            ((CandleChartControl)d).OnBarsChanged((IReadOnlyList<Bar>?)e.OldValue, (IReadOnlyList<Bar>?)e.NewValue)));

    /// <summary>Świece w kolejności czasu.</summary>
    public IReadOnlyList<Bar>? Bars
    {
        get => (IReadOnlyList<Bar>?)GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    public static readonly DependencyProperty IntervalProperty = DependencyProperty.Register(
        nameof(Interval), typeof(BarInterval), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(BarInterval.Day, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Interwał świec (podziałka osi dat i opis świecy).</summary>
    public BarInterval Interval
    {
        get => (BarInterval)GetValue(IntervalProperty);
        set => SetValue(IntervalProperty, value);
    }

    public static readonly DependencyProperty TickSizeProperty = DependencyProperty.Register(
        nameof(TickSize), typeof(decimal), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(0.25m, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wielkość ticka instrumentu – liczba miejsc po przecinku cen.</summary>
    public decimal TickSize
    {
        get => (decimal)GetValue(TickSizeProperty);
        set => SetValue(TickSizeProperty, value);
    }

    public static readonly DependencyProperty AppearanceProperty = DependencyProperty.Register(
        nameof(Appearance), typeof(CandleChartAppearance), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(CandleChartAppearance.Default, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Rodzaj prezentacji, kolory, wolumen i średnie kroczące (z ustawień).</summary>
    public CandleChartAppearance Appearance
    {
        get => (CandleChartAppearance)GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Tekst na środku wykresu, gdy nie ma świec.</summary>
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public static readonly DependencyProperty RightMarginPercentProperty = DependencyProperty.Register(
        nameof(RightMarginPercent), typeof(double), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            null, (_, value) => Math.Clamp((double)value, 0, MaxRightMargin)));

    /// <summary>
    /// Wolne miejsce za najnowszą świecą w % szerokości obszaru świec (0–50, domyślnie 10).
    /// Użytkownik zmienia je, przeciągając pionowy znacznik końca wykresu.
    /// </summary>
    public double RightMarginPercent
    {
        get => (double)GetValue(RightMarginPercentProperty);
        set => SetValue(RightMarginPercentProperty, value);
    }

    public static readonly DependencyProperty DisplayTimeZoneProperty = DependencyProperty.Register(
        nameof(DisplayTimeZone), typeof(TimeZoneInfo), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Strefa czasowa godzin świec wewnątrzdziennych (np. Nowy Jork dla SPX); null – UTC.</summary>
    public TimeZoneInfo? DisplayTimeZone
    {
        get => (TimeZoneInfo?)GetValue(DisplayTimeZoneProperty);
        set => SetValue(DisplayTimeZoneProperty, value);
    }

    public static readonly DependencyProperty EventMarkersProperty = DependencyProperty.Register(
        nameof(EventMarkers), typeof(IReadOnlyList<CandleEventMarker>), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wydarzenia kalendarza – pionowe linie przy świecach wydarzeń (null / puste – brak).</summary>
    public IReadOnlyList<CandleEventMarker>? EventMarkers
    {
        get => (IReadOnlyList<CandleEventMarker>?)GetValue(EventMarkersProperty);
        set => SetValue(EventMarkersProperty, value);
    }

    public static readonly DependencyProperty InsiderMarkersProperty = DependencyProperty.Register(
        nameof(InsiderMarkers), typeof(IReadOnlyList<InsiderDay>), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Transakcje insiderów (suma dnia) – trójkąty: kupno ▲ pod świecą, sprzedaż ▼ nad nią (null / puste – brak).</summary>
    public IReadOnlyList<InsiderDay>? InsiderMarkers
    {
        get => (IReadOnlyList<InsiderDay>?)GetValue(InsiderMarkersProperty);
        set => SetValue(InsiderMarkersProperty, value);
    }

    public static readonly DependencyProperty MarkerBrushProperty = DependencyProperty.Register(
        nameof(MarkerBrush), typeof(Brush), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Kolor linii i opisów wydarzeń (kolor pasa z ustawień kalendarza).</summary>
    public Brush MarkerBrush
    {
        get => (Brush)GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public static readonly DependencyProperty SpecialMarkerBrushProperty = DependencyProperty.Register(
        nameof(SpecialMarkerBrush), typeof(Brush), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(Brushes.HotPink, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Kolor wydarzeń szczególnie ważnych (★★★★) – linia (grubsza) i opis.</summary>
    public Brush SpecialMarkerBrush
    {
        get => (Brush)GetValue(SpecialMarkerBrushProperty);
        set => SetValue(SpecialMarkerBrushProperty, value);
    }

    public static readonly DependencyProperty ShowDateAxisProperty = DependencyProperty.Register(
        nameof(ShowDateAxis), typeof(bool), typeof(CandleChartControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// Oś dat na dole wykresu. Wyłączona, gdy pod wykresem są wiersze wskaźników – oś dat rysuje wtedy najniższy wiersz.
    /// </summary>
    public bool ShowDateAxis
    {
        get => (bool)GetValue(ShowDateAxisProperty);
        set => SetValue(ShowDateAxisProperty, value);
    }

    /// <summary>
    /// Zmiana widoku (przewinięcie, zoom, nowe świece, świeca pod kursorem) – dla wierszy wskaźników pod i nad wykresem.
    /// Null – brak świec.
    /// </summary>
    public event EventHandler<CandleViewport?>? ViewportChanged;

    private CandleViewport? _lastViewport;

    private void PublishViewport(CandleViewport? viewport)
    {
        if (viewport != _lastViewport)
        {
            _lastViewport = viewport;
            ViewportChanged?.Invoke(this, viewport);
        }
    }

    // --- Układ (piksele) ---
    private const double AxisWidth = CandleViewport.AxisWidth;
    private const double InfoHeight = 26;
    private const double DateAxisBand = 22;
    private const double VolumeShare = 0.18;
    private const double MaxRightMargin = 50;    // wolne miejsce za najnowszą świecą – najwyżej połowa szerokości
    private const double MarginGrip = 4;         // odległość od znacznika końca wykresu, w której można go chwycić
    private const double MinSlot = 2, MaxSlot = 80, DefaultSlot = 9;
    private const double ZoomStep = 1.15;

    // --- Kolory interfejsu (jak wykres profili); kolory świec i SMA – z Appearance ---
    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)));
    private static readonly Brush HeaderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
    private static readonly Brush DimTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94)));
    private static readonly Brush ManualScaleBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0xC0, 0x30)));
    private static readonly Brush CrosshairLabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6A)));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2E)), 1));
    private static readonly Pen SeparatorPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x3A)), 1));
    private static readonly Pen CrosshairPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x70, 0x78, 0x84)), 1) { DashStyle = DashStyles.Dot });
    private static readonly Typeface UiTypeface = new("Segoe UI");
    private static readonly Typeface MonoTypeface = new("Consolas");

    // --- Stan widoku ---
    private double _slot = DefaultSlot;   // szerokość miejsca na jedną świecę
    private double _endIndex;             // indeks świecy (ułamkowy) przy prawej krawędzi obszaru świec
    private bool _pinned = true;          // najnowsza świeca przy prawej krawędzi (nowe świece przesuwają widok)
    private bool _fitPending = true;      // nowa seria – przy małej liczbie świec rozciągnąć je na szerokość wykresu

    // Skala pionowa: automatyczna (do widocznych świec) albo ręczna (_top/_bottom ustawione przez użytkownika).
    private bool _manualScale;
    private double _top, _bottom;

    // Geometria z ostatniego rysowania – do przeliczeń myszy.
    private double _shownTop = 1, _shownBottom;
    private double _plotTop, _priceBottom = 1;

    // Przeciąganie: wykresu (przesuwanie) albo osi cen (skala pionowa).
    private enum DragMode { None, Pan, Axis, Margin }

    // Znacznik końca wykresu: przeciągany procent (do puszczenia myszy) i podświetlenie po najechaniu.
    private double _dragMargin;
    private bool _marginHover;

    /// <summary>Wolne miejsce za najnowszą świecą (%) – w trakcie przeciągania znacznika wartość z myszy.</summary>
    private double MarginPercent => _drag == DragMode.Margin ? _dragMargin : RightMarginPercent;

    /// <summary>Wolne miejsce za najnowszą świecą w liczbie miejsc na świecę.</summary>
    private double RightPadSlots => PlotRight * MarginPercent / 100 / _slot;

    /// <summary>Położenie znacznika końca wykresu (środek najnowszej świecy przy przypiętym widoku).</summary>
    private double MarginX => PlotRight * (1 - MarginPercent / 100);

    private bool OverMarginGrip(Point p) =>
        Bars is { Count: > 0 } && p.X < PlotRight && Math.Abs(p.X - MarginX) <= MarginGrip &&
        p.Y >= InfoHeight && p.Y <= ActualHeight - DateAxisHeight;
    private DragMode _drag;
    private Point _dragStart;
    private double _dragEndIndex, _dragTop, _dragBottom;
    private Point? _mouse;

    // Średnie kroczące policzone dla bieżących świec ((rodzaj, okres) → wartości).
    private readonly Dictionary<(MovingAverageKind Kind, int Period), decimal?[]> _averageCache = [];

    /// <summary>Wysokość paska osi dat (0, gdy oś dat rysuje wiersz wskaźnika pod wykresem).</summary>
    private double DateAxisHeight => ShowDateAxis ? DateAxisBand : 0;

    public CandleChartControl()
    {
        Focusable = true;
        ClipToBounds = true;
        AddVisualChild(_hoverLayer); // bez tego zmiany warstwy kursora nie trafiają na ekran do pełnego przerysowania
    }

    /// <summary>Najnowsze świece przy prawej krawędzi, domyślna szerokość świec i automatyczna skala pionowa.</summary>
    public void FitLatest()
    {
        _slot = DefaultSlot;
        _pinned = true;
        _manualScale = false;
        _fitPending = true;
        InvalidateVisual();
    }

    /// <summary>Przewija do najnowszej świecy i przywraca automatyczną skalę; szerokość świec zostaje (np. po zmianie czasu symulacji).</summary>
    public void ShowLatest()
    {
        _pinned = true;
        _manualScale = false;
        InvalidateVisual();
    }

    /// <summary>Szersze świece (mniej świec na ekranie).</summary>
    public void ZoomIn() => ZoomHorizontal(ZoomStep, PlotRight);

    /// <summary>Węższe świece (więcej świec na ekranie).</summary>
    public void ZoomOut() => ZoomHorizontal(1 / ZoomStep, PlotRight);

    /// <summary>Automatyczna skala pionowa (dopasowana do widocznych świec).</summary>
    public void AutoScale()
    {
        _manualScale = false;
        InvalidateVisual();
    }

    private void OnBarsChanged(IReadOnlyList<Bar>? oldBars, IReadOnlyList<Bar>? newBars)
    {
        _averageCache.Clear();

        // Inny zestaw świec (interwał, instrument) – od najnowszych, skala automatyczna; dopisanie świec – widok zostaje.
        var sameSeries = oldBars is { Count: > 0 } && newBars is { Count: > 0 } && newBars[0].Time == oldBars[0].Time;
        if (!sameSeries)
        {
            _pinned = true;
            _manualScale = false;
            _fitPending = true;
        }
        else if (newBars![^1].Time < oldBars![^1].Time)
        {
            ShowLatest(); // cofnięta symulacja – miejsca, na które patrzył widok, może już nie być
        }
    }

    private double PlotRight => Math.Max(0, ActualWidth - AxisWidth);

    private decimal?[] Average(IReadOnlyList<Bar> bars, MovingAverageKind kind, int period)
    {
        if (!_averageCache.TryGetValue((kind, period), out var values))
        {
            values = Indicators.MovingAverage(bars, kind, period);
            _averageCache[(kind, period)] = values;
        }

        return values;
    }

    // =====================================================================
    // Rysowanie
    // =====================================================================

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));

        var bars = Bars;
        var plotRight = PlotRight;
        if (bars is null || bars.Count == 0 || plotRight < 50 || height < InfoHeight + DateAxisHeight + 40)
        {
            var empty = CreateText(EmptyText ?? string.Empty, 14, DimTextBrush, UiTypeface);
            dc.DrawText(empty, new Point((width - empty.Width) / 2, (height - empty.Height) / 2));
            _hoverFrame = null;
            UpdateHoverLayer();
            return;
        }

        var style = Appearance ?? CandleChartAppearance.Default;
        if (_fitPending)
        {
            // Mało świec (np. miesięczne) – rozciągnięte na całą szerokość zamiast skupione przy prawej krawędzi.
            _fitPending = false;
            _slot = Math.Clamp(plotRight * (1 - MarginPercent / 100) / (bars.Count + 1), DefaultSlot, 30);
        }

        if (_pinned)
        {
            _endIndex = bars.Count - 1 + RightPadSlots;
        }

        // Obszary: opis u góry, świece, wolumen, oś dat na dole.
        var plotTop = InfoHeight;
        var plotBottom = height - DateAxisHeight;
        var hasVolume = style.ShowVolume && bars.Any(b => b.Volume > 0);
        var volumeHeight = hasVolume ? (plotBottom - plotTop) * VolumeShare : 0;
        var priceBottom = plotBottom - volumeHeight - (hasVolume ? 6 : 0);

        // Widoczne świece.
        var first = Math.Max(0, (int)Math.Floor(IndexAt(0)));
        var last = Math.Min(bars.Count - 1, (int)Math.Ceiling(IndexAt(plotRight)));
        if (first > last)
        {
            first = last = Math.Clamp(first, 0, bars.Count - 1);
        }

        var averages = style.MovingAverages.Select(m => (Line: m, Values: Average(bars, m.Kind, m.Period))).ToList();

        // Skala pionowa: automatyczna – widoczne świece i średnie z marginesem; ręczna – ustawiona przez użytkownika.
        double top, bottom;
        long maxVolume = 1;
        for (var i = first; i <= last; i++)
        {
            maxVolume = Math.Max(maxVolume, bars[i].Volume);
        }

        if (_manualScale)
        {
            (top, bottom) = (_top, _bottom);
        }
        else
        {
            decimal low = decimal.MaxValue, high = decimal.MinValue;
            for (var i = first; i <= last; i++)
            {
                low = Math.Min(low, bars[i].Low);
                high = Math.Max(high, bars[i].High);
                foreach (var (_, values) in averages)
                {
                    if (values[i] is { } v)
                    {
                        low = Math.Min(low, v);
                        high = Math.Max(high, v);
                    }
                }
            }

            if (high <= low)
            {
                high = low + Math.Max(TickSize, 1m);
            }

            var pad = (high - low) * 0.06m;
            top = (double)(high + pad);
            bottom = (double)(low - pad);
        }

        (_shownTop, _shownBottom, _plotTop, _priceBottom) = (top, bottom, plotTop, priceBottom);
        double PriceY(decimal price) => plotTop + ((top - (double)price) / (top - bottom)) * (priceBottom - plotTop);

        // Siatka i oś cen.
        dc.DrawRectangle(HeaderBrush, null, new Rect(plotRight, 0, AxisWidth, height));
        DrawPriceGrid(dc, plotRight, plotTop, priceBottom, bottom, top);
        var scaleLabel = CreateText(_manualScale ? "skala ręczna" : "skala auto", 10,
            _manualScale ? ManualScaleBrush : DimTextBrush, UiTypeface);
        dc.DrawText(scaleLabel, new Point(plotRight + (AxisWidth - scaleLabel.Width) / 2, (InfoHeight - scaleLabel.Height) / 2));

        // Oś dat (linie podziałki pod świecami; podpisy – tylko gdy oś dat jest na tym wykresie).
        if (ShowDateAxis)
        {
            dc.DrawRectangle(HeaderBrush, null, new Rect(0, plotBottom, width, DateAxisHeight));
        }

        CandleDateAxis.Draw(dc, bars, first, last, Interval, _slot, i => XOf(i), plotTop, plotBottom,
            ShowDateAxis ? plotBottom : null, DateAxisHeight, GridPen, TextBrush, DimTextBrush,
            (text, brush) => CreateText(text, 11, brush, UiTypeface), DisplayTimeZone);

        // Wydarzenia kalendarza – najniższa warstwa (pod wolumenem, świecami i średnimi): półprzezroczyste pionowe linie
        // przy świecach wydarzeń, opisy u góry obszaru cen.
        var markersByBar = MarkersByBar(bars, first, last);
        DrawEventMarkers(dc, markersByBar, plotTop, plotBottom, plotRight);

        // Wolumen.
        if (hasVolume)
        {
            dc.DrawLine(SeparatorPen, new Point(0, priceBottom + 3), new Point(plotRight, priceBottom + 3));
            for (var i = first; i <= last; i++)
            {
                var bar = bars[i];
                var h = volumeHeight * bar.Volume / maxVolume;
                var (x, w) = BodySpan(i);
                dc.DrawRectangle(bar.Close >= bar.Open ? style.UpVolumeBrush : style.DownVolumeBrush, null, new Rect(x, plotBottom - h, w, h));
            }
        }

        // Świece / słupki OHLC – przycięte do obszaru cen (przy ręcznej skali mogą wychodzić poza niego).
        dc.PushClip(new RectangleGeometry(new Rect(0, plotTop, plotRight, priceBottom - plotTop)));
        var thick = style.Type == CandleChartType.OhlcBars && _slot >= 14;
        for (var i = first; i <= last; i++)
        {
            var bar = bars[i];
            var up = bar.Close >= bar.Open;
            var center = Math.Round(XOf(i)) + 0.5;

            if (style.Type == CandleChartType.OhlcBars)
            {
                var pen = up ? (thick ? style.UpThickPen : style.UpPen) : (thick ? style.DownThickPen : style.DownPen);
                var tick = Math.Max(2, Math.Round(_slot * 0.35));
                dc.DrawLine(pen, new Point(center, PriceY(bar.High)), new Point(center, PriceY(bar.Low)));
                var yOpen = Math.Round(PriceY(bar.Open)) + 0.5;
                var yClose = Math.Round(PriceY(bar.Close)) + 0.5;
                dc.DrawLine(pen, new Point(center - tick, yOpen), new Point(center, yOpen));
                dc.DrawLine(pen, new Point(center, yClose), new Point(center + tick, yClose));
            }
            else
            {
                dc.DrawLine(up ? style.UpPen : style.DownPen, new Point(center, PriceY(bar.High)), new Point(center, PriceY(bar.Low)));
                var (x, w) = BodySpan(i);
                var yOpen = PriceY(bar.Open);
                var yClose = PriceY(bar.Close);
                dc.DrawRectangle(up ? style.UpBrush : style.DownBrush, null,
                    new Rect(x, Math.Min(yOpen, yClose), w, Math.Max(1, Math.Abs(yClose - yOpen))));
            }
        }

        // Średnie kroczące – linie przez środki świec (z jedną świecą zapasu po obu stronach, żeby linia dochodziła do krawędzi).
        foreach (var (line, values) in averages)
        {
            DrawLine(dc, line.Pen, values, Math.Max(0, first - 1), Math.Min(bars.Count - 1, last + 1), PriceY);
        }

        // Insiderzy – trójkąty nad / pod świecami (nad średnimi, żeby ich nie zasłaniały).
        var insidersByBar = InsidersByBar(bars, first, last);
        DrawInsiderMarkers(dc, bars, insidersByBar, PriceY);

        dc.Pop();

        // Znacznik końca wykresu (przeciągany myszą – wolne miejsce za najnowszą świecą).
        DrawMarginMarker(dc, plotTop, plotBottom);

        // Ostatnia cena.
        var lastBar = bars[^1];
        var lastY = PriceY(lastBar.Close);
        var lastBrush = lastBar.Close >= lastBar.Open ? style.UpBrush : style.DownBrush;
        if (lastY >= plotTop && lastY <= priceBottom)
        {
            dc.DrawLine(Frozen(new Pen(lastBrush, 1) { DashStyle = DashStyles.Dash }), new Point(0, lastY), new Point(plotRight, lastY));
            DrawAxisLabel(dc, plotRight, lastY, FormatPrice(lastBar.Close), lastBrush);
        }

        // Krzyż kursora i opis świecy – na osobnej warstwie: ruch myszy nie przerysowuje świec.
        _hoverFrame = new HoverFrame(bars, style, averages, markersByBar, insidersByBar, first, last, plotTop, plotBottom, priceBottom, plotRight);
        UpdateHoverLayer();
    }

    /// <summary>Stan ostatniego przerysowania potrzebny warstwie kursora (świece, średnie, obszary wykresu).</summary>
    private sealed record HoverFrame(
        IReadOnlyList<Bar> Bars, CandleChartAppearance Style, IReadOnlyList<(MovingAverageLine Line, decimal?[] Values)> Averages,
        IReadOnlyDictionary<int, List<CandleEventMarker>> MarkersByBar, IReadOnlyDictionary<int, InsiderDay> InsidersByBar, int First, int Last,
        double PlotTop, double PlotBottom, double PriceBottom, double PlotRight);

    private HoverFrame? _hoverFrame;
    private readonly OverlayVisual _hoverLayer = new();

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _hoverLayer : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// Warstwa nad wykresem: krzyż kursora, cena i data pod kursorem oraz opis świecy u góry (pod kursorem albo ostatniej).
    /// Przerysowywana przy ruchu myszy i po każdym przerysowaniu wykresu.
    /// </summary>
    private void UpdateHoverLayer()
    {
        using var dc = _hoverLayer.RenderOpen();
        if (_hoverFrame is not { } f)
        {
            PublishViewport(null);
            return;
        }

        var bars = f.Bars;
        var hovered = bars.Count - 1;
        int? hover = null;
        if (_mouse is { } m && m.X < f.PlotRight && m.Y >= f.PlotTop && m.Y < f.PlotBottom && _drag == DragMode.None)
        {
            hovered = Math.Clamp((int)Math.Round(IndexAt(m.X)), 0, bars.Count - 1);
            hover = hovered;
            var cx = Math.Round(XOf(hovered)) + 0.5;
            dc.DrawLine(CrosshairPen, new Point(cx, f.PlotTop), new Point(cx, f.PlotBottom));
            dc.DrawLine(CrosshairPen, new Point(0, Math.Round(m.Y) + 0.5), new Point(f.PlotRight, Math.Round(m.Y) + 0.5));
            if (m.Y <= f.PriceBottom)
            {
                DrawAxisLabel(dc, f.PlotRight, m.Y, FormatPrice((decimal)PriceAt(m.Y)), CrosshairLabelBrush, TextBrush);
            }

            if (ShowDateAxis)
            {
                var dateText = CreateText(FormatDate(bars[hovered].Time, Interval), 11, Brushes.Black, UiTypeface);
                var dx = Math.Clamp(cx - dateText.Width / 2 - 4, 0, Math.Max(0, f.PlotRight - dateText.Width - 8));
                dc.DrawRectangle(TextBrush, null, new Rect(dx, f.PlotBottom + 2, dateText.Width + 8, DateAxisHeight - 4));
                dc.DrawText(dateText, new Point(dx + 4, f.PlotBottom + (DateAxisHeight - dateText.Height) / 2));
            }
        }

        DrawInfo(dc, bars, hovered, f.Style, f.Averages, f.PlotRight,
            hover is { } hoverIndex && f.MarkersByBar.TryGetValue(hoverIndex, out var hoveredEvents) ? hoveredEvents : null,
            hover is { } insiderIndex && f.InsidersByBar.TryGetValue(insiderIndex, out var hoveredInsiders) ? hoveredInsiders : null);
        PublishViewport(new CandleViewport(bars, Interval, _slot, _endIndex, f.First, f.Last, hover, DisplayTimeZone));
    }

    private static readonly Pen MarginPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x4A)), 1) { DashStyle = DashStyles.Dot });
    private static readonly Pen MarginActivePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xB0)), 1) { DashStyle = DashStyles.Dash });

    /// <summary>Pionowa linia końca wykresu; po najechaniu / w trakcie przeciągania – jaśniejsza, z wartością w %.</summary>
    private void DrawMarginMarker(DrawingContext dc, double plotTop, double plotBottom)
    {
        var active = _drag == DragMode.Margin || (_marginHover && _drag == DragMode.None);
        var x = Math.Round(MarginX) + 0.5;
        dc.DrawLine(active ? MarginActivePen : MarginPen, new Point(x, plotTop), new Point(x, plotBottom));
        if (!active)
        {
            return;
        }

        var label = CreateText($"{Math.Round(MarginPercent):0}%", 11, Brushes.Black, UiTypeface);
        var lx = Math.Clamp(x - label.Width / 2 - 4, 0, Math.Max(0, PlotRight - label.Width - 8));
        dc.DrawRectangle(TextBrush, null, new Rect(lx, plotTop + 2, label.Width + 8, label.Height + 2));
        dc.DrawText(label, new Point(lx + 4, plotTop + 3));
    }

    /// <summary>Linia wartości (np. SMA) od świecy <paramref name="from"/> do <paramref name="to"/>; brak wartości przerywa linię.</summary>
    private void DrawLine(DrawingContext dc, Pen pen, decimal?[] values, int from, int to, Func<decimal, double> priceY)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var open = false;
            for (var i = from; i <= to; i++)
            {
                if (values[i] is not { } value)
                {
                    open = false;
                    continue;
                }

                var point = new Point(XOf(i), priceY(value));
                if (!open)
                {
                    context.BeginFigure(point, false, false);
                    open = true;
                }
                else
                {
                    context.LineTo(point, true, true);
                }
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>Linie siatki i podpisy cen co „okrągłą” wartość (~co 50 px).</summary>
    private void DrawPriceGrid(DrawingContext dc, double plotRight, double plotTop, double priceBottom, double bottom, double top)
    {
        var step = NiceStep((top - bottom) / Math.Max(1, (priceBottom - plotTop) / 50));
        var tick = (double)Math.Max(TickSize, 0.00000001m);
        step = Math.Max(tick, Math.Round(step / tick) * tick);

        for (var price = Math.Ceiling(bottom / step) * step; price <= top; price += step)
        {
            var y = Math.Round(plotTop + (top - price) / (top - bottom) * (priceBottom - plotTop)) + 0.5;
            if (y < plotTop || y > priceBottom)
            {
                continue;
            }

            dc.DrawLine(GridPen, new Point(0, y), new Point(plotRight, y));
            dc.DrawLine(SeparatorPen, new Point(plotRight, y), new Point(plotRight + 4, y));
            var label = CreateText(FormatPrice((decimal)price), 11, DimTextBrush, UiTypeface);
            dc.DrawText(label, new Point(plotRight + 8, y - label.Height / 2));
        }
    }

    /// <summary>„Okrągły” krok podziałki: 1, 2, 2,5 albo 5 × 10ⁿ, nie mniejszy niż <paramref name="raw"/>.</summary>
    internal static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw) || double.IsInfinity(raw))
        {
            return 1;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var factor in new[] { 1, 2, 2.5, 5, 10 })
        {
            if (factor * magnitude >= raw)
            {
                return factor * magnitude;
            }
        }

        return 10 * magnitude;
    }

    /// <summary>Opis świecy u góry: data, OHLC, zmiana względem poprzedniego zamknięcia, wolumen, wartości SMA.</summary>
    private void DrawInfo(DrawingContext dc, IReadOnlyList<Bar> bars, int index, CandleChartAppearance style,
        IReadOnlyList<(MovingAverageLine Line, decimal?[] Values)> averages, double plotRight,
        IReadOnlyList<CandleEventMarker>? events = null, InsiderDay? insiders = null)
    {
        var bar = bars[index];
        var change = index > 0 && bars[index - 1].Close != 0
            ? (bar.Close - bars[index - 1].Close) / bars[index - 1].Close * 100m
            : (decimal?)null;

        var x = 8.0;
        void Part(string text, Brush brush, double gap = 14)
        {
            var formatted = CreateText(text, 12, brush, MonoTypeface);
            if (x + formatted.Width > plotRight)
            {
                return; // brak miejsca – reszta opisu się nie mieści
            }

            dc.DrawText(formatted, new Point(x, (InfoHeight - formatted.Height) / 2));
            x += formatted.Width + gap;
        }

        var color = bar.Close >= bar.Open ? style.UpBrush : style.DownBrush;
        Part(FormatDate(bar.Time, Interval), TextBrush, 18);
        Part($"O {FormatPrice(bar.Open)}", color);
        Part($"H {FormatPrice(bar.High)}", color);
        Part($"L {FormatPrice(bar.Low)}", color);
        Part($"C {FormatPrice(bar.Close)}", color);
        if (change is { } c)
        {
            Part((c >= 0 ? "+" : "−") + Math.Abs(c).ToString("0.00", CultureInfo.CurrentCulture) + "%", c >= 0 ? style.UpBrush : style.DownBrush);
        }

        if (bar.Volume > 0)
        {
            Part($"Wol {bar.Volume.ToString("N0", CultureInfo.CurrentCulture)}", DimTextBrush, 18);
        }

        foreach (var (line, values) in averages)
        {
            Part($"{line.Label} {(values[index] is { } v ? FormatPrice(RoundToTick(v)) : "–")}", line.Brush);
        }

        if (events is { Count: > 0 })
        {
            Part("⚑ " + string.Join(" · ", events.Select(e => e.Text)), events.Any(e => e.IsSpecial) ? SpecialMarkerBrush : MarkerBrush);
        }

        if (insiders is { } d)
        {
            if (d.BuyCount > 0)
            {
                Part($"▲ insiderzy kupno {d.BuyCount} ({FormatMoney(d.BuyValue)})", InsiderBuyBrush);
            }

            if (d.SellCount > 0)
            {
                var planned = d.PlannedSellValue > 0 ? $", plan 10b5-1 {FormatMoney(d.PlannedSellValue)}" : "";
                Part($"▼ insiderzy sprzedaż {d.SellCount} ({FormatMoney(d.SellValue)}{planned})", InsiderSellBrush);
            }
        }
    }

    // =====================================================================
    // Insiderzy (formularze 4 SEC)
    // =====================================================================

    private static readonly Brush InsiderBuyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3F, 0xD0, 0x6A)));
    private static readonly Brush InsiderSellBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x5C)));
    private static readonly Pen InsiderBuyPen = Frozen(new Pen(InsiderBuyBrush, 1.3));
    private static readonly Pen InsiderSellPen = Frozen(new Pen(InsiderSellBrush, 1.3));
    private static readonly Pen InsiderEdgePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x12, 0x16)), 1));

    /// <summary>Kwota w USD skrótowo: „850 tys. $”, „12,4 mln $”, „1,2 mld $”.</summary>
    private static string FormatMoney(double value) => Math.Abs(value) switch
    {
        >= 1e9 => (value / 1e9).ToString("0.0", CultureInfo.CurrentCulture) + " mld $",
        >= 1e6 => (value / 1e6).ToString("0.0", CultureInfo.CurrentCulture) + " mln $",
        _ => (value / 1e3).ToString("0", CultureInfo.CurrentCulture) + " tys. $",
    };

    /// <summary>Dni transakcji zsumowane na świecę (tydzień / miesiąc zbiera kilka dni).</summary>
    private Dictionary<int, InsiderDay> InsidersByBar(IReadOnlyList<Bar> bars, int first, int last)
    {
        var result = new Dictionary<int, InsiderDay>();
        if (InsiderMarkers is not { Count: > 0 } days || Interval.IsIntraday())
        {
            return result;
        }

        foreach (var day in days)
        {
            if (MarketProfile.Core.Calendar.CalendarBarIndex.Find(bars, Interval, default, day.Date, allDay: true) is { } i &&
                i >= first && i <= last)
            {
                result[i] = result.TryGetValue(i, out var sum)
                    ? new InsiderDay(sum.Date, sum.BuyCount + day.BuyCount, sum.BuyValue + day.BuyValue,
                        sum.SellCount + day.SellCount, sum.SellValue + day.SellValue, sum.PlannedSellValue + day.PlannedSellValue)
                    : day;
            }
        }

        return result;
    }

    /// <summary>
    /// Kupno – zielony ▲ pod dołkiem świecy, sprzedaż – czerwony ▼ nad szczytem. Wielkość rośnie z wartością (log10, 1 tys. –
    /// 1 mld $); sprzedaż wyłącznie z planów 10b5-1 – sam obrys (zaplanowana z góry, słabszy sygnał).
    /// </summary>
    private void DrawInsiderMarkers(DrawingContext dc, IReadOnlyList<Bar> bars, Dictionary<int, InsiderDay> byBar, Func<decimal, double> priceY)
    {
        if (byBar.Count == 0)
        {
            return;
        }

        double Size(double value) => Math.Clamp(4 + (Math.Log10(Math.Max(value, 1e3)) - 3) * 1.0, 4, 10) * Math.Clamp(_slot / 8, 0.7, 1.2);

        foreach (var (i, d) in byBar)
        {
            var x = Math.Round(XOf(i)) + 0.5;
            if (d.BuyCount > 0)
            {
                var s = Size(d.BuyValue);
                var tip = priceY(bars[i].Low) + 3;
                dc.DrawGeometry(InsiderBuyBrush, InsiderEdgePen, Triangle(x, tip, s, up: true));
            }

            if (d.SellCount > 0)
            {
                var s = Size(d.SellValue);
                var tip = priceY(bars[i].High) - 3;
                dc.DrawGeometry(d.OnlyPlannedSells ? null : InsiderSellBrush, d.OnlyPlannedSells ? InsiderSellPen : InsiderEdgePen,
                    Triangle(x, tip, s, up: false));
            }
        }
    }

    /// <summary>Trójkąt o wierzchołku w (x, tip): ▲ (up) – podstawa niżej, ▼ – podstawa wyżej.</summary>
    private static StreamGeometry Triangle(double x, double tip, double size, bool up)
    {
        var g = new StreamGeometry();
        var baseY = up ? tip + size * 1.6 : tip - size * 1.6;
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(x, tip), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x - size, baseY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x + size, baseY), isStroked: true, isSmoothJoin: false);
        }

        g.Freeze();
        return g;
    }

    // =====================================================================
    // Wydarzenia kalendarza
    // =====================================================================

    private static readonly Brush StarFullBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F)));
    private static readonly Brush StarEmptyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x6B, 0x73, 0x80)));

    /// <summary>Opis wydarzenia „★★☆ tytuł” – pełne gwiazdki złote, puste szare (jak na wykresie TPO).</summary>
    private FormattedText StarredMarkerText(CandleEventMarker marker)
    {
        if (marker.IsSpecial)
        {
            // Szczególnie ważne (★★★★) – cały opis w kolorze wagi szczególnej, pogrubiony.
            var special = CreateText(marker.Text, 11, SpecialMarkerBrush, UiTypeface);
            special.SetFontWeight(FontWeights.Bold);
            return special;
        }

        var text = CreateText(marker.Text, 11, MarkerBrush, UiTypeface);
        if (marker.Importance > 0)
        {
            var full = Math.Min(3, marker.Importance);
            text.SetForegroundBrush(StarFullBrush, 0, full);
            text.SetForegroundBrush(StarEmptyBrush, full, 3 - full);
            text.SetFontWeight(FontWeights.Bold, 0, 3);
        }

        return text;
    }

    private static readonly Brush MarkerLabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0x14, 0x17, 0x1C)));

    /// <summary>Krycie linii wydarzeń – leżą pod świecami i nie powinny ich przytłaczać.</summary>
    private const double MarkerLineOpacity = 0.45;

    private (Brush? Brush, Brush? Special, Pen? Pen, Pen? SpecialPen) _markerPens;

    /// <summary>Półprzezroczyste przerywane pióra linii wydarzeń (zwykłej i szczególnie ważnej), budowane przy zmianie koloru.</summary>
    private (Pen Pen, Pen SpecialPen) MarkerPens()
    {
        if (_markerPens.Pen is not { } pen || _markerPens.SpecialPen is not { } special ||
            !ReferenceEquals(_markerPens.Brush, MarkerBrush) || !ReferenceEquals(_markerPens.Special, SpecialMarkerBrush))
        {
            pen = Frozen(new Pen(Translucent(MarkerBrush), 1) { DashStyle = DashStyles.Dash });
            special = Frozen(new Pen(Translucent(SpecialMarkerBrush), 2) { DashStyle = DashStyles.Dash });
            _markerPens = (MarkerBrush, SpecialMarkerBrush, pen, special);
        }

        return (pen, special);

        static Brush Translucent(Brush brush)
        {
            var copy = brush.CloneCurrentValue();
            copy.Opacity = brush.Opacity * MarkerLineOpacity;
            copy.Freeze();
            return copy;
        }
    }

    /// <summary>Wydarzenia przypisane do widocznych świec (indeks świecy → wydarzenia).</summary>
    private Dictionary<int, List<CandleEventMarker>> MarkersByBar(IReadOnlyList<Bar> bars, int first, int last)
    {
        var result = new Dictionary<int, List<CandleEventMarker>>();
        if (EventMarkers is not { Count: > 0 } markers)
        {
            return result;
        }

        foreach (var marker in markers)
        {
            if (MarketProfile.Core.Calendar.CalendarBarIndex.Find(bars, Interval, marker.Time, marker.EtDate, marker.AllDay) is { } i &&
                i >= first && i <= last)
            {
                if (!result.TryGetValue(i, out var list))
                {
                    result[i] = list = [];
                }

                list.Add(marker);
            }
        }

        return result;
    }

    /// <summary>Przerywana pionowa linia przy świecy wydarzenia i opisy (jeden pod drugim) u góry obszaru cen.</summary>
    private void DrawEventMarkers(DrawingContext dc, Dictionary<int, List<CandleEventMarker>> markersByBar,
        double plotTop, double plotBottom, double plotRight)
    {
        if (markersByBar.Count == 0)
        {
            return;
        }

        var (pen, specialPen) = MarkerPens();
        var showLabels = _slot >= 3; // przy bardzo gęstych świecach same linie (opis – w pasku u góry po najechaniu)
        dc.PushClip(new RectangleGeometry(new Rect(0, plotTop, plotRight, Math.Max(0, plotBottom - plotTop))));

        // Opisy pionowo wzdłuż linii (z góry na dół), tuż po jej prawej stronie. Gdy opis nachodziłby na opis sąsiedniej
        // świecy (kolejne dni), zaczyna się niżej – pod tamtym; gdy nie mieści się do dołu – sama linia.
        var placed = new List<Rect>();
        foreach (var (index, events) in markersByBar.OrderBy(p => p.Key))
        {
            var x = Math.Round(XOf(index)) + 0.5;
            dc.DrawLine(events.Any(e => e.IsSpecial) ? specialPen : pen, new Point(x, plotTop), new Point(x, plotBottom));
            if (!showLabels)
            {
                continue;
            }

            var column = x + 2;
            foreach (var e in events)
            {
                var text = StarredMarkerText(e);
                var box = new Rect(column, plotTop + 4, text.Height + 2, text.Width + 4);
                for (var guard = 0; guard < 50; guard++)
                {
                    var hit = placed.FirstOrDefault(r => r.IntersectsWith(box));
                    if (hit == default)
                    {
                        break;
                    }

                    box.Y = hit.Bottom + 6;
                }

                if (box.Bottom > plotBottom - 2)
                {
                    continue;
                }

                placed.Add(box);
                dc.DrawRoundedRectangle(MarkerLabelBackground, null, box, 3, 3);
                // Obrót o 90° wokół (px, y): tekst biegnie w dół, jego wysokość – w lewo od px.
                var px = box.Right - 1;
                var y = box.Top + 2;
                dc.PushTransform(new RotateTransform(90, px, y));
                dc.DrawText(text, new Point(px, y));
                dc.Pop();
                column = box.Right + 2; // kilka wydarzeń przy jednej świecy – kolumny obok siebie
            }
        }

        dc.Pop();
    }

    private decimal RoundToTick(decimal price) =>
        TickSize > 0 ? Math.Round(price / TickSize, MidpointRounding.AwayFromZero) * TickSize : price;

    private string FormatDate(DateTimeOffset time, BarInterval interval) => CandleDateAxis.FormatDate(time, interval, DisplayTimeZone);

    private void DrawAxisLabel(DrawingContext dc, double plotRight, double y, string text, Brush background, Brush? foreground = null)
    {
        var formatted = CreateText(text, 11, foreground ?? Brushes.Black, UiTypeface);
        dc.DrawRectangle(background, null, new Rect(plotRight + 2, y - formatted.Height / 2 - 1, AxisWidth - 4, formatted.Height + 2));
        dc.DrawText(formatted, new Point(plotRight + 8, y - formatted.Height / 2));
    }

    // =====================================================================
    // Indeks świecy <-> x, cena <-> y
    // =====================================================================

    /// <summary>Środek świecy o indeksie <paramref name="index"/>.</summary>
    private double XOf(double index) => PlotRight - (_endIndex - index) * _slot;

    /// <summary>Indeks (ułamkowy) świecy w punkcie x.</summary>
    private double IndexAt(double x) => _endIndex - (PlotRight - x) / _slot;

    /// <summary>Cena w punkcie y (według ostatniego rysowania).</summary>
    private double PriceAt(double y) =>
        _shownTop - (y - _plotTop) / Math.Max(1, _priceBottom - _plotTop) * (_shownTop - _shownBottom);

    /// <summary>Lewa krawędź i szerokość korpusu świecy (ok. 70% miejsca, co najmniej 1 px).</summary>
    private (double X, double Width) BodySpan(int index)
    {
        var width = Math.Max(1, Math.Floor(_slot * 0.7));
        if (width >= 3 && (int)width % 2 == 0)
        {
            width -= 1; // nieparzysta szerokość – knot dokładnie na środku
        }

        return (Math.Round(XOf(index)) + 0.5 - width / 2, width);
    }

    // =====================================================================
    // Skalowanie
    // =====================================================================

    /// <summary>Zmiana szerokości świec; świeca w punkcie <paramref name="x"/> zostaje w miejscu.</summary>
    private void ZoomHorizontal(double factor, double x)
    {
        if (Bars is not { Count: > 0 } bars)
        {
            return;
        }

        x = Math.Min(x, PlotRight);
        var anchor = IndexAt(x);
        var slot = Math.Clamp(_slot * factor, MinSlot, MaxSlot);
        if (slot == _slot)
        {
            return;
        }

        _slot = slot;
        if (!_pinned)
        {
            _endIndex = ClampEnd(anchor + (PlotRight - x) / _slot, bars.Count);
        }

        InvalidateVisual();
    }

    /// <summary>Zmiana skali pionowej (przejście na skalę ręczną); cena w punkcie <paramref name="y"/> zostaje w miejscu.</summary>
    private void ZoomVertical(double factor, double y)
    {
        var anchor = PriceAt(y);
        _top = anchor + (_shownTop - anchor) * factor;
        _bottom = anchor - (anchor - _shownBottom) * factor;
        _manualScale = true;
        InvalidateVisual();
    }

    // =====================================================================
    // Mysz
    // =====================================================================

    private bool OverPriceAxis(Point p) => p.X >= PlotRight && p.Y >= InfoHeight && p.Y <= ActualHeight - DateAxisHeight;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var position = e.GetPosition(this);

        if (e.ClickCount == 2)
        {
            // 2× klik na osi cen – skala automatyczna; na wykresie – najnowsze świece.
            if (OverPriceAxis(position))
            {
                AutoScale();
            }
            else
            {
                FitLatest();
            }

            e.Handled = true;
            return;
        }

        if (OverMarginGrip(position))
        {
            // Znacznik końca wykresu: przeciąganie ustawia wolne miejsce za najnowszą świecą.
            _drag = DragMode.Margin;
            _dragMargin = RightMarginPercent;
            _pinned = true;
            CaptureMouse();
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        _drag = OverPriceAxis(position) ? DragMode.Axis : DragMode.Pan;
        _dragStart = position;
        _dragEndIndex = _endIndex;
        (_dragTop, _dragBottom) = (_shownTop, _shownBottom);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var position = e.GetPosition(this);
        var moved = _mouse != position;
        _mouse = position;
        var marginHover = _drag == DragMode.None && OverMarginGrip(position);
        var marginHoverChanged = marginHover != _marginHover;
        _marginHover = marginHover;
        Cursor = _drag == DragMode.Margin || _marginHover ? Cursors.SizeWE
            : _drag == DragMode.Axis || (_drag == DragMode.None && OverPriceAxis(position)) ? Cursors.SizeNS
            : null;

        if (_drag == DragMode.Margin)
        {
            var plotRight = Math.Max(1, PlotRight);
            _dragMargin = Math.Clamp((plotRight - position.X) / plotRight * 100, 0, MaxRightMargin);
            _pinned = true;
            InvalidateVisual();
            return;
        }

        if (_drag == DragMode.Pan && Bars is { Count: > 0 } bars)
        {
            var dx = position.X - _dragStart.X;
            if (Math.Abs(dx) >= 1)
            {
                _pinned = false;
                _endIndex = ClampEnd(_dragEndIndex - dx / _slot, bars.Count);
            }

            // Przy ręcznej skali przeciąganie przesuwa też w pionie.
            if (_manualScale)
            {
                var shift = (position.Y - _dragStart.Y) / Math.Max(1, _priceBottom - _plotTop) * (_dragTop - _dragBottom);
                _top = _dragTop + shift;
                _bottom = _dragBottom + shift;
            }
        }
        else if (_drag == DragMode.None && !marginHoverChanged)
        {
            // Sam ruch kursora – tylko krzyż i opis świecy. Zdarzenia bez zmiany położenia (WPF wysyła je np. po
            // przerysowaniu) niczego nie zmieniają – bez nich warstwa nie jest przerysowywana w kółko.
            if (moved)
            {
                UpdateHoverLayer();
            }

            return;
        }
        else if (_drag == DragMode.Axis)
        {
            // Oś cen: w dół – większy zakres cen (oddalenie), w górę – mniejszy (przybliżenie); środek zostaje.
            var factor = Math.Exp((position.Y - _dragStart.Y) * 0.008);
            var middle = (_dragTop + _dragBottom) / 2;
            var half = (_dragTop - _dragBottom) / 2 * factor;
            _top = middle + half;
            _bottom = middle - half;
            _manualScale = true;
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag == DragMode.None)
        {
            return;
        }

        var wasPan = _drag == DragMode.Pan;
        if (_drag == DragMode.Margin)
        {
            // Wartość do właściwości (i przez binding do ustawień) – raz, po puszczeniu myszy.
            var margin = Math.Round(_dragMargin);
            _drag = DragMode.None;
            ReleaseMouseCapture();
            SetCurrentValue(RightMarginPercentProperty, margin);
            InvalidateVisual();
            return;
        }

        _drag = DragMode.None;
        ReleaseMouseCapture();
        if (wasPan && Bars is { Count: > 0 } bars && _endIndex >= bars.Count - 1 + RightPadSlots - 0.5)
        {
            _pinned = true; // przeciągnięte z powrotem do najnowszych świec
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null;
        if (_marginHover)
        {
            _marginHover = false;
            InvalidateVisual(); // znacznik końca wykresu wraca do zwykłego wyglądu
            return;
        }

        UpdateHoverLayer();
    }

    /// <summary>
    /// Kółko: szerokość świec wokół kursora. Shift+kółko albo kółko nad osią cen: skala pionowa wokół ceny pod kursorem.
    /// </summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Bars is not { Count: > 0 })
        {
            return;
        }

        var position = e.GetPosition(this);
        if (OverPriceAxis(position) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            ZoomVertical(e.Delta > 0 ? 1 / ZoomStep : ZoomStep, Math.Clamp(position.Y, _plotTop, _priceBottom));
        }
        else
        {
            ZoomHorizontal(e.Delta > 0 ? ZoomStep : 1 / ZoomStep, position.X);
        }

        e.Handled = true;
    }

    /// <summary>Ogranicza przesunięcie: co najmniej kilka świec widocznych, nie dalej niż wolne miejsce za najnowszą.</summary>
    private double ClampEnd(double end, int count)
    {
        var visible = PlotRight / _slot;
        return Math.Clamp(end, Math.Min(visible * 0.3, count - 1), count - 1 + RightPadSlots);
    }

    // =====================================================================
    // Pomocnicze
    // =====================================================================

    private string FormatPrice(decimal price) => PriceFormat.Format(price, TickSize);

    private FormattedText CreateText(string text, double size, Brush brush, Typeface typeface) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
