using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.Controls;

/// <summary>
/// Seria na wykresie liniowym: nazwa (formuła), kolor i punkty w kolejności czasu; <paramref name="Area"/> – wypełnienie
/// od zera (zielone powyżej, czerwone poniżej), np. spread na podwykresie.
/// </summary>
public sealed record SeriesLine(string Name, Color Color, IReadOnlyList<SeriesPoint> Points, bool Area = false);

/// <summary>Kropka na wykresie: seria (nazwa = formuła), chwila punktu i interwał przy zaznaczeniu, kolor, promień (px).</summary>
public sealed record ChartMarker(Guid Id, string Expression, DateTimeOffset Time, BarInterval Interval, Color Color, double Radius);

/// <summary>Pionowa linia (znacznik czasu): chwila i interwał przy dodaniu, kolor (z kryciem w kanale alfa), grubość, rodzaj.</summary>
public sealed record ChartTimeLine(Guid Id, DateTimeOffset Time, BarInterval Interval, Color Color, double Thickness, VolatilityLineStyle Style);

/// <summary>Pozioma linia na wykresie (<paramref name="Sub"/> = false) albo podwykresie: wartość, kolor (z kryciem), grubość, rodzaj.</summary>
public sealed record ChartPriceLine(Guid Id, bool Sub, double Value, Color Color, double Thickness, VolatilityLineStyle Style);

/// <summary>Rodzaj elementu zaznaczonego przez użytkownika.</summary>
public enum ChartItemKind
{
    Marker,
    TimeLine,
    PriceLine,
}

/// <summary>Ctrl+klik albo menu: nowa kropka na serii <see cref="Expression"/> w chwili <see cref="Time"/>.</summary>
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

/// <summary>Shift+klik albo menu: nowa pionowa linia w chwili <see cref="Time"/>.</summary>
public sealed class TimeLineAddEventArgs(DateTimeOffset time, BarInterval interval) : EventArgs
{
    public DateTimeOffset Time { get; } = time;
    public BarInterval Interval { get; } = interval;
}

/// <summary>Menu: nowa pozioma linia na wartości <see cref="Value"/> w panelu głównym albo podwykresie.</summary>
public sealed class PriceLineAddEventArgs(bool sub, double value) : EventArgs
{
    public bool Sub { get; } = sub;
    public double Value { get; } = value;
}

/// <summary>Wybór (Id) albo odznaczenie (null) elementu danego rodzaju; także „Usuń” z menu.</summary>
public sealed class ChartItemEventArgs(ChartItemKind kind, Guid? id) : EventArgs
{
    public ChartItemKind Kind { get; } = kind;
    public Guid? Id { get; } = id;
}

/// <summary>
/// Linia przeciągnięta (przesunięcie) albo – z Ctrl / z menu „Kopiuj” – skopiowana w nowe miejsce (<see cref="Copy"/>).
/// Pionowa: <see cref="Time"/>, pozioma: <see cref="Value"/>.
/// </summary>
public sealed class LineChangeEventArgs(ChartItemKind kind, Guid id, DateTimeOffset time, double value, bool copy) : EventArgs
{
    public ChartItemKind Kind { get; } = kind;
    public Guid Id { get; } = id;
    public DateTimeOffset Time { get; } = time;
    public double Value { get; } = value;
    public bool Copy { get; } = copy;
}

/// <summary>
/// Wykres liniowy kilku serii (zakładka „Analizy”) rysowany w <see cref="OnRender"/>, w stylu wykresu świecowego:
///  - oś X – kolejne chwile z danych (połączenie czasów serii i wskaźników; weekendy i noce bez przerw, jak świece),
///  - panel główny: oś wartości wspólna albo – w trybie <see cref="Normalized"/> – % zmiany od pierwszego widocznego punktu,
///  - opcjonalny podwykres (<see cref="ShowSubChart"/>) ze wskaźnikami (<see cref="SubLines"/>) i poziomami odniesienia –
///    ta sama oś czasu, więc zoom, przesuwanie i kursor działają na obu panelach; granicę paneli można przeciągać,
///  - kursor: linia pionowa przez oba panele (data na osi) i pozioma w panelu pod myszą (wartość na osi),
///  - zaznaczenia użytkownika: kropki (Ctrl+klik), linie pionowe (Shift+klik) i poziome (menu podręczne);
///    przeciągnięcie linii – przesunięcie, Ctrl+przeciągnięcie – kopia (oryginał zostaje),
///  - prawy przycisk – menu: dodaj linię pionową / poziomą / punkt, edytuj, kopiuj, usuń,
///  - kółko myszy – zoom poziomy wokół kursora, przeciągnięcie tła – przesuwanie, 2× klik – cały zakres.
/// Kontrolka niczego nie zmienia sama – zgłasza zdarzenia, a obsługuje je model widoku.
/// </summary>
public sealed class SeriesChartControl : FrameworkElement
{
    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<SeriesLine>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SeriesChartControl)d).OnDataChanged()));

    /// <summary>Serie panelu głównego.</summary>
    public IReadOnlyList<SeriesLine>? Lines
    {
        get => (IReadOnlyList<SeriesLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    public static readonly DependencyProperty SubLinesProperty = DependencyProperty.Register(
        nameof(SubLines), typeof(IReadOnlyList<SeriesLine>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SeriesChartControl)d).OnDataChanged()));

    /// <summary>Wskaźniki podwykresu.</summary>
    public IReadOnlyList<SeriesLine>? SubLines
    {
        get => (IReadOnlyList<SeriesLine>?)GetValue(SubLinesProperty);
        set => SetValue(SubLinesProperty, value);
    }

    public static readonly DependencyProperty SubLevelsProperty = DependencyProperty.Register(
        nameof(SubLevels), typeof(IReadOnlyList<double>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Poziomy odniesienia podwykresu (linie przerywane), np. 30 i 70.</summary>
    public IReadOnlyList<double>? SubLevels
    {
        get => (IReadOnlyList<double>?)GetValue(SubLevelsProperty);
        set => SetValue(SubLevelsProperty, value);
    }

    public static readonly DependencyProperty ShowSubChartProperty = DependencyProperty.Register(
        nameof(ShowSubChart), typeof(bool), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Czy pokazywać podwykres pod panelem głównym.</summary>
    public bool ShowSubChart
    {
        get => (bool)GetValue(ShowSubChartProperty);
        set => SetValue(ShowSubChartProperty, value);
    }

    public static readonly DependencyProperty SubHeightPercentProperty = DependencyProperty.Register(
        nameof(SubHeightPercent), typeof(double), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(30.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Wysokość podwykresu w % obszaru wykresu (przeciąganie granicy paneli).</summary>
    public double SubHeightPercent
    {
        get => (double)GetValue(SubHeightPercentProperty);
        set => SetValue(SubHeightPercentProperty, value);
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

    /// <summary>Panel główny: wartości jako % zmiany od pierwszego widocznego punktu serii (false – wspólna oś wartości).</summary>
    public bool Normalized
    {
        get => (bool)GetValue(NormalizedProperty);
        set => SetValue(NormalizedProperty, value);
    }

    public static readonly DependencyProperty SubNormalizedProperty = DependencyProperty.Register(
        nameof(SubNormalized), typeof(bool), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Podwykres: wartości wskaźników jako % zmiany od pierwszego widocznego punktu (poziom odniesienia – 0).</summary>
    public bool SubNormalized
    {
        get => (bool)GetValue(SubNormalizedProperty);
        set => SetValue(SubNormalizedProperty, value);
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

    public static readonly DependencyProperty TimeLinesProperty = DependencyProperty.Register(
        nameof(TimeLines), typeof(IReadOnlyList<ChartTimeLine>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Pionowe linie (znaczniki czasu) – przez oba panele.</summary>
    public IReadOnlyList<ChartTimeLine>? TimeLines
    {
        get => (IReadOnlyList<ChartTimeLine>?)GetValue(TimeLinesProperty);
        set => SetValue(TimeLinesProperty, value);
    }

    public static readonly DependencyProperty SelectedTimeLineIdProperty = DependencyProperty.Register(
        nameof(SelectedTimeLineId), typeof(Guid?), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wybrana pionowa linia (podświetlona).</summary>
    public Guid? SelectedTimeLineId
    {
        get => (Guid?)GetValue(SelectedTimeLineIdProperty);
        set => SetValue(SelectedTimeLineIdProperty, value);
    }

    public static readonly DependencyProperty PriceLinesProperty = DependencyProperty.Register(
        nameof(PriceLines), typeof(IReadOnlyList<ChartPriceLine>), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Poziome linie (wykres i podwykres).</summary>
    public IReadOnlyList<ChartPriceLine>? PriceLines
    {
        get => (IReadOnlyList<ChartPriceLine>?)GetValue(PriceLinesProperty);
        set => SetValue(PriceLinesProperty, value);
    }

    public static readonly DependencyProperty SelectedPriceLineIdProperty = DependencyProperty.Register(
        nameof(SelectedPriceLineId), typeof(Guid?), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Wybrana pozioma linia (podświetlona).</summary>
    public Guid? SelectedPriceLineId
    {
        get => (Guid?)GetValue(SelectedPriceLineIdProperty);
        set => SetValue(SelectedPriceLineIdProperty, value);
    }

    public static readonly DependencyProperty SubDropHighlightProperty = DependencyProperty.Register(
        nameof(SubDropHighlight), typeof(bool), typeof(SeriesChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Nad podwykresem jest przeciągana seria (obramowanie i podpowiedź „Upuść – dodaj wskaźnik”).</summary>
    public bool SubDropHighlight
    {
        get => (bool)GetValue(SubDropHighlightProperty);
        set => SetValue(SubDropHighlightProperty, value);
    }

    /// <summary>Czy punkt (we współrzędnych kontrolki) leży na widocznym podwykresie (wg ostatniego rysowania).</summary>
    public bool IsInSubChart(Point position) =>
        SubVisible && _subTop < _areaBottom && position.Y >= _subTop && position.Y <= _areaBottom + DateAxisHeight;

    /// <summary>Ctrl+klik albo menu – prośba o nową kropkę.</summary>
    public event EventHandler<MarkerAddEventArgs>? MarkerAddRequested;

    /// <summary>Klik na kropce albo obok (odznaczenie).</summary>
    public event EventHandler<MarkerSelectEventArgs>? MarkerSelected;

    /// <summary>Shift+klik albo menu – prośba o nową pionową linię.</summary>
    public event EventHandler<TimeLineAddEventArgs>? TimeLineAddRequested;

    /// <summary>Menu – prośba o nową poziomą linię.</summary>
    public event EventHandler<PriceLineAddEventArgs>? PriceLineAddRequested;

    /// <summary>Klik na linii (pionowej albo poziomej) albo obok (odznaczenie, Id = null).</summary>
    public event EventHandler<ChartItemEventArgs>? LineSelected;

    /// <summary>Linia przeciągnięta albo skopiowana (Ctrl+przeciągnięcie, menu „Kopiuj linię”).</summary>
    public event EventHandler<LineChangeEventArgs>? LineChanged;

    /// <summary>Menu „Usuń” na kropce albo linii.</summary>
    public event EventHandler<ChartItemEventArgs>? DeleteRequested;

    /// <summary>Skala panelu z ostatniego rysowania: Y ↔ wartość.</summary>
    private readonly record struct PaneScale(double Top, double Bottom, double Low, double High)
    {
        public double Y(double value) => Top + (High - value) / (High - Low) * (Bottom - Top);

        public double Value(double y) => High - (y - Top) / (Bottom - Top) * (High - Low);

        public bool Contains(double y) => y >= Top && y <= Bottom;
    }

    /// <summary>Przeciągana linia: rodzaj, Id, panel (pozioma), kopia (Ctrl), bieżące położenie (indeks osi czasu albo wartość).</summary>
    private sealed class LineDrag
    {
        public required ChartItemKind Kind { get; init; }
        public required Guid Id { get; init; }
        public bool Sub { get; init; }
        public bool Copy { get; set; }
        public bool Moved { get; set; }
        public Point Start { get; init; }
        public int Index { get; set; }
        public double Value { get; set; }
    }

    private static readonly TimeZoneInfo NewYork = Instrument.AnalysisIndices[0].Instrument.TimeZone;
    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
    private static readonly Brush DimTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94)));
    private static readonly Brush LegendBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x14, 0x17, 0x1C)));
    private static readonly Brush CrosshairLabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6A)));
    private static readonly Brush SplitterBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29)));
    private static readonly Brush AreaUpBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0x30, 0xC0, 0x70)));
    private static readonly Brush AreaDownBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0xE0, 0x50, 0x50)));
    private static readonly Brush DarkTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2E)), 1));
    private static readonly Pen SeparatorPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x3A)), 1));
    private static readonly Pen ZeroPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0x58, 0x64)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen LevelPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x7A, 0x84, 0x92)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen CrosshairPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x70, 0x78, 0x84)), 1) { DashStyle = DashStyles.Dot });
    private static readonly Pen MarkerOutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)), 1.5));
    private static readonly Pen SelectedRingPen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Pen DropPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x7A, 0x95, 0xB8)), 2) { DashStyle = DashStyles.Dash });
    private static readonly Brush DropFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x7A, 0x95, 0xB8)));
    private static readonly Typeface UiTypeface = new("Segoe UI");

    private const double AxisWidth = 64;
    private const double DateAxisHeight = 18;
    private const double TopMargin = 6;
    private const double LegendHeight = 18;
    private const double SplitterHeight = 6;
    private const double LineHitDistance = 4;

    // Wspólna oś czasu (połączenie czasów serii i wskaźników) i wartości w jej punktach (NaN – brak punktu).
    private DateTimeOffset[] _times = [];
    private double[][] _values = [];
    private double[][] _subValues = [];
    private double[][] _subShown = [];   // wartości podwykresu na ekranie (w trybie % – przeliczone)
    private IReadOnlyList<Bar> _axisBars = [];

    private double _slot;            // px na punkt (0 – dopasuj cały zakres)
    private double _endIndex;        // indeks (ułamkowy) przy prawej krawędzi obszaru wykresu
    private int? _hover;
    private Point? _mouse;
    private Point? _dragFrom;
    private double _dragEndIndex;
    private bool _dragMoved;
    private bool _splitterDrag;
    private LineDrag? _lineDrag;

    // Ręczna skala Y paneli (null – auto-skala): kółko nad osią Y. „A” na osi albo 2× klik na osi – powrót do auto.
    private (double Low, double High)? _mainManual;
    private (double Low, double High)? _subManual;
    private Rect _mainAutoButton = Rect.Empty;
    private Rect _subAutoButton = Rect.Empty;

    // Z ostatniego rysowania: trafienia myszą (kropki, linie), wartości i skale paneli, granice paneli.
    private readonly List<(Guid Id, Point Center, double Radius)> _markerHits = [];
    private readonly List<(Guid Id, double X)> _timeLineHits = [];
    private readonly List<(Guid Id, bool Sub, double Y)> _priceLineHits = [];
    private double[][] _shown = [];
    private PaneScale? _mainScale;
    private PaneScale? _subScale;
    private double _mainBottom;
    private double _subTop;
    private double _areaTop;
    private double _areaBottom;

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

    private void OnDataChanged()
    {
        var lines = Lines ?? [];
        var subLines = SubLines ?? [];
        var previousCount = _times.Length;
        _times = [.. lines.Concat(subLines).SelectMany(l => l.Points).Select(p => p.Time).Distinct().Order()];
        var position = new Dictionary<DateTimeOffset, int>(_times.Length);
        for (var i = 0; i < _times.Length; i++)
        {
            position[_times[i]] = i;
        }

        double[][] Align(IReadOnlyList<SeriesLine> source)
        {
            var result = new double[source.Count][];
            for (var s = 0; s < source.Count; s++)
            {
                var values = new double[_times.Length];
                Array.Fill(values, double.NaN);
                foreach (var p in source[s].Points)
                {
                    values[position[p.Time]] = p.Value;
                }

                result[s] = values;
            }

            return result;
        }

        _values = Align(lines);
        _subValues = Align(subLines);
        _axisBars = [.. _times.Select(t => new Bar(t, 0, 0, 0, 0, 0))];

        // Nowe dane (inna liczba punktów) – cały zakres; te same punkty (np. zmiana koloru) – widok zostaje.
        if (_times.Length != previousCount || _slot <= 0)
        {
            FitAll();
        }
    }

    /// <summary>Cały zakres danych na szerokości wykresu.</summary>
    public void FitAll()
    {
        _mainManual = null;
        _subManual = null;
        _slot = 0;
        _endIndex = _times.Length - 1 + 0.5;
        InvalidateVisual();
    }

    private double PlotRight => Math.Max(10, ActualWidth - AxisWidth);

    private double Slot => _slot > 0 ? _slot : PlotRight / Math.Max(1, _times.Length);

    private double XOf(double index) => PlotRight - (_endIndex - index) * Slot;

    private double IndexAt(double x) => _endIndex - (PlotRight - x) / Slot;

    private int ClampedIndexAt(double x) => Math.Clamp((int)Math.Round(IndexAt(x)), 0, Math.Max(0, _times.Length - 1));

    private bool SubVisible => ShowSubChart && ActualHeight > 140;

    /// <summary>Panel pod punktem (false – główny, true – podwykres, null – poza panelami).</summary>
    private bool? PaneAt(Point position)
    {
        if (position.X > PlotRight)
        {
            return null;
        }

        if (_mainScale is { } main && main.Contains(position.Y))
        {
            return false;
        }

        return SubVisible && _subScale is { } sub && sub.Contains(position.Y) ? true : null;
    }

    private PaneScale? ScaleOf(bool sub) => sub ? _subScale : _mainScale;

    /// <summary>Panel na wysokości Y (bez względu na X – także na osi wartości).</summary>
    private bool? PaneAtY(double y) =>
        _mainScale is { } main && main.Contains(y) ? false
        : SubVisible && _subScale is { } sub && sub.Contains(y) ? true
        : null;

    private (double Low, double High)? ManualOf(bool sub) => sub ? _subManual : _mainManual;

    private void SetManual(bool sub, (double Low, double High)? range)
    {
        if (sub)
        {
            _subManual = range;
        }
        else
        {
            _mainManual = range;
        }

        InvalidateVisual();
    }

    /// <summary>Etykieta „A” w górnym rogu osi panelu z ręczną skalą – klik przywraca auto-skalę.</summary>
    private Rect DrawAutoButton(PaneScale scale, DrawingContext dc, double plotRight)
    {
        var box = new Rect(plotRight + AxisWidth - 18, scale.Top + 2, 15, 15);
        dc.DrawRectangle(CrosshairLabelBrush, SeparatorPen, box);
        var text = CreateText("A", 10, TextBrush);
        dc.DrawText(text, new Point(box.X + (box.Width - text.Width) / 2, box.Y + (box.Height - text.Height) / 2));
        return box;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));
        _markerHits.Clear();
        _timeLineHits.Clear();
        _priceLineHits.Clear();
        var previousMain = _mainScale;
        var previousSub = _subScale;
        _mainScale = null;
        _subScale = null;
        var lines = Lines ?? [];
        var subLines = SubLines ?? [];
        if (_times.Length == 0 || lines.Count != _values.Length || subLines.Count != _subValues.Length)
        {
            var empty = CreateText(string.IsNullOrEmpty(EmptyText) ? "Brak danych" : EmptyText, 12, DimTextBrush);
            empty.MaxTextWidth = Math.Max(20, width - 20);
            empty.TextAlignment = TextAlignment.Center;
            dc.DrawText(empty, new Point(10, (height - empty.Height) / 2));
            return;
        }

        // Układ: legenda, panel główny, [granica, legenda podwykresu, podwykres], oś dat.
        var plotRight = PlotRight;
        var areaTop = TopMargin + LegendHeight;
        var areaBottom = Math.Max(areaTop + 20, height - DateAxisHeight);
        var mainBottom = areaBottom;
        var subTop = areaBottom;
        if (SubVisible)
        {
            var subHeight = (areaBottom - areaTop) * Math.Clamp(SubHeightPercent, 15, 70) / 100;
            mainBottom = areaBottom - subHeight - SplitterHeight;
            subTop = mainBottom + SplitterHeight;
        }

        _areaTop = areaTop;
        _areaBottom = areaBottom;
        _mainBottom = mainBottom;
        _subTop = subTop;

        var slot = Slot;
        var first = Math.Clamp((int)Math.Floor(IndexAt(0)), 0, _times.Length - 1);
        var last = Math.Clamp((int)Math.Ceiling(_endIndex), 0, _times.Length - 1);

        // Oś dat i pionowa siatka – przez oba panele.
        CandleDateAxis.Draw(dc, _axisBars, first, last, Interval, slot, i => XOf(i), areaTop, areaBottom, areaBottom, DateAxisHeight,
            GridPen, TextBrush, DimTextBrush, (text, brush) => CreateText(text, 11, brush), NewYork);
        dc.DrawLine(SeparatorPen, new Point(plotRight + 0.5, 0), new Point(plotRight + 0.5, height));
        dc.DrawLine(SeparatorPen, new Point(0, areaBottom + 0.5), new Point(plotRight, areaBottom + 0.5));

        var priceLines = EffectivePriceLines();

        // Panel główny (w trybie % – od pierwszego widocznego punktu serii).
        var shown = new double[lines.Count][];
        for (var s = 0; s < lines.Count; s++)
        {
            shown[s] = Normalized ? NormalizeFrom(_values[s], first, last) : _values[s];
        }

        // Podczas przeciągania linii poziomej skala jej panelu zostaje jak przy rozpoczęciu (linia idzie za myszą).
        // Ręczna skala Y (wciśnięty przycisk na osi + kółko) – zamiast auto-skali.
        PaneScale? FrozenScale(bool sub) =>
            _lineDrag is { Kind: ChartItemKind.PriceLine } drag && drag.Sub == sub ? (sub ? previousSub : previousMain)
            : ManualOf(sub) is { } manual ? new PaneScale(0, 1, manual.Low, manual.High)
            : null;
        _mainAutoButton = Rect.Empty;
        _subAutoButton = Rect.Empty;

        var mainScale = DrawPane(dc, lines, shown, first, last, areaTop, mainBottom, plotRight, Normalized ? [0] : [], Normalized ? ZeroPen : null,
            [.. priceLines.Where(l => !l.Sub)], FrozenScale(false));
        _shown = shown;
        _mainScale = mainScale;
        if (_mainManual is not null)
        {
            _mainAutoButton = DrawAutoButton(mainScale, dc, plotRight);
        }

        // Podwykres: wskaźniki z poziomami odniesienia, własna oś wartości.
        if (SubVisible)
        {
            dc.DrawRectangle(SplitterBrush, null, new Rect(0, mainBottom, width, SplitterHeight));
            dc.DrawLine(SeparatorPen, new Point(0, mainBottom + 0.5), new Point(width, mainBottom + 0.5));
            dc.DrawLine(SeparatorPen, new Point(0, subTop - 0.5), new Point(width, subTop - 0.5));
            var subPlotTop = subTop + LegendHeight;
            _subShown = SubNormalized ? [.. _subValues.Select(v => NormalizeFrom(v, first, last))] : _subValues;
            _subScale = DrawPane(dc, subLines, _subShown, first, last, subPlotTop, areaBottom, plotRight,
                SubNormalized ? [0] : SubLevels ?? [], SubNormalized ? ZeroPen : LevelPen,
                [.. priceLines.Where(l => l.Sub)], FrozenScale(true));
            if (_subManual is not null && _subScale is { } subScale)
            {
                _subAutoButton = DrawAutoButton(subScale, dc, plotRight);
            }
        }

        DrawPriceLines(dc, priceLines, plotRight);
        DrawTimeLines(dc, first, last, areaTop, areaBottom);
        DrawMarkers(dc, lines, shown, first, last, mainScale, areaTop, mainBottom);

        // Kursor: pionowa linia przez oba panele (data na osi dat) i pozioma w panelu pod myszą (wartość na osi).
        var hover = _hover is { } h && h >= first && h <= last ? h : (int?)null;
        var legendIndex = hover ?? last;
        if (hover is { } hi)
        {
            var x = Math.Round(XOf(hi)) + 0.5;
            dc.DrawLine(CrosshairPen, new Point(x, areaTop), new Point(x, areaBottom));
            var dateLabel = CreateText(CandleDateAxis.FormatDate(_times[hi], Interval, NewYork), 11, TextBrush);
            var labelX = Math.Clamp(x - dateLabel.Width / 2 - 4, 0, Math.Max(0, plotRight - dateLabel.Width - 8));
            dc.DrawRectangle(CrosshairLabelBrush, null, new Rect(labelX, areaBottom + 1, dateLabel.Width + 8, DateAxisHeight - 2));
            dc.DrawText(dateLabel, new Point(labelX + 4, areaBottom + (DateAxisHeight - dateLabel.Height) / 2));
        }

        if (_mouse is { } mouse && _lineDrag is null && PaneAt(mouse) is { } pane && ScaleOf(pane) is { } scale)
        {
            var y = Math.Round(mouse.Y) + 0.5;
            dc.DrawLine(CrosshairPen, new Point(0, y), new Point(plotRight, y));
            DrawAxisLabel(dc, scale.Value(mouse.Y), y, CrosshairLabelBrush, TextBrush, plotRight, scale);
        }

        DrawLegend(dc, lines, shown, _values, legendIndex, plotRight, TopMargin, withDate: true, percent: Normalized);
        if (SubVisible && subLines.Count > 0)
        {
            DrawLegend(dc, subLines, _subShown, _subValues, legendIndex, plotRight, subTop + 1, withDate: false, percent: SubNormalized);
        }

        if (SubVisible && SubDropHighlight)
        {
            var box = new Rect(1, subTop + 1, Math.Max(0, width - 2), Math.Max(0, areaBottom - subTop - 2));
            dc.DrawRectangle(DropFillBrush, DropPen, box);
            var text = CreateText("Upuść – dodaj wskaźnik z tej serii", 13, TextBrush);
            dc.DrawText(text, new Point(box.X + (box.Width - text.Width) / 2, box.Y + (box.Height - text.Height) / 2));
        }
    }

    /// <summary>
    /// Panel: auto-skala do widocznych punktów (i poziomów, linii poziomych), siatka i oś wartości po prawej, poziomy,
    /// linie serii (styl Area – wypełnienie od zera). <paramref name="frozen"/> – skala zatrzymana (przeciąganie linii).
    /// Zwraca skalę panelu.
    /// </summary>
    private PaneScale DrawPane(DrawingContext dc, IReadOnlyList<SeriesLine> lines, double[][] values, int first, int last,
        double top, double bottom, double plotRight, IReadOnlyList<double> levels, Pen? levelPen, IReadOnlyList<ChartPriceLine> priceLines,
        PaneScale? frozen)
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var series in values)
        {
            for (var i = first; i <= last; i++)
            {
                if (!double.IsNaN(series[i]))
                {
                    min = Math.Min(min, series[i]);
                    max = Math.Max(max, series[i]);
                }
            }
        }

        if (min > max)
        {
            min = 0;
            max = 1;
        }

        // Poziomy odniesienia (np. RSI 30 i 70) i linie poziome w skali, jeśli nie są daleko od danych.
        var span = Math.Max(max - min, 1e-9);
        foreach (var level in levels.Concat(priceLines.Select(l => l.Value)))
        {
            if (level >= min - span && level <= max + span)
            {
                min = Math.Min(min, level);
                max = Math.Max(max, level);
            }
        }

        if (lines.Any(l => l.Area))
        {
            min = Math.Min(min, 0);
            max = Math.Max(max, 0);
        }

        var pad = (max - min) * 0.06;
        if (pad == 0)
        {
            pad = Math.Max(Math.Abs(max) * 0.01, 0.01);
        }

        var scale = new PaneScale(top, Math.Max(top + 1, bottom), min - pad, max + pad);
        if (frozen is { } f)
        {
            scale = scale with { Low = f.Low, High = f.High };
        }

        var height = scale.Bottom - scale.Top;
        var step = CandleChartControl.NiceStep((scale.High - scale.Low) / Math.Max(1, height / 45));
        for (var v = Math.Ceiling(scale.Low / step) * step; v <= scale.High; v += step)
        {
            var y = Math.Round(scale.Y(v)) + 0.5;
            dc.DrawLine(GridPen, new Point(0, y), new Point(plotRight, y));
            var label = CreateText(FormatValue(v, step), 11, DimTextBrush);
            if (y - label.Height / 2 >= top - 2 && y + label.Height / 2 <= bottom + 2)
            {
                dc.DrawText(label, new Point(plotRight + 6, y - label.Height / 2));
            }
        }

        if (levelPen is not null)
        {
            foreach (var level in levels)
            {
                if (level <= scale.Low || level >= scale.High)
                {
                    continue;
                }

                var y = Math.Round(scale.Y(level)) + 0.5;
                dc.DrawLine(levelPen, new Point(0, y), new Point(plotRight, y));
                var label = CreateText(level.ToString("0.##", CultureInfo.CurrentCulture), 10, TextBrush);
                dc.DrawRectangle(CrosshairLabelBrush, null, new Rect(plotRight + 1, y - 7, AxisWidth - 2, 14));
                dc.DrawText(label, new Point(plotRight + 6, y - label.Height / 2));
            }
        }

        dc.PushClip(new RectangleGeometry(new Rect(0, top, plotRight, height)));
        var from = Math.Max(0, first - 1);
        var to = Math.Min(_times.Length - 1, last + 1);
        for (var s = 0; s < lines.Count; s++)
        {
            var points = new List<Point>();
            for (var i = from; i <= to; i++)
            {
                if (!double.IsNaN(values[s][i]))
                {
                    points.Add(new Point(XOf(i), scale.Y(values[s][i]))); // brak punktu – łączymy z następnym
                }
            }

            if (points.Count == 0)
            {
                continue;
            }

            if (lines[s].Area && points.Count > 1)
            {
                DrawArea(dc, points, scale.Y(0), top, bottom, plotRight);
            }

            var pen = new Pen(new SolidColorBrush(lines[s].Color), 1.5) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(points[0], false, false);
                ctx.PolyLineTo(points.Skip(1).ToList(), true, false);
            }

            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        dc.Pop();
        return scale;
    }

    /// <summary>Wypełnienie od zera: nad zerem zielone, pod zerem czerwone (dwa przycięcia tego samego kształtu).</summary>
    private static void DrawArea(DrawingContext dc, List<Point> points, double zeroY, double top, double bottom, double plotRight)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, zeroY), true, true);
            ctx.PolyLineTo(points, true, false);
            ctx.LineTo(new Point(points[^1].X, zeroY), true, false);
        }

        geometry.Freeze();
        var zero = Math.Clamp(zeroY, top, bottom);
        dc.PushClip(new RectangleGeometry(new Rect(0, top, plotRight, Math.Max(0, zero - top))));
        dc.DrawGeometry(AreaUpBrush, null, geometry);
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(0, zero, plotRight, Math.Max(0, bottom - zero))));
        dc.DrawGeometry(AreaDownBrush, null, geometry);
        dc.Pop();
    }

    /// <summary>Pióro linii użytkownika: kolor (z kryciem), grubość, rodzaj.</summary>
    private static Pen LinePen(Color color, double thickness, VolatilityLineStyle style)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            DashStyle = style switch
            {
                VolatilityLineStyle.Dash => DashStyles.Dash,
                VolatilityLineStyle.Dot => DashStyles.Dot,
                VolatilityLineStyle.DashDot => DashStyles.DashDot,
                _ => DashStyles.Solid,
            },
            DashCap = style == VolatilityLineStyle.Dot ? PenLineCap.Round : PenLineCap.Flat,
        };
        pen.Freeze();
        return pen;
    }

    /// <summary>
    /// Uchwyty wybranej linii: kwadraty w kolorze linii (pełne krycie) na obu końcach – nie zasłaniają linii,
    /// więc widać jej prawdziwy wygląd (kolor, grubość, rodzaj, krycie).
    /// </summary>
    private static void DrawHandles(DrawingContext dc, Color color, Point a, Point b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        brush.Freeze();
        const double size = 7;
        foreach (var p in new[] { a, b })
        {
            dc.DrawRectangle(brush, MarkerOutlinePen, new Rect(p.X - size / 2, p.Y - size / 2, size, size));
        }
    }

    /// <summary>Linie poziome z uwzględnieniem przeciągania (przesuwana – w nowym miejscu; kopiowana – oryginał i kopia z Id = Empty).</summary>
    private List<ChartPriceLine> EffectivePriceLines()
    {
        var result = (PriceLines ?? []).ToList();
        if (_lineDrag is { Kind: ChartItemKind.PriceLine, Moved: true } drag && result.FindIndex(l => l.Id == drag.Id) is var i and >= 0)
        {
            var moved = result[i] with { Value = drag.Value };
            if (drag.Copy)
            {
                result.Add(moved with { Id = Guid.Empty });
            }
            else
            {
                result[i] = moved;
            }
        }

        return result;
    }

    /// <summary>Linie poziome w swoich panelach, z etykietą wartości na osi w kolorze linii; wybrana – z uchwytami na końcach.</summary>
    private void DrawPriceLines(DrawingContext dc, IReadOnlyList<ChartPriceLine> priceLines, double plotRight)
    {
        var selected = SelectedPriceLineId;
        foreach (var line in priceLines)
        {
            if ((line.Sub && !SubVisible) || ScaleOf(line.Sub) is not { } scale)
            {
                continue;
            }

            var y = scale.Y(line.Value);
            if (y < scale.Top - 1 || y > scale.Bottom + 1)
            {
                continue;
            }

            y = Math.Round(y) + (line.Thickness % 2 == 1 ? 0.5 : 0);
            dc.DrawLine(LinePen(line.Color, line.Thickness, line.Style), new Point(0, y), new Point(plotRight, y));
            if (line.Id == selected)
            {
                DrawHandles(dc, line.Color, new Point(5, y), new Point(plotRight - 5, y));
            }

            var solid = Color.FromRgb(line.Color.R, line.Color.G, line.Color.B);
            var labelBrush = new SolidColorBrush(solid);
            labelBrush.Freeze();
            DrawAxisLabel(dc, line.Value, y, labelBrush, IsLight(solid) ? DarkTextBrush : Brushes.White, plotRight, scale);
            if (line.Id != Guid.Empty)
            {
                _priceLineHits.Add((line.Id, line.Sub, y));
            }
        }
    }

    private static bool IsLight(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;

    /// <summary>Wartość w ramce na osi po prawej (kursor, linia pozioma).</summary>
    private void DrawAxisLabel(DrawingContext dc, double value, double y, Brush background, Brush foreground, double plotRight, PaneScale scale)
    {
        var step = CandleChartControl.NiceStep((scale.High - scale.Low) / 200);
        var text = CreateText(FormatValue(value, step), 11, foreground);
        dc.DrawRectangle(background, null, new Rect(plotRight + 1, y - 8, AxisWidth - 2, 16));
        dc.DrawText(text, new Point(plotRight + 6, y - text.Height / 2));
    }

    /// <summary>Pionowe linie (znaczniki czasu) przez oba panele; wybrana – z uchwytami na końcach; przeciągana – w nowym miejscu.</summary>
    private void DrawTimeLines(DrawingContext dc, int first, int last, double top, double bottom)
    {
        var timeLines = TimeLines;
        if (timeLines is null || timeLines.Count == 0)
        {
            return;
        }

        var selected = SelectedTimeLineId;
        var drag = _lineDrag is { Kind: ChartItemKind.TimeLine, Moved: true } d ? d : null;
        foreach (var line in timeLines)
        {
            var index = MarkerPlacement.FindTime(_times, Interval, line.Time, line.Interval, NewYork);
            var dragged = drag is not null && drag.Id == line.Id;
            if (dragged && !drag!.Copy)
            {
                index = drag.Index;
            }

            if (index is { } i && i >= first && i <= last)
            {
                DrawTimeLine(dc, line, i, top, bottom, line.Id == selected);
                _timeLineHits.Add((line.Id, Math.Round(XOf(i))));
            }

            if (dragged && drag!.Copy && drag.Index >= first && drag.Index <= last)
            {
                DrawTimeLine(dc, line, drag.Index, top, bottom, selected: false);
            }
        }
    }

    private void DrawTimeLine(DrawingContext dc, ChartTimeLine line, int index, double top, double bottom, bool selected)
    {
        var x = Math.Round(XOf(index)) + (line.Thickness % 2 == 1 ? 0.5 : 0);
        dc.DrawLine(LinePen(line.Color, line.Thickness, line.Style), new Point(x, top), new Point(x, bottom));
        if (selected)
        {
            DrawHandles(dc, line.Color, new Point(x, top + 5), new Point(x, bottom - 5));
        }
    }

    /// <summary>Kropki na liniach serii panelu głównego (w widocznym zakresie); wybrana – z białym pierścieniem.</summary>
    private void DrawMarkers(DrawingContext dc, IReadOnlyList<SeriesLine> lines, double[][] shown, int first, int last,
        PaneScale scale, double plotTop, double plotBottom)
    {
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

            var center = new Point(XOf(index), scale.Y(values[index]));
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

    /// <summary>Linia (pionowa albo pozioma) pod kursorem – najbliższa w promieniu ±4 px.</summary>
    private (ChartItemKind Kind, Guid Id, bool Sub)? LineAt(Point position)
    {
        if (position.Y < _areaTop || position.Y > _areaBottom || position.X > PlotRight)
        {
            return null;
        }

        (ChartItemKind, Guid, bool)? best = null;
        var bestDistance = LineHitDistance;
        foreach (var (id, x) in _timeLineHits)
        {
            var distance = Math.Abs(position.X - x);
            if (distance <= bestDistance)
            {
                best = (ChartItemKind.TimeLine, id, false);
                bestDistance = distance;
            }
        }

        foreach (var (id, sub, y) in _priceLineHits)
        {
            var distance = Math.Abs(position.Y - y);
            if (distance <= bestDistance)
            {
                best = (ChartItemKind.PriceLine, id, sub);
                bestDistance = distance;
            }
        }

        return best;
    }

    private bool OnSplitter(Point position) =>
        SubVisible && position.Y >= _mainBottom - 2 && position.Y <= _subTop + 2 && position.X <= ActualWidth;

    private void DrawLegend(DrawingContext dc, IReadOnlyList<SeriesLine> lines, double[][] shown, double[][] raw, int index, double plotRight,
        double top, bool withDate, bool percent)
    {
        var x = 6.0;
        var parts = new List<FormattedText>();
        if (withDate)
        {
            parts.Add(CreateText(CandleDateAxis.FormatDate(_times[index], Interval, NewYork), 11, DimTextBrush));
        }

        for (var s = 0; s < lines.Count; s++)
        {
            var value = shown[s][index];
            var text = double.IsNaN(value)
                ? $"{lines[s].Name}: –"
                : percent
                    ? $"{lines[s].Name}: {value.ToString("+0.00;−0.00;0.00", CultureInfo.CurrentCulture)}% ({raw[s][index].ToString("0.####", CultureInfo.CurrentCulture)})"
                    : $"{lines[s].Name}: {value.ToString("0.####", CultureInfo.CurrentCulture)}";
            var brush = new SolidColorBrush(lines[s].Color);
            brush.Freeze();
            parts.Add(CreateText(text, 11, brush));
        }

        if (parts.Count == 0)
        {
            return;
        }

        var total = parts.Sum(p => p.Width) + 14 * (parts.Count - 1) + 10;
        dc.DrawRectangle(LegendBackground, null, new Rect(2, top - 2, Math.Min(total, plotRight - 4), LegendHeight));
        foreach (var part in parts)
        {
            if (x + part.Width > plotRight - 4)
            {
                break;
            }

            dc.DrawText(part, new Point(x, top));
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

    /// <summary>Wartość do zapisu linii poziomej: zaokrąglona do ok. 1/1000 zakresu panelu (czytelne liczby).</summary>
    private static double RoundValue(double value, PaneScale scale)
    {
        var step = CandleChartControl.NiceStep((scale.High - scale.Low) / 1000);
        return Math.Round(Math.Round(value / step) * step, 10);
    }

    private FormattedText CreateText(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, UiTypeface, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    // =====================================================================
    // Mysz: zoom, przesuwanie, kursor, zaznaczenia, przeciąganie linii, granica paneli, menu
    // =====================================================================

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_times.Length == 0)
        {
            return;
        }

        // Kółko nad osią Y – skala Y panelu wokół wartości pod kursorem (nad wykresem – oś czasu).
        var mouse = e.GetPosition(this);
        if (mouse.X > PlotRight && PaneAtY(mouse.Y) is { } pane && ScaleOf(pane) is { } scale)
        {
            var (low, high) = ManualOf(pane) ?? (scale.Low, scale.High);
            var pivot = scale.Value(Math.Clamp(e.GetPosition(this).Y, scale.Top, scale.Bottom));
            var factor = e.Delta > 0 ? 0.8 : 1.25;
            var newLow = pivot - (pivot - low) * factor;
            var newHigh = pivot + (high - pivot) * factor;
            if (newHigh - newLow > 1e-9)
            {
                SetManual(pane, (newLow, newHigh));
            }

            e.Handled = true;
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
        var position = e.GetPosition(this);
        if (OnSplitter(position))
        {
            _splitterDrag = CaptureMouse();
            e.Handled = true;
            return;
        }

        // Oś Y: „A” albo 2× klik – auto-skala panelu (skalę zmienia kółko nad osią).
        if (position.X > PlotRight && PaneAtY(position.Y) is { } axisPane)
        {
            if (_mainAutoButton.Contains(position) || _subAutoButton.Contains(position) || e.ClickCount == 2)
            {
                var target = _mainAutoButton.Contains(position) ? false : _subAutoButton.Contains(position) || axisPane;
                SetManual(target, null);
            }

            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            FitAll();
            e.Handled = true;
            return;
        }

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        // Shift+klik – pionowa linia w chwili pod kursorem (w dowolnym panelu).
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            if (_times.Length > 0 && position.X <= PlotRight)
            {
                TimeLineAddRequested?.Invoke(this, new TimeLineAddEventArgs(_times[ClampedIndexAt(position.X)], Interval));
            }

            e.Handled = true;
            return;
        }

        if (!ctrl && MarkerAt(position) is { } markerId)
        {
            MarkerSelected?.Invoke(this, new MarkerSelectEventArgs(markerId));
            e.Handled = true;
            return;
        }

        // Wciśnięcie na linii – przeciąganie (przesunięcie; z Ctrl – kopia). Bez ruchu – wybór linii.
        if (LineAt(position) is { } line)
        {
            _lineDrag = new LineDrag { Kind = line.Kind, Id = line.Id, Sub = line.Sub, Copy = ctrl, Start = position };
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // Ctrl+klik poza linią – nowa kropka na serii panelu głównego najbliższej kursorowi w pionie.
        if (ctrl)
        {
            if (PaneAt(position) == false && SeriesPointAt(position) is { } hit)
            {
                MarkerAddRequested?.Invoke(this, new MarkerAddEventArgs(hit.Expression, hit.Time, Interval));
            }

            e.Handled = true;
            return;
        }

        _dragFrom = position;
        _dragMoved = false;
        _dragEndIndex = _endIndex;
        CaptureMouse();
        e.Handled = true;
    }

    /// <summary>Seria panelu głównego najbliższa kursorowi w pionie w punkcie pod kursorem (null – brak wartości).</summary>
    private (string Expression, DateTimeOffset Time)? SeriesPointAt(Point position)
    {
        var lines = Lines;
        if (lines is null || _times.Length == 0 || _mainScale is not { } scale || position.X > PlotRight || _shown.Length != lines.Count)
        {
            return null;
        }

        var index = ClampedIndexAt(position.X);
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var s = 0; s < lines.Count; s++)
        {
            var value = _shown[s][index];
            if (double.IsNaN(value))
            {
                continue;
            }

            var distance = Math.Abs(scale.Y(value) - position.Y);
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
        if (_splitterDrag)
        {
            _splitterDrag = false;
            ReleaseMouseCapture();
            return;
        }

        if (_lineDrag is { } drag)
        {
            _lineDrag = null;
            ReleaseMouseCapture();
            if (!drag.Moved)
            {
                LineSelected?.Invoke(this, new ChartItemEventArgs(drag.Kind, drag.Id));
            }
            else
            {
                var copy = drag.Copy || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                var time = drag.Kind == ChartItemKind.TimeLine && _times.Length > 0 ? _times[Math.Clamp(drag.Index, 0, _times.Length - 1)] : default;
                LineChanged?.Invoke(this, new LineChangeEventArgs(drag.Kind, drag.Id, time, drag.Value, copy));
            }

            InvalidateVisual();
            return;
        }

        var clicked = _dragFrom is not null && !_dragMoved;
        _dragFrom = null;
        ReleaseMouseCapture();
        if (clicked)
        {
            // Klik obok kropek i linii – odznaczenie.
            if (SelectedMarkerId is not null)
            {
                MarkerSelected?.Invoke(this, new MarkerSelectEventArgs(null));
            }

            if (SelectedTimeLineId is not null)
            {
                LineSelected?.Invoke(this, new ChartItemEventArgs(ChartItemKind.TimeLine, null));
            }

            if (SelectedPriceLineId is not null)
            {
                LineSelected?.Invoke(this, new ChartItemEventArgs(ChartItemKind.PriceLine, null));
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        _mouse = position;
        if (_splitterDrag && e.LeftButton == MouseButtonState.Pressed)
        {
            var area = Math.Max(1, _areaBottom - _areaTop);
            SubHeightPercent = Math.Round(Math.Clamp((_areaBottom - position.Y - SplitterHeight / 2) / area * 100, 15, 70));
            return;
        }

        if (_lineDrag is { } drag && e.LeftButton == MouseButtonState.Pressed)
        {
            drag.Moved |= Math.Abs(position.X - drag.Start.X) > 3 || Math.Abs(position.Y - drag.Start.Y) > 3;
            drag.Copy |= Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (drag.Kind == ChartItemKind.TimeLine)
            {
                drag.Index = ClampedIndexAt(Math.Min(position.X, PlotRight));
            }
            else if (ScaleOf(drag.Sub) is { } scale)
            {
                drag.Value = RoundValue(scale.Value(Math.Clamp(position.Y, scale.Top, scale.Bottom)), scale);
            }

            Cursor = drag.Kind == ChartItemKind.TimeLine ? Cursors.SizeWE : Cursors.SizeNS;
            _hover = position.X <= PlotRight && _times.Length > 0 ? ClampedIndexAt(position.X) : null;
            InvalidateVisual();
            return;
        }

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

        Cursor = _dragFrom is not null ? null
            : OnSplitter(position) ? Cursors.SizeNS
            : position.X > PlotRight && PaneAtY(position.Y) is not null ? Cursors.SizeNS
            : MarkerAt(position) is not null ? Cursors.Hand
            : LineAt(position) is { } line ? (line.Kind == ChartItemKind.TimeLine ? Cursors.SizeWE : Cursors.SizeNS)
            : null;
        _hover = position.X <= PlotRight && _times.Length > 0 ? ClampedIndexAt(position.X) : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _mouse = null;
        InvalidateVisual();
    }

    /// <summary>Menu podręczne: na kropce, na linii albo w pustym miejscu (dodawanie linii i punktu).</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_times.Length == 0)
        {
            return;
        }

        var position = e.GetPosition(this);
        var menu = new ContextMenu { PlacementTarget = this };
        if (MarkerAt(position) is { } markerId)
        {
            menu.Items.Add(MenuItem("Edytuj punkt (notatka, kolor, wielkość)…", () => MarkerSelected?.Invoke(this, new MarkerSelectEventArgs(markerId))));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Usuń punkt", () => DeleteRequested?.Invoke(this, new ChartItemEventArgs(ChartItemKind.Marker, markerId))));
        }
        else if (LineAt(position) is { } line)
        {
            var what = line.Kind == ChartItemKind.TimeLine ? "linię pionową" : "linię poziomą";
            menu.Items.Add(MenuItem($"Edytuj {what} (kolor, grubość, rodzaj, krycie, notatka)…",
                () => LineSelected?.Invoke(this, new ChartItemEventArgs(line.Kind, line.Id))));
            menu.Items.Add(MenuItem($"Kopiuj {what}  (albo Ctrl + przeciągnij)", () => CopyLineNextTo(line.Kind, line.Id, line.Sub)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem($"Usuń {what}", () => DeleteRequested?.Invoke(this, new ChartItemEventArgs(line.Kind, line.Id))));
        }
        else
        {
            var pane = PaneAt(position);
            if (position.X <= PlotRight)
            {
                var time = _times[ClampedIndexAt(position.X)];
                menu.Items.Add(MenuItem($"Dodaj linię pionową – {CandleDateAxis.FormatDate(time, Interval, NewYork)}",
                    () => TimeLineAddRequested?.Invoke(this, new TimeLineAddEventArgs(time, Interval))));
            }

            if (pane is { } sub && ScaleOf(sub) is { } scale)
            {
                var value = RoundValue(scale.Value(position.Y), scale);
                var where = sub ? " (podwykres)" : string.Empty;
                menu.Items.Add(MenuItem($"Dodaj linię poziomą – {value.ToString("0.####", CultureInfo.CurrentCulture)}{where}",
                    () => PriceLineAddRequested?.Invoke(this, new PriceLineAddEventArgs(sub, value))));
            }

            if (pane == false && SeriesPointAt(position) is { } hit)
            {
                menu.Items.Add(MenuItem($"Dodaj punkt na {hit.Expression} – {CandleDateAxis.FormatDate(hit.Time, Interval, NewYork)}",
                    () => MarkerAddRequested?.Invoke(this, new MarkerAddEventArgs(hit.Expression, hit.Time, Interval))));
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(MenuItem("Cały zakres", FitAll));
        }

        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>„Kopiuj linię” z menu: pionowa – na następny punkt czasu, pozioma – 3 % zakresu panelu wyżej.</summary>
    private void CopyLineNextTo(ChartItemKind kind, Guid id, bool sub)
    {
        if (kind == ChartItemKind.TimeLine)
        {
            if (TimeLines?.FirstOrDefault(l => l.Id == id) is { } line &&
                MarkerPlacement.FindTime(_times, Interval, line.Time, line.Interval, NewYork) is { } index)
            {
                var next = Math.Min(index + 1, _times.Length - 1);
                LineChanged?.Invoke(this, new LineChangeEventArgs(kind, id, _times[next], 0, copy: true));
            }
        }
        else if (PriceLines?.FirstOrDefault(l => l.Id == id) is { } line && ScaleOf(sub) is { } scale)
        {
            var value = RoundValue(line.Value + (scale.High - scale.Low) * 0.03, scale);
            LineChanged?.Invoke(this, new LineChangeEventArgs(kind, id, default, value, copy: true));
        }
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Nie dalej niż kilka punktów za ostatnim i przed pierwszym punktem.</summary>
    private void ClampEnd()
    {
        var visible = PlotRight / Slot;
        _endIndex = Math.Clamp(_endIndex, Math.Min(visible * 0.2, _times.Length) - 0.5, _times.Length - 0.5 + visible * 0.2);
    }
}
