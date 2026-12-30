using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MarketProfile.App.Controls;

/// <summary>
/// Linijka (panel narzędzi albo klawisz R; bez włączania – Shift + przeciągnięcie): pomiar między dwoma punktami
/// wykresu – ceny A i B, różnica w punktach, tickach i procentach oraz liczba profili między nimi.
///
/// Pomiar jest chwilowy: kolejne przeciągnięcie go zastępuje, kliknięcie, Esc albo wyłączenie narzędzia – usuwa.
/// Na żądanie pomiar zostaje na wykresie jako linijka przypięta: Enter albo prawy przycisk → „📌 Zostaw linijkę na wykresie”.
/// Przypięte linijki zostają (także po wyłączeniu narzędzia) do usunięcia z menu prawego przycisku albo zmiany instrumentu.
/// Nie są zapisywane między uruchomieniami.
///
/// Punkty są zapamiętane jako cena (do ticka) i miejsce w profilu (klucz profilu + ułamek szerokości kolumny), więc linijki
/// trzymają się wykresu przy przesuwaniu, powiększaniu i dochodzeniu nowych profili. Rysowane na warstwie kursora
/// (ProfileChartControl.Crosshair.cs) – ruch myszy nie przerysowuje profili.
/// </summary>
public sealed partial class ProfileChartControl
{
    public static readonly DependencyProperty RulerEnabledProperty = DependencyProperty.Register(
        nameof(RulerEnabled), typeof(bool), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((ProfileChartControl)d).OnRulerEnabledChanged()));

    /// <summary>Czy lewy przycisk myszy mierzy (linijka) zamiast przesuwać wykres.</summary>
    public bool RulerEnabled
    {
        get => (bool)GetValue(RulerEnabledProperty);
        set => SetValue(RulerEnabledProperty, value);
    }

    public static readonly DependencyProperty InstrumentSymbolProperty = DependencyProperty.Register(
        nameof(InstrumentSymbol), typeof(string), typeof(ProfileChartControl),
        new PropertyMetadata(null, (d, e) =>
        {
            if (e.OldValue is not null)
            {
                ((ProfileChartControl)d).ClearRulers(); // linijki dotyczą cen poprzedniego instrumentu
            }
        }));

    /// <summary>Symbol instrumentu na wykresie – po jego zmianie linijki są usuwane.</summary>
    public string? InstrumentSymbol
    {
        get => (string?)GetValue(InstrumentSymbolProperty);
        set => SetValue(InstrumentSymbolProperty, value);
    }

    private static readonly Brush RulerUpFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x30, 0xC0, 0x70)));
    private static readonly Brush RulerDownFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xE0, 0x50, 0x50)));
    private static readonly Brush RulerUpBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x30, 0xC0, 0x70)));
    private static readonly Brush RulerDownBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE0, 0x50, 0x50)));
    private static readonly Brush RulerNeutralBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
    private static readonly Brush RulerLabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x22, 0x29)));
    private static readonly Pen RulerUpPen = Frozen(new Pen(RulerUpBrush, 1));
    private static readonly Pen RulerDownPen = Frozen(new Pen(RulerDownBrush, 1));
    private static readonly Pen RulerNeutralPen = Frozen(new Pen(RulerNeutralBrush, 1));

    /// <summary>Punkt linijki: cena (do ticka) i miejsce w poziomie – profil i ułamek szerokości jego kolumny.</summary>
    private sealed record RulerPoint(decimal Price, string? ProfileKey, double Fraction, double FallbackX);

    /// <summary>Linijka: od A do B.</summary>
    private sealed record Ruler(RulerPoint A, RulerPoint B);

    private readonly List<Ruler> _rulers = []; // linijki przypięte (zostają na wykresie)
    private Ruler? _measure;                   // pomiar chwilowy – zastępowany kolejnym przeciągnięciem
    private RulerPoint? _rulerStart;   // przeciąganie nowej linijki: punkt A
    private RulerPoint? _rulerEnd;     // … i bieżący punkt B
    private bool _rulerDragging;

    /// <summary>Prostokąty linijek z ostatniego rysowania (linijka + etykieta) – do trafienia prawym przyciskiem.</summary>
    private readonly List<(Ruler Ruler, Rect Bounds, Rect Label)> _rulerHits = [];

    private bool HasRulers => _rulers.Count > 0 || _measure is not null || _rulerDragging;

    private void OnRulerEnabledChanged()
    {
        if (!RulerEnabled)
        {
            _measure = null;   // pomiar chwilowy znika, przypięte linijki zostają
            CancelRulerDrag();
        }

        Cursor = RulerEnabled || CrosshairEnabled ? Cursors.Cross : null;
    }

    /// <summary>Wciśnięcie lewego przycisku: przy włączonej linijce albo z Shift zaczyna nową linijkę.</summary>
    private bool TryStartRuler(Point position)
    {
        if (!_hasData || (!RulerEnabled && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ||
            position.X > ActualWidth - AxisWidth || position.Y < HeaderHeight)
        {
            return false;
        }

        _measure = null; // nowy pomiar zastępuje poprzedni
        _rulerStart = ToRulerPoint(position);
        _rulerEnd = _rulerStart;
        _rulerDragging = true;
        CaptureMouse();
        UpdateCrosshair();
        return true;
    }

    private bool TrackRuler(Point position)
    {
        if (!_rulerDragging)
        {
            return false;
        }

        _rulerEnd = ToRulerPoint(position);
        UpdateCrosshair();
        return true;
    }

    /// <summary>Puszczenie przycisku – pomiar zostaje do następnego (samo kliknięcie bez przeciągnięcia usuwa pomiar).</summary>
    private bool EndRuler()
    {
        if (!_rulerDragging)
        {
            return false;
        }

        if (_rulerStart is { } a && _rulerEnd is { } b && (a.Price != b.Price || Math.Abs(RulerX(a) - RulerX(b)) >= 3))
        {
            _measure = new Ruler(a, b);
        }

        CancelRulerDrag();
        return true;
    }

    private void CancelRulerDrag()
    {
        _rulerStart = null;
        _rulerEnd = null;
        if (_rulerDragging)
        {
            _rulerDragging = false;
            ReleaseMouseCapture();
        }

        UpdateCrosshair();
    }

    /// <summary>Usuwa pomiar i wszystkie przypięte linijki (menu, zmiana instrumentu).</summary>
    private void ClearRulers()
    {
        _rulers.Clear();
        _measure = null;
        CancelRulerDrag();
    }

    /// <summary>Esc: przerywa rysowanie albo usuwa pomiar chwilowy (przypięte linijki zostają).</summary>
    private bool ClearMeasure()
    {
        if (!_rulerDragging && _measure is null)
        {
            return false;
        }

        _measure = null;
        CancelRulerDrag();
        return true;
    }

    /// <summary>Enter / menu: pomiar chwilowy zostaje na wykresie jako linijka przypięta.</summary>
    private bool PinMeasure()
    {
        if (_measure is not { } measure)
        {
            return false;
        }

        _rulers.Add(measure);
        _measure = null;
        UpdateCrosshair();
        return true;
    }

    /// <summary>Linijka pod kursorem (ostatnio narysowana na wierzchu).</summary>
    private Ruler? HitTestRuler(Point point)
    {
        for (var i = _rulerHits.Count - 1; i >= 0; i--)
        {
            var (ruler, bounds, label) = _rulerHits[i];
            bounds.Inflate(4, 4);
            if (bounds.Contains(point) || label.Contains(point))
            {
                return ruler;
            }
        }

        return null;
    }

    /// <summary>Pozycje linijek na górze menu prawego przycisku.</summary>
    private void AddRulerMenuItems(ContextMenu menu, Point position)
    {
        var index = 0;
        var hit = HitTestRuler(position);
        if (_measure is { } measure)
        {
            // Pomiar chwilowy – przypięcie (Enter) z dowolnego miejsca; usunięcie, gdy kliknięto na nim.
            menu.Items.Insert(index++, CreateMenuItem(
                $"📌 Zostaw linijkę na wykresie ({FormatPrice(measure.A.Price)} → {FormatPrice(measure.B.Price)})   Enter",
                () => PinMeasure()));
            if (ReferenceEquals(hit, measure))
            {
                menu.Items.Insert(index++, CreateMenuItem("📏 Usuń pomiar   Esc", () => ClearMeasure()));
            }
        }

        if (hit is not null && _rulers.Contains(hit))
        {
            menu.Items.Insert(index++, CreateMenuItem($"📏 Usuń tę linijkę ({FormatPrice(hit.A.Price)} → {FormatPrice(hit.B.Price)})",
                () => { _rulers.Remove(hit); UpdateCrosshair(); }));
        }

        if (_rulers.Count > 0)
        {
            menu.Items.Insert(index++, CreateMenuItem($"📏 Usuń wszystkie przypięte linijki ({_rulers.Count})", () =>
            {
                _rulers.Clear();
                UpdateCrosshair();
            }));
        }

        if (index > 0)
        {
            menu.Items.Insert(index, new Separator());
        }
    }

    private RulerPoint ToRulerPoint(Point position)
    {
        var column = HitTestColumn(position) ?? NearestColumn(position.X);
        return column is null
            ? new RulerPoint(YToTickPrice(position.Y), null, 0, position.X)
            : new RulerPoint(YToTickPrice(position.Y), ProfileKey(column.Profile), (position.X - column.X) / column.Width, position.X);
    }

    private ColumnLayout? NearestColumn(double x) =>
        _columns.Count == 0 ? null : _columns.MinBy(c => Math.Abs(c.X + c.Width / 2 - x));

    private int RulerColumnIndex(RulerPoint point) =>
        point.ProfileKey is null ? -1 : _columns.FindIndex(c => ProfileKey(c.Profile) == point.ProfileKey);

    /// <summary>Położenie punktu w poziomie w bieżącym układzie (profil poza układem – ostatnie znane X).</summary>
    private double RulerX(RulerPoint point)
    {
        var index = RulerColumnIndex(point);
        if (index < 0)
        {
            return point.FallbackX;
        }

        var column = _columns[index];
        return column.X + point.Fraction * column.Width;
    }

    /// <summary>Rysuje wszystkie linijki i tę w trakcie rysowania (wywoływane z UpdateCrosshair na warstwie kursora).</summary>
    private void DrawRulers(DrawingContext dc, double chartRight)
    {
        _rulerHits.Clear();
        if (!_hasData || ActualHeight <= HeaderHeight)
        {
            return;
        }

        // Rysowana teraz albo ostatni pomiar chwilowy – z cenami na osi.
        var drawing = _rulerDragging && _rulerStart is { } a && _rulerEnd is { } b ? new Ruler(a, b) : _measure;
        dc.PushClip(new RectangleGeometry(new Rect(0, HeaderHeight, chartRight, ActualHeight - HeaderHeight)));
        foreach (var ruler in _rulers)
        {
            DrawRuler(dc, chartRight, ruler);
        }

        if (drawing is not null)
        {
            DrawRuler(dc, chartRight, drawing);
        }

        dc.Pop();

        // Ceny A i B na osi cen – tylko dla pomiaru chwilowego (przy wielu linijkach oś byłaby nieczytelna).
        if (drawing is not null)
        {
            var delta = drawing.B.Price - drawing.A.Price;
            DrawAxisLabel(dc, chartRight, Math.Round(PriceToY(drawing.A.Price)) + 0.5, drawing.A.Price, RulerNeutralBrush);
            DrawAxisLabel(dc, chartRight, Math.Round(PriceToY(drawing.B.Price)) + 0.5, drawing.B.Price,
                delta > 0 ? RulerUpBrush : delta < 0 ? RulerDownBrush : RulerNeutralBrush);
        }
    }

    private void DrawRuler(DrawingContext dc, double chartRight, Ruler ruler)
    {
        var (a, b) = (ruler.A, ruler.B);
        var ax = RulerX(a);
        var bx = RulerX(b);
        var ay = Math.Round(PriceToY(a.Price)) + 0.5;
        var by = Math.Round(PriceToY(b.Price)) + 0.5;
        var delta = b.Price - a.Price;
        var brush = delta > 0 ? RulerUpBrush : delta < 0 ? RulerDownBrush : RulerNeutralBrush;
        var pen = delta > 0 ? RulerUpPen : delta < 0 ? RulerDownPen : RulerNeutralPen;

        var left = Math.Min(ax, bx);
        var right = Math.Max(ax, bx);
        var bounds = new Rect(left, Math.Min(ay, by), Math.Max(1, right - left), Math.Abs(by - ay));
        dc.DrawRectangle(delta >= 0 ? RulerUpFill : RulerDownFill, null, bounds);
        dc.DrawLine(pen, new Point(left, ay), new Point(right, ay));
        dc.DrawLine(pen, new Point(left, by), new Point(right, by));
        dc.DrawLine(pen, new Point(ax, ay), new Point(bx, by));
        dc.DrawEllipse(brush, null, new Point(ax, ay), 2.5, 2.5);
        dc.DrawEllipse(brush, null, new Point(bx, by), 2.5, 2.5);

        // Etykieta przy punkcie B (nad nim przy wzroście, pod nim przy spadku), w granicach wykresu.
        var label = CreateText(RulerText(a, b), 11, brush, UiTypeface);
        var width = label.Width + 12;
        var height = label.Height + 6;
        var lx = Math.Clamp(bx - width / 2, 2, Math.Max(2, chartRight - width - 2));
        var ly = delta >= 0 ? by - height - 6 : by + 6;
        ly = Math.Clamp(ly, HeaderHeight + 2, Math.Max(HeaderHeight + 2, ActualHeight - height - 2));
        var labelRect = new Rect(lx, ly, width, height);
        dc.DrawRoundedRectangle(RulerLabelBackground, pen, labelRect, 3, 3);
        dc.DrawText(label, new Point(lx + 6, ly + 3));

        _rulerHits.Add((ruler, bounds, labelRect));
    }

    /// <summary>„+12.50 pkt · 50 ticków · +0.25%” i pod spodem „5012.25 → 5024.75 · 3 profile”.</summary>
    private string RulerText(RulerPoint a, RulerPoint b)
    {
        var delta = b.Price - a.Price;
        var sign = delta > 0 ? "+" : delta < 0 ? "−" : "";
        var abs = Math.Abs(delta);
        var ticks = _lastTickSize > 0 ? (long)Math.Round(abs / _lastTickSize) : 0;
        var percent = a.Price != 0 ? (double)(delta / a.Price) * 100 : 0;
        var first = $"{sign}{FormatPrice(abs)} pkt · {ticks} {TicksWord(ticks)} · " +
                    $"{sign}{Math.Abs(percent).ToString("0.00", CultureInfo.InvariantCulture)}%";

        var second = $"{FormatPrice(a.Price)} → {FormatPrice(b.Price)}";
        var ia = RulerColumnIndex(a);
        var ib = RulerColumnIndex(b);
        if (ia >= 0 && ib >= 0 && ia != ib)
        {
            var profiles = Math.Abs(ib - ia) + 1;
            second += $" · {profiles} {ProfilesWord(profiles)}";
        }

        return first + "\n" + second;
    }

    private static string TicksWord(long n) => PolishPlural(n, "tick", "ticki", "ticków");

    private static string ProfilesWord(long n) => PolishPlural(n, "profil", "profile", "profili");

    private static string PolishPlural(long n, string one, string few, string many) =>
        n == 1 ? one
        : n % 10 is >= 2 and <= 4 && n % 100 is not (>= 12 and <= 14) ? few
        : many;
}
