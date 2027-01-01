using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.Core.Trading;

namespace MarketProfile.App.Controls;

/// <summary>
/// Krzywa kapitału po zamkniętych transakcjach. Oś pozioma to kolejne zamknięcia w równych odstępach (czas między nimi nie ma znaczenia,
/// a przerwy nocne i weekendy rozciągałyby wykres); data i kwota – w dymku pod kursorem. Przerywana linia to kapitał początkowy.
/// </summary>
public sealed class EquityCurveControl : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = Register(nameof(Points), typeof(IReadOnlyList<EquityPoint>), Array.Empty<EquityPoint>());
    public static readonly DependencyProperty InitialCapitalProperty = Register(nameof(InitialCapital), typeof(decimal), 0m);
    public static readonly DependencyProperty CurrencyProperty = Register(nameof(Currency), typeof(string), string.Empty);
    public static readonly DependencyProperty ZoneProperty = Register(nameof(Zone), typeof(TimeZoneInfo), null);

    private const double RightAxis = 74;
    private const double Pad = 12;
    private const double LabelSize = 11;

    private static readonly Color Accent = Color.FromRgb(0x3E, 0x7B, 0xD8);
    private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Accent));
    private static readonly Brush FillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x1A, Accent.R, Accent.G, Accent.B)));
    private static readonly Brush SurfaceBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)));
    private static readonly Brush TipBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x30, 0x3A)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF0)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA2, 0xAE)));
    private static readonly Pen LinePen = Frozen(new Pen(AccentBrush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x26, 0x2B, 0x33)), 1));
    private static readonly Pen BasePen = Frozen(new Pen(LabelBrush, 1.5) { DashStyle = new DashStyle([4, 2.7], 0) });
    private static readonly Pen CrossPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x56, 0x60, 0x72)), 1));
    private static readonly Pen RingPen = Frozen(new Pen(SurfaceBrush, 2));
    private static readonly Typeface Face = new("Segoe UI");

    private int? _hover; // 0 – kapitał początkowy, i – punkt i−1

    public EquityCurveControl()
    {
        ClipToBounds = true;
        MouseMove += (_, e) => SetHover(IndexAt(e.GetPosition(this).X));
        MouseLeave += (_, _) => SetHover(null);
    }

    public IReadOnlyList<EquityPoint> Points { get => (IReadOnlyList<EquityPoint>)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public decimal InitialCapital { get => (decimal)GetValue(InitialCapitalProperty); set => SetValue(InitialCapitalProperty, value); }
    public string Currency { get => (string)GetValue(CurrencyProperty); set => SetValue(CurrencyProperty, value); }
    public TimeZoneInfo? Zone { get => (TimeZoneInfo?)GetValue(ZoneProperty); set => SetValue(ZoneProperty, value); }

    private double PlotRight => Math.Max(Pad + 1, ActualWidth - RightAxis);

    private static DependencyProperty Register(string name, Type type, object? value) => DependencyProperty.Register(
        name, type, typeof(EquityCurveControl), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    private void SetHover(int? index)
    {
        if (index != _hover)
        {
            _hover = index;
            InvalidateVisual();
        }
    }

    private int? IndexAt(double x) => Points is { Count: > 0 } points
        ? Math.Clamp((int)Math.Round((x - Pad) / (PlotRight - Pad) * points.Count), 0, points.Count)
        : null;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(SurfaceBrush, null, new Rect(RenderSize)); // także miejsce na dymek nad pustym tłem
        if (Points is not { Count: > 0 } points || ActualWidth < RightAxis + 60 || ActualHeight < 50)
        {
            return;
        }

        var values = points.Select(p => (double)p.Equity).Prepend((double)InitialCapital).ToArray();
        var (min, max) = (values.Min(), values.Max());
        var margin = Math.Max((max - min) * 0.08, 1);
        (min, max) = (min - margin, max + margin);
        double X(int i) => Pad + (PlotRight - Pad) * i / points.Count;
        double Y(double v) => Pad + (ActualHeight - 2 * Pad) * (max - v) / (max - min);

        var baseY = Y(values[0]);
        var step = NiceStep((max - min) / Math.Max(2, ActualHeight / 45));
        for (var v = Math.Ceiling(min / step) * step; v <= max; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(GridPen, new Point(Pad, y), new Point(PlotRight, y));
            var label = Text(((decimal)v).ToString(step < 1 ? "#,0.00" : "#,0", TradeText.Numbers), LabelBrush);
            dc.DrawText(label, new Point(PlotRight + 8, y - label.Height / 2));
        }

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var l = line.Open())
        using (var a = area.Open())
        {
            l.BeginFigure(new Point(X(0), Y(values[0])), false, false);
            a.BeginFigure(new Point(X(0), baseY), true, true);
            for (var i = 1; i < values.Length; i++)
            {
                l.LineTo(new Point(X(i), Y(values[i])), true, true);
                a.LineTo(new Point(X(i), Y(values[i])), false, false);
            }

            a.LineTo(new Point(X(values.Length - 1), baseY), false, false);
        }

        dc.DrawGeometry(FillBrush, null, area);
        dc.DrawLine(BasePen, new Point(Pad, baseY), new Point(PlotRight, baseY));
        dc.DrawGeometry(null, LinePen, line);
        Dot(dc, new Point(X(values.Length - 1), Y(values[^1])));

        // Opis linii kapitału początkowego po stronie, po której nie zaczyna się krzywa.
        var start = Text($"kapitał początkowy {InitialCapital.ToString("#,0", TradeText.Numbers)}", LabelBrush);
        var startAbove = values[1] <= values[0];
        dc.DrawText(start, new Point(Pad + 2, startAbove ? Math.Max(0, baseY - start.Height - 2) : Math.Min(ActualHeight - start.Height, baseY + 2)));

        if (_hover is { } h && h < values.Length)
        {
            DrawTip(dc, h, new Point(X(h), Y(values[h])), values[h]);
        }
    }

    private void DrawTip(DrawingContext dc, int index, Point at, double equity)
    {
        dc.DrawLine(CrossPen, new Point(at.X, 0), new Point(at.X, ActualHeight));
        Dot(dc, at);
        var value = Text($"{((decimal)equity).ToString("#,0.00", TradeText.Numbers)} {Currency}", TextBrush, 13, FontWeights.SemiBold);
        string caption;
        if (index == 0)
        {
            caption = "kapitał początkowy";
        }
        else
        {
            var point = Points[index - 1];
            var change = point.Equity - (index > 1 ? Points[index - 2].Equity : InitialCapital);
            var time = TimeZoneInfo.ConvertTime(point.Time, Zone ?? TimeZoneInfo.Utc);
            caption = $"#{point.TradeNumber} · {time:dd.MM.yyyy HH:mm} · {TradeText.Signed(change, "#,0.00")}";
        }

        var detail = Text(caption, LabelBrush);
        var size = new Size(Math.Max(value.Width, detail.Width) + 16, value.Height + detail.Height + 10);
        var x = at.X + 12 + size.Width > PlotRight ? at.X - 12 - size.Width : at.X + 12;
        var y = Math.Clamp(at.Y - size.Height - 8, 2, Math.Max(2, ActualHeight - size.Height - 2));
        dc.DrawRoundedRectangle(TipBrush, CrossPen, new Rect(new Point(Math.Max(2, x), y), size), 4, 4);
        dc.DrawText(value, new Point(Math.Max(2, x) + 8, y + 4));
        dc.DrawText(detail, new Point(Math.Max(2, x) + 8, y + 5 + value.Height));
    }

    private static void Dot(DrawingContext dc, Point at) => dc.DrawEllipse(AccentBrush, RingPen, at, 5, 5);

    private static double NiceStep(double raw)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        return (raw / power) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 } * power;
    }

    private FormattedText Text(string text, Brush brush, double size = LabelSize, FontWeight? weight = null)
    {
        var result = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        result.SetFontWeight(weight ?? FontWeights.Normal);
        return result;
    }
}
