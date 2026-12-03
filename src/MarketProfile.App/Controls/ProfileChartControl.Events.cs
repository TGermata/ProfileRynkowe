using System.Windows;
using System.Windows.Media;
using MarketProfile.Core;

namespace MarketProfile.App.Controls;

/// <summary>
/// Wydarzenia kalendarza na wykresie TPO: zbliżające się – przezroczysty pas za najnowszym profilem (opis pionowo),
/// w widoku Split – w godzinie wydarzenia; minione – bledszy wąski pas w profilu, w którym wypadły.
/// </summary>
public sealed partial class ProfileChartControl
{
    private const double EventLabelSize = 11;

    // Miganie pasa zbliżającego się wydarzenia: zegar działa tylko, gdy któryś pas miga.
    private static readonly Brush StarFullBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F)));
    private static readonly Brush StarFullDimBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xD5, 0x4F)));
    private static readonly Brush StarEmptyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x6B, 0x73, 0x80)));

    /// <summary>
    /// Opis pasa z wagą: „★★☆ CPI 08:30 ET · za 12 min” – pełne gwiazdki złote (przy minionych przygaszone), puste szare,
    /// gwiazdki trochę większe i pogrubione.
    /// </summary>
    private FormattedText StarredText(EventBand band, double size, Brush brush, bool dim)
    {
        // Szczególnie ważne (★★★★) – cały opis i gwiazdki w kolorze wagi szczególnej, pogrubione.
        if (band.IsSpecial && (EventBands ?? EventBandOverlay.Empty).Special is { } special)
        {
            var specialText = CreateText(band.Text, size, special.Label, UiTypeface);
            specialText.SetFontWeight(FontWeights.Bold);
            specialText.SetFontSize(size + 2, 0, band.StarChars);
            return specialText;
        }

        var text = CreateText(band.Text, size, brush, UiTypeface);
        if (band.Importance <= 0)
        {
            return text;
        }

        var full = Math.Min(3, band.Importance);
        text.SetForegroundBrush(dim ? StarFullDimBrush : StarFullBrush, 0, full);
        text.SetForegroundBrush(StarEmptyBrush, full, 3 - full);
        text.SetFontSize(size + 2, 0, 3);
        text.SetFontWeight(FontWeights.Bold, 0, 3);
        return text;
    }

    private System.Windows.Threading.DispatcherTimer? _eventBlinkTimer;
    private bool _eventBlinkOn;

    private void UpdateEventBlinkTimer(EventBandOverlay? overlay)
    {
        if (overlay is not { AnyBlink: true })
        {
            _eventBlinkTimer?.Stop();
            _eventBlinkOn = false;
            return;
        }

        if (_eventBlinkTimer is null)
        {
            _eventBlinkTimer = new System.Windows.Threading.DispatcherTimer();
            _eventBlinkTimer.Tick += (_, _) =>
            {
                _eventBlinkOn = !_eventBlinkOn;
                InvalidateVisual();
            };
        }

        _eventBlinkTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(overlay.BlinkIntervalMs, 150, 2000));
        if (!_eventBlinkTimer.IsEnabled)
        {
            _eventBlinkTimer.Start();
        }
    }

    /// <summary>Wypełnienie pasa: w fazie „zapalonej” migania – mocniejsze; szczególnie ważne (★★★★) – w ich kolorze.</summary>
    private Brush UpcomingFill(EventBandOverlay overlay, bool blink, bool special)
    {
        var on = blink && _eventBlinkOn;
        if (special && overlay.Special is { } s)
        {
            return on ? s.BlinkFill : s.Fill;
        }

        return on && overlay.BlinkFill is { } strong ? strong : overlay.UpcomingFill;
    }

    /// <summary>Wypełnienie pasa minionego wydarzenia.</summary>
    private static Brush PastFill(EventBandOverlay overlay, bool special) =>
        special && overlay.Special is { } s ? s.PastFill : overlay.PastFill;

    /// <summary>Narysowane pasy wydarzeń (zakres x i opisy) – do opisu przy kursorze.</summary>
    private readonly List<(double Left, double Right, IReadOnlyList<string> Labels)> _eventBandHits = [];

    /// <summary>Zbliżające się wydarzenia: pas za najnowszym profilem albo – w rozbitym profilu – w godzinie wydarzenia.</summary>
    private void DrawUpcomingEventBand(DrawingContext dc, IReadOnlyList<LayoutColumn> layout, double chartRight)
    {
        var overlay = EventBands ?? EventBandOverlay.Empty;
        if (overlay.Upcoming.Count == 0 || layout.Count == 0)
        {
            return;
        }

        var newest = layout[^1];
        var sharedX = newest.X + newest.Width + 4;
        var shared = new List<EventBand>();
        foreach (var band in overlay.Upcoming)
        {
            if (SplitX(newest, band.Time, overlay.TpoPeriod) is { } x)
            {
                var width = Math.Max(_letterPx, 4);
                DrawBand(dc, UpcomingFill(overlay, band.Blink, band.IsSpecial), x, width);
                DrawVerticalLabels(dc, [band], x, width, overlay.LabelBrush);
            }
            else
            {
                shared.Add(band);
            }
        }

        if (shared.Count > 0 && sharedX < chartRight)
        {
            DrawBand(dc, UpcomingFill(overlay, shared.Any(b => b.Blink), shared.Any(b => b.IsSpecial)), sharedX, overlay.Width);
            DrawVerticalLabels(dc, shared, sharedX, overlay.Width, overlay.LabelBrush);
        }
    }

    /// <summary>Minione wydarzenia w kolumnie profilu, w którym wypadły (pod literami).</summary>
    private void DrawPastEventBands(DrawingContext dc, LayoutColumn column, double lettersX)
    {
        var overlay = EventBands ?? EventBandOverlay.Empty;
        if (overlay.Past.Count == 0)
        {
            return;
        }

        var profile = column.View.Snapshot;
        var partStart = PartStartOf(profile);
        var labels = new List<EventBand>();
        foreach (var band in overlay.Past)
        {
            if (band.Time < partStart || band.Time >= profile.SessionEnd || InLaterPart(profile, band.Time))
            {
                continue;
            }

            if (SplitX(column, band.Time, overlay.TpoPeriod) is { } x)
            {
                var width = Math.Max(_letterPx, 3);
                DrawBand(dc, PastFill(overlay, band.IsSpecial), x, width);
                DrawVerticalLabels(dc, [band], x, width, overlay.LabelBrush, dim: true);
            }
            else
            {
                labels.Add(band);
            }
        }

        if (labels.Count > 0)
        {
            // Zwykły widok: litery nie odpowiadają godzinom – wąski pas przy prawej krawędzi kolumny.
            var width = Math.Max(6, overlay.Width / 3);
            var x = column.X + column.Width - Gap - width;
            DrawBand(dc, PastFill(overlay, labels.Any(b => b.IsSpecial)), x, width);
            DrawVerticalLabels(dc, labels, x, Math.Max(width, labels.Count * 14), overlay.LabelBrush, dim: true);
        }
    }

    /// <summary>
    /// Wydarzenia całodniowe dnia handlowego profilu – poziome etykiety tuż pod nagłówkiem (jedna pod drugą),
    /// tylko w pierwszej części rozbitego profilu; przycięte do szerokości kolumny.
    /// </summary>
    private void DrawDayEventLabels(DrawingContext dc, LayoutColumn column)
    {
        var overlay = EventBands ?? EventBandOverlay.Empty;
        var profile = column.View.Snapshot;
        if (overlay.DayLabelList.Count == 0 || profile.PartNumber > 1)
        {
            return;
        }

        var labels = overlay.DayLabelList.Where(l => l.Date == profile.TradingDate).ToList();
        if (labels.Count == 0)
        {
            return;
        }

        var width = column.Width - Gap;
        dc.PushClip(new RectangleGeometry(new Rect(column.X, HeaderHeight, Math.Max(0, width), Math.Max(0, ActualHeight - HeaderHeight))));
        // Bez wpisu w _eventBandHits – trafienia są tylko po x, a etykieta nie powinna zasłaniać godziny kursora w całej kolumnie.
        var y = HeaderHeight + 3;
        var x = column.X + 3;
        foreach (var label in labels)
        {
            // Gwiazdki wagi jak przy pasach: „★★☆ ⚑ tytuł”.
            var text = StarredText(new EventBand(default, "⚑ " + label.Label, Importance: label.Importance), EventLabelSize,
                overlay.LabelBrush, dim: false);
            dc.DrawRoundedRectangle(TimerBackgroundBrush, null, new Rect(x - 2, y - 1, text.Width + 4, text.Height + 2), 3, 3);
            dc.DrawText(text, new Point(x, y));
            y += text.Height + 3;
        }

        dc.Pop();
    }

    /// <summary>Położenie godziny w rozbitym (Split) profilu – null, gdy kolumna nie jest rozbita albo godzina poza nią.</summary>
    private double? SplitX(LayoutColumn column, DateTime time, TimeSpan tpoPeriod)
    {
        var profile = column.View.Snapshot;
        var partStart = PartStartOf(profile);
        if (!column.View.IsExpanded || time < partStart || time >= profile.SessionEnd || tpoPeriod <= TimeSpan.Zero)
        {
            return null;
        }

        var lettersX = column.X + OpenSpace + IbBarWidth + IbGap;
        var periods = (time - partStart).Ticks / (double)tpoPeriod.Ticks;
        return lettersX + periods * _letterPx;
    }

    private static DateTime PartStartOf(ProfileSnapshot profile) => profile.PartStart == default ? profile.SessionStart : profile.PartStart;

    /// <summary>Czy godzina należy do późniejszej części tego samego (rozbitego) profilu.</summary>
    private bool InLaterPart(ProfileSnapshot profile, DateTime time)
    {
        var start = PartStartOf(profile);
        return _lastLayout.Any(c =>
        {
            var other = c.View.Snapshot;
            var otherStart = PartStartOf(other);
            return other.Session.Name == profile.Session.Name && other.SessionStart == profile.SessionStart &&
                   otherStart > start && otherStart <= time;
        });
    }

    private void DrawBand(DrawingContext dc, Brush fill, double x, double width) =>
        dc.DrawRectangle(fill, null, new Rect(Math.Round(x), HeaderHeight, Math.Max(1, width), Math.Max(0, ActualHeight - HeaderHeight)));

    /// <summary>Opisy pionowo (z góry na dół), obok siebie, wewnątrz pasa.</summary>
    private void DrawVerticalLabels(DrawingContext dc, IReadOnlyList<EventBand> bands, double x, double width, Brush brush, bool dim = false)
    {
        _eventBandHits.Add((x, x + Math.Max(width, 4), bands.Select(b => b.Text).ToList()));
        var size = dim ? EventLabelSize - 1 : EventLabelSize;
        var lineHeight = size + 5;
        var top = HeaderHeight + 6;
        for (var i = 0; i < bands.Count; i++)
        {
            var text = StarredText(bands[i], size, brush, dim);
            // Obrót o 90° wokół punktu (px, top): tekst biegnie w dół, a jego wysokość – w lewo od px.
            var px = x + Math.Min(width - 2, 2 + (i + 1) * lineHeight);
            dc.PushTransform(new RotateTransform(90, px, top));
            dc.DrawRoundedRectangle(TimerBackgroundBrush, null, new Rect(px - 2, top - 1, text.Width + 4, text.Height + 2), 3, 3);
            dc.DrawText(text, new Point(px, top));
            dc.Pop();
        }
    }
}
