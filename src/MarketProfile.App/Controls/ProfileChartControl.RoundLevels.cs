using System.Windows;
using System.Windows.Media;
using MarketProfile.Core;

namespace MarketProfile.App.Controls;

/// <summary>Równe poziomy (wielokrotności kroku instrumentu, np. 100) – tło wykresu, pod literami profili.</summary>
public sealed partial class ProfileChartControl
{
    private const double RoundLevelFontSize = 11;
    private const double RoundLevelMajorFontSize = 13;

    private static readonly Typeface RoundLevelTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static readonly Typeface RoundLevelMajorTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    /// <summary>Krok równych poziomów bieżącego instrumentu (0 = brak poziomów).</summary>
    public static readonly DependencyProperty RoundLevelStepProperty = DependencyProperty.Register(
        nameof(RoundLevelStep), typeof(decimal), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(0m, FrameworkPropertyMetadataOptions.AffectsRender));

    public decimal RoundLevelStep
    {
        get => (decimal)GetValue(RoundLevelStepProperty);
        set => SetValue(RoundLevelStepProperty, value);
    }

    private void DrawRoundLevels(DrawingContext dc, double chartRight)
    {
        _roundLevelBoxes.Clear();
        if (Appearance.RoundLevels is not { } style || ActualHeight <= HeaderHeight)
        {
            return;
        }

        var levels = RoundLevels.Visible(YToPrice(ActualHeight), YToPrice(HeaderHeight), RoundLevelStep, ActualHeight - HeaderHeight);
        foreach (var (price, isMajor) in levels)
        {
            var pen = isMajor ? style.MajorPen : style.MinorPen;
            var y = Math.Round(PriceToY(price)) + (pen.Thickness % 2 == 1 ? 0.5 : 0); // ostra linia na pikselach
            dc.DrawLine(pen, new Point(0, y), new Point(chartRight, y));

            if (!style.ShowPrice)
            {
                continue;
            }

            var text = isMajor
                ? CreateText(FormatPrice(price), RoundLevelMajorFontSize, style.MajorTextBrush, RoundLevelMajorTypeface)
                : CreateText(FormatPrice(price), RoundLevelFontSize, style.MinorTextBrush, RoundLevelTypeface);
            var top = y - pen.Thickness / 2 - 1 - text.Height;
            if (top >= HeaderHeight)
            {
                var x = style.PriceOnLeft ? 8 : chartRight - text.Width - 8;
                dc.DrawText(text, new Point(x, top));
                _roundLevelBoxes.Add(new LabelBox(x, top, x + text.Width, top + text.Height));
            }
        }
    }
}
