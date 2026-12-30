using System.Windows.Media;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;

namespace MarketProfile.App.Controls;

/// <summary>Poziom średniej do narysowania na wykresie TPO: cena, opis i zamrożone pióro / pędzel.</summary>
/// <param name="LabelPosition">Strona wykresu, po której stoi opis.</param>
/// <param name="BandHeight">Szerokość paska w px (0 = linia).</param>
/// <param name="BandBrush">Wypełnienie paska (z kryciem paska); null = linia.</param>
/// <param name="Blink">Cena jest blisko średniej – linia / pasek miga.</param>
public sealed record TpoAverageLine(int Period, decimal Price, string Label, Pen Pen, Brush Brush, Brush AxisBrush,
    LabelPosition LabelPosition, double BandHeight = 0, Brush? BandBrush = null, bool Blink = false);

/// <summary>
/// Średnie kroczące z wykresu dziennego (wartości „na dziś”) rysowane jako linie poziome na wykresie TPO
/// razem ze sposobem opisu z ustawień.
/// </summary>
public sealed record TpoAverageOverlay(
    IReadOnlyList<TpoAverageLine> Lines,
    bool ShowAxisLabel,
    double FontSize,
    int BlinkIntervalMs = 500)
{
    public static TpoAverageOverlay Empty { get; } = new([], false, 11);

    /// <summary>Czy którakolwiek linia miga.</summary>
    public bool AnyBlink => Lines.Any(l => l.Blink);

    /// <summary>
    /// Buduje linie dla podanych wartości średnich (okres → wartość; brak wartości = za mało świec – bez linii).
    /// </summary>
    /// <param name="periodLevels">Poziomy poprzedniego tygodnia / miesiąca (rodzaj → cena; brak = bez linii).</param>
    public static TpoAverageOverlay Create(TpoAveragesStyle style, IReadOnlyList<MovingAverageStyle> averages,
        Func<int, decimal?> valueFor, decimal tickSize, decimal lastPrice,
        PeriodLevelsSettings? periodLevels = null, Func<PeriodLevelKind, decimal?>? periodValueFor = null)
    {
        var lines = new List<TpoAverageLine>();
        var factory = new LineFactory(style, tickSize, lastPrice);
        if (style.Enabled)
        {
            foreach (var average in averages.Where(a => a.ShowOnTpo && a.Period >= 1))
            {
                if (valueFor(average.Period) is { } value)
                {
                    lines.Add(factory.Create(average.Period, value, average.EffectiveTpoLabel, average.EffectiveTpoColor, style.Opacity,
                        Math.Clamp(average.TpoThickness, 1, 10), average.TpoLineStyle, average.TpoShape,
                        average.TpoBandHeight, average.TpoBandOpacity, average.TpoBlink, style.LabelPosition));
                }
            }
        }

        if (periodLevels is { Enabled: true } && periodValueFor is not null)
        {
            foreach (var level in periodLevels.Ordered.Where(l => l.ShowOnTpo))
            {
                if (periodValueFor(level.Kind) is { } value)
                {
                    lines.Add(factory.Create(0, value, level.EffectiveLabel, level.Color, periodLevels.Opacity,
                        Math.Clamp(level.Thickness, 0.5, 10), level.LineStyle, level.Shape,
                        level.BandHeight, level.BandOpacity, level.Blink, periodLevels.LabelPosition));
                }
            }
        }

        return lines.Count == 0
            ? Empty
            : new TpoAverageOverlay(lines, style.ShowAxisLabel, Math.Clamp(style.FontSize, 7, 24),
                Math.Clamp(style.BlinkIntervalMs, 150, 2000));
    }

    /// <summary>Buduje linię poziomu (pióro, pasek, opis z wartością, miganie) ze wspólnych ustawień opisu.</summary>
    private sealed class LineFactory(TpoAveragesStyle style, decimal tickSize, decimal lastPrice)
    {
        private readonly decimal _blinkDistance = Math.Clamp(style.BlinkDistanceTicks, 1, 400) * tickSize;

        /// <param name="opacity">Krycie linii i opisu (%).</param>
        public TpoAverageLine Create(int period, decimal value, string label, string color, int opacity, double thickness,
            LineStyle lineStyle, TpoAverageShape shape, int bandHeight, int bandOpacity, bool blink,
            LabelPosition labelPosition)
        {
            var brush = Frozen(ColorUtil.ToBrush(color, Math.Clamp(opacity, 10, 100), "#F0C030"));
            var pen = Frozen(new Pen(brush, thickness) { DashStyle = ChartStyle.ToDashStyle(lineStyle) });
            if (style.ShowValueInLabel)
            {
                label += " " + PriceFormat.Format(value, tickSize);
            }

            var band = shape == TpoAverageShape.Band;
            return new TpoAverageLine(period, value, label, pen, brush,
                Frozen(ColorUtil.ToBrush(color, 100, "#F0C030")),
                labelPosition,
                band ? Math.Clamp(bandHeight, 2, 60) : 0,
                band ? Frozen(ColorUtil.ToBrush(color, Math.Clamp(bandOpacity, 5, 100), "#F0C030")) : null,
                // Cena zbliżyła się do poziomu – linia miga (jeśli włączone w ustawieniach).
                style.BlinkEnabled && blink && Math.Abs(lastPrice - value) <= _blinkDistance);
        }
    }

    /// <summary>Czy dwie nakładki rysują to samo (żeby nie odświeżać wykresu bez potrzeby).</summary>
    public bool SameAs(TpoAverageOverlay other) =>
        ShowAxisLabel == other.ShowAxisLabel && FontSize == other.FontSize &&
        BlinkIntervalMs == other.BlinkIntervalMs &&
        Lines.Count == other.Lines.Count &&
        Lines.Zip(other.Lines).All(p => p.First.Price == p.Second.Price && p.First.Label == p.Second.Label &&
                                         p.First.LabelPosition == p.Second.LabelPosition &&
                                         p.First.Pen.Thickness == p.Second.Pen.Thickness &&
                                         p.First.BandHeight == p.Second.BandHeight && p.First.Blink == p.Second.Blink &&
                                         p.First.BandBrush?.ToString() == p.Second.BandBrush?.ToString() &&
                                         p.First.Brush.ToString() == p.Second.Brush.ToString() &&
                                         p.First.Pen.DashStyle.Dashes.SequenceEqual(p.Second.Pen.DashStyle.Dashes));

    private static T Frozen<T>(T freezable) where T : System.Windows.Freezable
    {
        if (freezable.CanFreeze)
        {
            freezable.Freeze();
        }

        return freezable;
    }
}
