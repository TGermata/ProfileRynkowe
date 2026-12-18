using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.Core.Fundamentals;

namespace MarketProfile.App.Controls;

/// <summary>Słupek wykresu: nazwa, wartość, tekst wartości, rodzaj (kolor) i podpowiedź.</summary>
public sealed record BarChartItem(string Name, double Value, string Label, IndustryBarKind Kind, string ToolTip);

/// <summary>
/// Poziomy wykres słupkowy (porównanie spółki z branżą): wiersz = nazwa z lewej, słupek od osi zera (wartości ujemne
/// w lewo), wartość przy końcu słupka. Wybrana spółka – niebieska z pogrubioną nazwą, mediana – szara z przerywaną
/// linią przez cały wykres, pozostali – stonowany błękit. Podpowiedź wiersza – po najechaniu.
/// </summary>
public sealed class BarChartControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IReadOnlyList<BarChartItem>), typeof(BarChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(BarChartControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Słupki w kolejności rysowania (od góry).</summary>
    public IReadOnlyList<BarChartItem>? Items
    {
        get => (IReadOnlyList<BarChartItem>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    /// <summary>Tekst na środku, gdy nie ma słupków.</summary>
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    private const double MaxRowHeight = 28;
    private const double Padding = 10;
    private const double LabelGap = 6;
    private const double FontSize = 12;

    private static readonly Typeface UiTypeface = new("Segoe UI");
    private static readonly Typeface BoldTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
    private static readonly Brush StrongTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush MutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94)));
    private static readonly Brush CompanyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4F, 0x9D, 0xE0)));
    private static readonly Brush MedianBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94)));
    private static readonly Brush PeerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x6E, 0x8F)));
    private static readonly Brush HighlightBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x4F, 0x9D, 0xE0)));
    private static readonly Pen AxisPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x70)), 1));
    private static readonly Pen MedianPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xA0, 0xA8, 0xB4)), 1) { DashStyle = DashStyles.Dash });

    private double _rowHeight;
    private double _top;
    private int _hoverRow = -1;

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    public BarChartControl()
    {
        ToolTipService.SetInitialShowDelay(this, 200);
        ToolTipService.SetShowDuration(this, 30000);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));
        var items = Items;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (items is null || items.Count == 0)
        {
            var empty = Text(EmptyText, UiTypeface, MutedBrush, dpi, Math.Max(10, width - 2 * Padding));
            empty.TextAlignment = TextAlignment.Center;
            dc.DrawText(empty, new Point(Padding, Math.Max(Padding, (height - empty.Height) / 2)));
            return;
        }

        _rowHeight = Math.Min(MaxRowHeight, (height - 2 * Padding) / items.Count);
        _top = Padding + Math.Max(0, (height - 2 * Padding - _rowHeight * items.Count) / 2);
        if (_rowHeight < 8)
        {
            return;
        }

        var nameWidth = Math.Min(260, width * 0.35);
        var valueWidth = items.Max(i => Text(i.Label, BoldTypeface, TextBrush, dpi).Width) + LabelGap;
        var left = Padding + nameWidth + LabelGap;
        var right = width - Padding;
        var min = Math.Min(0, items.Min(i => i.Value));
        var max = Math.Max(0, items.Max(i => i.Value));
        if (max - min < 1e-12)
        {
            max = min + 1;
        }

        // Miejsce na etykiety: z prawej przy wartościach dodatnich, z lewej przy ujemnych.
        var plotLeft = left + (min < 0 ? valueWidth : 0);
        var plotRight = right - (max > 0 ? valueWidth : 0);
        if (plotRight - plotLeft < 20)
        {
            return;
        }

        double X(double v) => plotLeft + (v - min) / (max - min) * (plotRight - plotLeft);
        var zero = X(0);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var y = _top + i * _rowHeight;
            if (i == _hoverRow)
            {
                dc.DrawRectangle(HighlightBrush, null, new Rect(0, y, width, _rowHeight));
            }

            var isCompany = item.Kind == IndustryBarKind.Company;
            var name = Text(item.Name, isCompany ? BoldTypeface : UiTypeface,
                isCompany ? StrongTextBrush : item.Kind == IndustryBarKind.Median ? MutedBrush : TextBrush, dpi, nameWidth);
            name.TextAlignment = TextAlignment.Right;
            name.MaxLineCount = 1;
            name.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(name, new Point(Padding, y + (_rowHeight - name.Height) / 2));

            var barHeight = Math.Max(3, _rowHeight * 0.62);
            var x = X(item.Value);
            var bar = new Rect(Math.Min(zero, x), y + (_rowHeight - barHeight) / 2, Math.Max(1, Math.Abs(x - zero)), barHeight);
            dc.DrawRectangle(item.Kind switch
            {
                IndustryBarKind.Company => CompanyBrush,
                IndustryBarKind.Median => MedianBrush,
                _ => PeerBrush,
            }, null, bar);

            var label = Text(item.Label, isCompany ? BoldTypeface : UiTypeface, isCompany ? StrongTextBrush : TextBrush, dpi);
            var labelX = item.Value >= 0 ? bar.Right + LabelGap : bar.Left - LabelGap - label.Width;
            dc.DrawText(label, new Point(labelX, y + (_rowHeight - label.Height) / 2));

            if (item.Kind == IndustryBarKind.Median)
            {
                dc.DrawLine(MedianPen, new Point(x, _top), new Point(x, _top + items.Count * _rowHeight));
            }
        }

        dc.DrawLine(AxisPen, new Point(zero, _top - 2), new Point(zero, _top + items.Count * _rowHeight + 2));
    }

    private FormattedText Text(string text, Typeface typeface, Brush brush, double dpi, double maxWidth = 0)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, FontSize, brush, dpi);
        if (maxWidth > 0)
        {
            formatted.MaxTextWidth = maxWidth;
        }

        return formatted;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var items = Items;
        var row = -1;
        if (items is { Count: > 0 } && _rowHeight > 0)
        {
            var index = (int)Math.Floor((e.GetPosition(this).Y - _top) / _rowHeight);
            row = index >= 0 && index < items.Count ? index : -1;
        }

        if (row != _hoverRow)
        {
            _hoverRow = row;
            ToolTip = row >= 0 ? items![row].ToolTip : null;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverRow >= 0)
        {
            _hoverRow = -1;
            ToolTip = null;
            InvalidateVisual();
        }
    }
}
