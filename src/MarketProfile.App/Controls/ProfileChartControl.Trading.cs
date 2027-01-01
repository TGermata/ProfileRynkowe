using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MarketProfile.Core;
using MarketProfile.Core.Trading;

namespace MarketProfile.App.Controls;

/// <summary>
/// Handel na wykresie (wirtualne konto): linie pozycji i zleceń z etykietami, zmiana ceny myszą, tworzenie SL i TP
/// uchwytami z etykiety, zamykanie krzyżykiem i menu „Handel”. Linie są na osobnej warstwie – wynik zmienia się co chwilę,
/// a profile nie są wtedy przerysowywane. Nie mają nic wspólnego z liniami cenowymi (<see cref="Lines"/>): cofanie i usuwanie
/// linii nie dotyka zleceń.
/// </summary>
public sealed partial class ProfileChartControl
{
    public static readonly DependencyProperty TradingProperty = DependencyProperty.Register(
        nameof(Trading), typeof(TradingOverlay), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((ProfileChartControl)d).OnTradingChanged(e.OldValue as TradingOverlay)));

    /// <summary>Pozycja i zlecenia; null – bez handlu.</summary>
    public TradingOverlay? Trading
    {
        get => (TradingOverlay?)GetValue(TradingProperty);
        set => SetValue(TradingProperty, value);
    }

    public static readonly DependencyProperty ShownTradeProperty = DependencyProperty.Register(
        nameof(ShownTrade), typeof(TradeMark), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, (d, e) => ((ProfileChartControl)d).OnShownTradeChanged(e.NewValue as TradeMark)));

    /// <summary>Transakcja wybrana w dzienniku – wyróżniona na wykresie; null – żadna.</summary>
    public TradeMark? ShownTrade
    {
        get => (TradeMark?)GetValue(ShownTradeProperty);
        set => SetValue(ShownTradeProperty, value);
    }

    /// <summary>Wpisanie dokładnej ceny i ilości: linia, opis, cena, ilość (null – ilości nie zmienia się tutaj).</summary>
    public event Action<TradeLineRef, string, decimal, int?>? EditTradeLineRequested;

    private const double TradeLabelHeight = 20;
    private const double TradeLabelMargin = 14;   // odstęp etykiety od osi cen
    private const double TradeDragThreshold = 3;  // krótszy ruch to kliknięcie

    private static readonly Brush TradeBuyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5C, 0xB8, 0x5C)));
    private static readonly Brush TradeSellBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0x5D, 0x68)));
    private static readonly Brush TradeStopBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0x9A, 0x4A)));
    private static readonly Brush TradeTargetBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3F, 0xB6, 0xD0))); // inny niż zielony long
    private static readonly Brush TradeProfitBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x45, 0xC4, 0x86)));
    private static readonly Brush TradeLossBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0x7A, 0x84)));
    private static readonly Brush TradeProfitArea = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 0x45, 0xC4, 0x86)));
    private static readonly Brush TradeLossArea = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 0xF0, 0x7A, 0x84)));
    private static readonly Brush TradeLabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xF4, 0x1E, 0x22, 0x29)));
    private static readonly Brush TradeHoverBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x46, 0x50, 0x62)));
    private static readonly Brush TradeTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF0)));
    private static readonly Pen TradeOutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)), 1));
    private static readonly DashStyle TradeDash = Frozen(new DashStyle([6, 4], 0));

    private enum TradeAction
    {
        None,
        AddStop,
        AddTarget,
        Remove,
    }

    /// <summary>Linia do narysowania. <paramref name="Entry"/> i <paramref name="Sign"/> – wejście, którego dotyczy SL / TP.</summary>
    private sealed record TradeLine(TradeLineRef Ref, OrderRole Role, string Name, decimal Price, int Quantity, Brush Brush,
        decimal Entry, int Sign)
    {
        /// <summary>Zysk albo strata w etykiecie (pozycja – bieżący wynik, SL / TP – przewidywany).</summary>
        public decimal? Points { get; init; }

        /// <summary>Pozycja albo oczekujące wejście, do którego należy linia.</summary>
        public int Owner { get; init; }
        public bool CanAddStop { get; init; }
        public bool CanAddTarget { get; init; }

        /// <summary>Zlecenie zamknięcia już czeka albo linia dopiero powstaje – bez przycisków.</summary>
        public bool IsDraft { get; init; }
    }

    private sealed record TradeSegment(TradeAction Action, Rect Rect);

    private sealed record TradeHit(TradeLine Line, double Y, Rect Label, IReadOnlyList<TradeSegment> Segments);

    /// <summary>Przeciąganie: istniejącej linii albo – z <paramref name="NewRole"/> – nowego SL / TP z uchwytu.</summary>
    private sealed record TradeDrag(TradeLine Line, OrderRole? NewRole, Point Start, double GrabOffset);

    private readonly OverlayVisual _tradingLayer = new();
    private readonly List<TradeHit> _tradeHits = [];
    private TradeDrag? _tradeDrag;
    private decimal? _tradeDraft;                               // cena w trakcie przeciągania (null – jeszcze nie ruszono)
    private (TradeLineRef Line, TradeAction Action)? _tradePressed; // wciśnięty ✕ (działa po puszczeniu na tym samym miejscu)
    private (TradeLineRef Line, TradeAction Action)? _tradeHover;
    private (string Text, Point At)? _tradeMessage;
    private DispatcherTimer? _tradeMessageTimer;
    private bool _tradeJustPlaced; // drugie kliknięcie dwukliku po wstawieniu zlecenia niczego nie robi

    private void OnShownTradeChanged(TradeMark? mark)
    {
        if (mark is null)
        {
            ClearHighlight();
        }

        UpdateLinesLayer();
    }

    /// <summary>Przewija wykres do transakcji i podświetla jej profil. False – profilu nie ma na wykresie.</summary>
    public bool ShowTrade(TradeMark mark)
    {
        var local = TimeZoneInfo.ConvertTime(mark.Trade.OpenedAt, mark.Zone).DateTime;
        if (Profiles?.FirstOrDefault(p => p.IsVisible && p.Snapshot.Periods.Count > 0 && local >= p.Snapshot.Periods[0].Start && local <= p.Snapshot.Periods[^1].End) is not { } view ||
            !ShowProfile(view.Snapshot.Session.Name, view.Snapshot.SessionStart))
        {
            return false;
        }

        _manualCenter = (mark.Trade.EntryPrice + mark.Trade.ExitPrice) / 2;
        return true;
    }

    private void OnTradingChanged(TradingOverlay? old)
    {
        // Zlecenie zrealizowane albo zmienione w trakcie przeciągania – przerywamy, bo poziom już nie istnieje.
        if (_tradeDrag is { } drag && !TradeLines(Trading, null, null).Any(l => l.Ref == drag.Line.Ref && l.Owner == drag.Line.Owner && l.Sign == drag.Line.Sign && l.Quantity == drag.Line.Quantity))
        {
            CancelTradeDrag();
        }

        UpdateTradingLayer();
        if (!ReferenceEquals(old?.View.State.Fills, Trading?.View.State.Fills) || old?.HideHistory != Trading?.HideHistory)
        {
            UpdateLinesLayer(); // strzałki wejść i wyjść
        }
    }

    // =====================================================================
    // Linie
    // =====================================================================

    /// <summary>Linie pozycji i zleceń; przeciągana (<paramref name="drag"/>) – na cenie <paramref name="draft"/>.</summary>
    private static IEnumerable<TradeLine> TradeLines(TradingOverlay? overlay, TradeDrag? drag, decimal? draft)
    {
        if (overlay is null)
        {
            yield break;
        }

        decimal PriceOf(TradeLineRef line, decimal price) => drag is { NewRole: null } d && d.Line.Ref == line && draft is { } p ? p : price;

        var view = overlay.View;
        var orders = view.State.Orders;
        foreach (var position in view.State.Positions)
        {
            int Covered(OrderRole role) => orders.Where(o => o.Role == role && o.Group == position.Id).Sum(o => o.Quantity);

            // Numer pozycji (ten sam co w panelu) – tylko gdy jest ich więcej, żeby było widać, czyje są SL i TP.
            var number = view.State.Positions.Count > 1 ? $"#{position.Number} " : string.Empty;
            yield return new TradeLine(new TradeLineRef(TradeLineKind.Position, position.Id), OrderRole.Entry,
                number + (position.Sign > 0 ? "Long" : "Short"), position.EntryPrice, position.Size,
                position.Sign > 0 ? TradeBuyBrush : TradeSellBrush, position.EntryPrice, position.Sign)
            {
                Owner = position.Id,
                Points = view.LastPrice is { } last ? position.PointsAt(last) : 0,
                CanAddStop = Covered(OrderRole.StopLoss) < position.Size,
                CanAddTarget = Covered(OrderRole.TakeProfit) < position.Size,
            };

            foreach (var order in orders.Where(o => o.IsProtective && o.Group == position.Id))
            {
                var line = new TradeLineRef(TradeLineKind.Order, order.Id);
                var level = ProtectiveLine(line, order.Role, PriceOf(line, order.Price), order.Quantity, position.EntryPrice, position.Sign, position.Id);
                yield return level with { Name = number + level.Name };
            }
        }

        foreach (var order in orders.Where(o => o is { Role: OrderRole.Entry, Type: not OrderType.Market }))
        {
            var line = new TradeLineRef(TradeLineKind.Order, order.Id);
            var entry = PriceOf(line, order.Price);
            var name = (order.Side == OrderSide.Buy ? "Kup " : "Sprzedaj ") + (order.Type == OrderType.Limit ? "limit" : "stop");
            yield return new TradeLine(line, OrderRole.Entry, name, entry, order.Quantity,
                order.Side == OrderSide.Buy ? TradeBuyBrush : TradeSellBrush, entry, order.Sign)
            {
                Owner = order.Id,
                CanAddStop = order.Bracket.StopLoss is null,
                CanAddTarget = order.Bracket.TargetQuantity < order.Quantity,
            };

            // SL i TP jadą razem z przesuwanym wejściem.
            decimal LevelPrice(ProtectiveLevel level, int direction) =>
                level.PriceFrom(entry, direction) + (level.IsOffset ? 0 : entry - order.Price);

            if (order.Bracket.StopLoss is { } stop)
            {
                var reference = new TradeLineRef(TradeLineKind.EntryStop, order.Id);
                yield return ProtectiveLine(reference, OrderRole.StopLoss, PriceOf(reference, LevelPrice(stop, -order.Sign)), order.Quantity, entry, order.Sign, order.Id);
            }

            for (var i = 0; i < order.Bracket.TakeProfits.Count; i++)
            {
                var leg = order.Bracket.TakeProfits[i];
                var reference = new TradeLineRef(TradeLineKind.EntryTarget, order.Id, i);
                yield return ProtectiveLine(reference, OrderRole.TakeProfit, PriceOf(reference, LevelPrice(leg.Level, order.Sign)), leg.Quantity, entry, order.Sign, order.Id);
            }
        }

        // Nowy SL / TP ciągnięty z uchwytu.
        if (drag is { NewRole: { } role } && draft is { } price)
        {
            yield return ProtectiveLine(drag.Line.Ref, role, price, drag.Line.Quantity, drag.Line.Entry, drag.Line.Sign, drag.Line.Owner) with { IsDraft = true };
        }
    }

    private static TradeLine ProtectiveLine(TradeLineRef line, OrderRole role, decimal price, int quantity, decimal entry, int sign, int owner) =>
        new(line, role, role == OrderRole.StopLoss ? "SL" : "TP", price, quantity,
            role == OrderRole.StopLoss ? TradeStopBrush : TradeTargetBrush, entry, sign)
        {
            Owner = owner,
            Points = (price - entry) * sign,
        };

    /// <summary>Przerysowuje warstwę handlu.</summary>
    private void UpdateTradingLayer()
    {
        using var dc = _tradingLayer.RenderOpen();
        _tradeHits.Clear();
        if (!_hasData || Trading is not { } trading || ActualWidth <= AxisWidth)
        {
            return;
        }

        var chartRight = ActualWidth - AxisWidth;
        var lines = TradeLines(trading, _tradeDrag, _tradeDraft).ToList();
        lines.AddRange(PlacementLines(trading));
        var dragged = _tradeDraft is null || _tradeDrag is not { } drag ? null
            : drag.NewRole is null ? lines.Find(l => l.Ref == drag.Line.Ref) : lines.Find(l => l.IsDraft);

        dc.PushClip(new RectangleGeometry(new Rect(0, HeaderHeight, chartRight, Math.Max(0, ActualHeight - HeaderHeight))));
        if (dragged is not null)
        {
            DrawTradeDragBackground(dc, chartRight, dragged);
        }

        var visible = lines.Where(l => PriceToY(l.Price) is var y && y >= HeaderHeight && y <= ActualHeight).ToList();
        foreach (var line in visible)
        {
            var y = Math.Round(PriceToY(line.Price)) + 0.5;
            var pen = new Pen(line.Brush, 1.2);
            if (line.Ref.Kind != TradeLineKind.Position || line.IsDraft)
            {
                pen.DashStyle = TradeDash;
            }

            // SL i TP wejścia, którego jeszcze nie ma – bledsze niż poziomy otwartej pozycji.
            dc.PushOpacity(line.Ref.Kind is TradeLineKind.EntryStop or TradeLineKind.EntryTarget ? 0.5 : 1);
            dc.DrawLine(pen, new Point(0, y), new Point(chartRight, y));
            dc.Pop();
        }

        // Etykiety od góry: nakładające się są rozsuwane w dół, przeciągana zostaje przy swojej linii i jest na wierzchu.
        var bottom = HeaderHeight;
        foreach (var line in visible.Where(l => l != dragged).OrderByDescending(l => l.Price))
        {
            var top = Math.Max(PriceToY(line.Price) - TradeLabelHeight / 2, bottom);
            _tradeHits.Add(DrawTradeLabel(dc, chartRight, top, line, trading, line is { IsDraft: true, Role: OrderRole.Entry } ? FormatPrice(line.Price) : null));
            bottom = top + TradeLabelHeight + 2;
        }

        if (dragged is not null && visible.Contains(dragged))
        {
            _tradeHits.Add(DrawTradeLabel(dc, chartRight, PriceToY(dragged.Price) - TradeLabelHeight / 2, dragged, trading, TradeDragText(trading, lines, dragged)));
        }

        if (_tradeMessage is { } message)
        {
            DrawTradeMessage(dc, chartRight, message.Text, message.At);
        }

        dc.Pop();

        foreach (var line in visible)
        {
            DrawAxisLabel(dc, chartRight, PriceToY(line.Price), line.Price, line.Brush);
        }
    }

    /// <summary>Stare miejsce linii i pole zysku albo straty między wejściem a przeciąganym poziomem.</summary>
    private void DrawTradeDragBackground(DrawingContext dc, double chartRight, TradeLine line)
    {
        if (_tradeDrag is { NewRole: null } drag)
        {
            var old = Math.Round(PriceToY(drag.Line.Price)) + 0.5;
            dc.PushOpacity(0.4);
            dc.DrawLine(new Pen(line.Brush, 1) { DashStyle = DashStyles.Dot }, new Point(0, old), new Point(chartRight, old));
            dc.Pop();
        }

        if (line.Role != OrderRole.Entry)
        {
            var entry = PriceToY(line.Entry);
            var level = PriceToY(line.Price);
            dc.DrawRectangle(line.Points >= 0 ? TradeProfitArea : TradeLossArea, null,
                new Rect(0, Math.Min(entry, level), chartRight, Math.Abs(entry - level)));
        }
    }

    /// <summary>Dodatkowy opis przy przeciąganiu: cena, odległość i zysk do ryzyka.</summary>
    private string TradeDragText(TradingOverlay trading, List<TradeLine> lines, TradeLine line)
    {
        var text = FormatPrice(line.Price);
        if (line.Role == OrderRole.Entry)
        {
            return text;
        }

        // Druga jednostka obok tej z etykiety.
        text += "   " + TradeText.Profit(trading.View.Rules, !trading.InCurrency, line.Points ?? 0, line.Quantity);
        bool SameEntry(TradeLine other) => other != line && other.Owner == line.Owner;
        var opposite = lines.Where(SameEntry).FirstOrDefault(l => l.Role == (line.Role == OrderRole.StopLoss ? OrderRole.TakeProfit : OrderRole.StopLoss));
        var risk = line.Role == OrderRole.StopLoss ? line.Points : opposite?.Points;
        var reward = line.Role == OrderRole.StopLoss ? opposite?.Points : line.Points;
        return risk < 0 && reward > 0 ? $"{text}   Z/R {(reward.Value / -risk.Value).ToString("0.0", TradeText.Numbers)}" : text;
    }

    /// <summary>
    /// Etykieta przy prawej krawędzi. Przyciski są po prawej stronie, więc zmiana szerokości wyniku ich nie przesuwa.
    /// </summary>
    private TradeHit DrawTradeLabel(DrawingContext dc, double chartRight, double top, TradeLine line, TradingOverlay trading, string? dragText)
    {
        var parts = new List<(FormattedText Text, TradeAction Action, bool Fill)>
        {
            (CreateText($"{line.Name} {line.Quantity}", 11, Brushes.Black, UiTypeface), TradeAction.None, true),
        };
        if (line.Points is { } points)
        {
            var brush = points > 0 ? TradeProfitBrush : points < 0 ? TradeLossBrush : TradeTextBrush;
            parts.Add((CreateText(TradeText.Profit(trading.View.Rules, trading.InCurrency, points, line.Quantity), 11, brush, UiTypeface), TradeAction.None, false));
        }

        if (dragText is not null)
        {
            parts.Add((CreateText(dragText, 11, TradeTextBrush, UiTypeface), TradeAction.None, false));
        }
        else if (!line.IsDraft)
        {
            if (line.CanAddTarget)
            {
                parts.Add((CreateText("TP", 11, TradeTargetBrush, UiTypeface), TradeAction.AddTarget, false));
            }

            if (line.CanAddStop)
            {
                parts.Add((CreateText("SL", 11, TradeStopBrush, UiTypeface), TradeAction.AddStop, false));
            }

            parts.Add((CreateText("✕", 11, TradeTextBrush, SymbolTypeface), TradeAction.Remove, false));
        }

        var width = parts.Sum(p => p.Text.Width + 12);
        var left = LabelPlacement.FindLeft(_occupied, top, top + TradeLabelHeight, width,
            preferred: Math.Max(0, chartRight - TradeLabelMargin - width), moveLeft: true, min: 0, max: chartRight);
        var rect = new Rect(left, top, width, TradeLabelHeight);
        var border = new Pen(line.Brush, 1);
        dc.DrawRoundedRectangle(TradeLabelBackground, border, rect, 3, 3);

        var segments = new List<TradeSegment>();
        var x = left;
        for (var i = 0; i < parts.Count; i++)
        {
            var (text, action, fill) = parts[i];
            var segment = new Rect(x, top, text.Width + 12, TradeLabelHeight);
            if (fill)
            {
                dc.DrawRoundedRectangle(line.Brush, null, segment, 3, 3);
            }
            else if (action != TradeAction.None && _tradeHover == (line.Ref, action))
            {
                dc.DrawRectangle(TradeHoverBrush, null, Rect.Inflate(segment, -1, -1));
            }

            if (i > 1)
            {
                dc.DrawLine(SeparatorPen, new Point(x, top + 4), new Point(x, top + TradeLabelHeight - 4));
            }

            dc.DrawText(text, new Point(x + 6, top + (TradeLabelHeight - text.Height) / 2));
            segments.Add(new TradeSegment(action, segment));
            x += segment.Width;
        }

        return new TradeHit(line, PriceToY(line.Price), rect, segments);
    }

    private void DrawTradeMessage(DrawingContext dc, double chartRight, string message, Point at)
    {
        var text = CreateText(message, 12, TradeLossBrush, UiTypeface);
        var rect = new Rect(0, 0, text.Width + 16, text.Height + 8);
        rect.Offset(Math.Clamp(at.X + 14, 0, Math.Max(0, chartRight - rect.Width)),
            Math.Clamp(at.Y + 14, HeaderHeight, Math.Max(HeaderHeight, ActualHeight - rect.Height)));
        dc.DrawRoundedRectangle(TradeLabelBackground, new Pen(TradeLossBrush, 1), rect, 3, 3);
        dc.DrawText(text, new Point(rect.X + 8, rect.Y + 4));
    }

    /// <summary>Wynik polecenia: powód odrzucenia pokazujemy na chwilę przy myszy.</summary>
    private void ShowTradeResult(TradingResult result, Point at)
    {
        _tradeMessageTimer?.Stop();
        _tradeMessage = result is { Ok: false, Error: { Length: > 0 } error } ? (error, at) : null;
        if (_tradeMessage is not null)
        {
            if (_tradeMessageTimer is null)
            {
                _tradeMessageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _tradeMessageTimer.Tick += (_, _) =>
                {
                    _tradeMessageTimer.Stop();
                    _tradeMessage = null;
                    UpdateTradingLayer();
                };
            }

            _tradeMessageTimer.Start();
        }

        UpdateTradingLayer();
    }

    // =====================================================================
    // Wejścia i wyjścia na profilach
    // =====================================================================

    /// <summary>Strzałki realizacji (▲ kupno, ▼ sprzedaż) i linie łączące wejście z wyjściem w kolorze wyniku.</summary>
    private void DrawTradeMarkers(DrawingContext dc)
    {
        if (_columns.Count == 0)
        {
            return;
        }

        if (Trading is { } trading)
        {
            DrawAccountMarkers(dc, trading);
        }

        if (ShownTrade is not { } mark)
        {
            return;
        }

        // Oglądana transakcja: gruba linia i kółka na wejściu i wyjściu, nad strzałkami konta.
        var (shown, isLong) = (mark.Trade, mark.Trade.Direction > 0);
        var entry = TradePoint(shown.OpenedAt, shown.EntryPrice, mark.Zone);
        var exit = TradePoint(shown.ClosedAt, shown.ExitPrice, mark.Zone);
        if (entry is { } a && exit is { } b)
        {
            dc.DrawLine(new Pen(TradeOutlinePen.Brush, 6), a, b);
            dc.DrawLine(new Pen(shown.NetProfit >= 0 ? TradeProfitBrush : TradeLossBrush, 3), a, b);
        }

        foreach (var (point, isBuy) in new[] { (entry, isLong), (exit, !isLong) })
        {
            if (point is { } tip)
            {
                DrawTradeArrow(dc, tip, isBuy);
                dc.DrawEllipse(null, new Pen(TradeOutlinePen.Brush, 5), tip, 11, 11);
                dc.DrawEllipse(null, new Pen(Brushes.White, 2), tip, 11, 11);
            }
        }
    }

    private void DrawAccountMarkers(DrawingContext dc, TradingOverlay trading)
    {
        if (trading.HideHistory)
        {
            // Bez historii zostają tylko wejścia pozycji, które są jeszcze otwarte.
            foreach (var position in trading.View.State.Positions)
            {
                if (TradePoint(position.OpenedAt, position.EntryPrice, trading.Zone) is { } entry)
                {
                    DrawTradeArrow(dc, entry, position.Sign > 0);
                }
            }

            return;
        }

        foreach (var trade in trading.View.State.Trades)
        {
            if (TradePoint(trade.OpenedAt, trade.EntryPrice, trading.Zone) is { } from && TradePoint(trade.ClosedAt, trade.ExitPrice, trading.Zone) is { } to)
            {
                dc.DrawLine(new Pen(trade.NetProfit >= 0 ? TradeProfitBrush : TradeLossBrush, 1.5) { DashStyle = DashStyles.Dash }, from, to);
            }
        }

        foreach (var fill in trading.View.State.Fills)
        {
            if (TradePoint(fill.Time, fill.Price, trading.Zone) is { } tip)
            {
                DrawTradeArrow(dc, tip, fill.Side == OrderSide.Buy);
            }
        }
    }

    private static void DrawTradeArrow(DrawingContext dc, Point tip, bool isBuy)
    {
        var baseY = tip.Y + (isBuy ? 10 : -10);
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(tip, isFilled: true, isClosed: true);
            g.LineTo(new Point(tip.X - 6, baseY), true, false);
            g.LineTo(new Point(tip.X + 6, baseY), true, false);
        }

        arrow.Freeze();
        dc.DrawGeometry(isBuy ? TradeBuyBrush : TradeSellBrush, TradeOutlinePen, arrow);
    }

    /// <summary>Miejsce ceny i czasu na narysowanych profilach: litera okresu, w którym to było. Null – profilu nie widać.</summary>
    private Point? TradePoint(DateTimeOffset time, decimal price, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(time, zone).DateTime;
        var row = ToRow(price, _lastRowHeight);
        Point? fallback = null;
        foreach (var column in _columns)
        {
            var profile = column.Profile;
            if (profile.Periods.Count == 0 || local < profile.Periods[0].Start || local > profile.Periods[^1].End)
            {
                continue;
            }

            var level = profile.Levels.FirstOrDefault(l => l.Price == row);
            // Świeca 1-min jest rozliczana po zamknięciu – jej ostatnia chwila należy jeszcze do kończącego się okresu.
            foreach (var period in profile.Periods.Where(p => local >= p.Start && local <= p.End))
            {
                var index = column.IsExpanded ? period.Index - profile.FirstPeriod : LetterIndex(level, period.Index);
                var point = new Point(column.LettersX + ((index >= 0 ? index : 0) + 0.5) * _letterPx, PriceToY(price));
                if (index >= 0 && level?.Periods.Contains(period.Index) == true)
                {
                    return point;
                }

                fallback ??= point;
            }
        }

        return fallback;
    }

    private static int LetterIndex(PriceLevel? level, int period)
    {
        for (var i = 0; i < level?.Periods.Count; i++)
        {
            if (level.Periods[i] == period)
            {
                return i;
            }
        }

        return -1;
    }

    // =====================================================================
    // Mysz
    // =====================================================================

    /// <summary>Zlecenie oczekujące pod kursorem; limit czy stop wynika z położenia względem ceny. Null – nic nie jest wstawiane.</summary>
    private (OrderSide Side, OrderType Type, decimal Price, bool IsAtMarket)? PlacementAt(Point? position)
    {
        if (!_hasData || Trading is not { View.LastPrice: { } last, Commands.PlacingSide: { } side } || position is not { } p ||
            p.X < 0 || p.X > ActualWidth - AxisWidth || p.Y < HeaderHeight || p.Y > ActualHeight)
        {
            return null;
        }

        var price = YToTickPrice(p.Y);
        return (side, price < last == (side == OrderSide.Buy) ? OrderType.Limit : OrderType.Stop, price, price == last);
    }

    /// <summary>Podgląd wstawianego zlecenia z SL i TP z panelu – te same linie co po wstawieniu, ale bez przycisków.</summary>
    private IEnumerable<TradeLine> PlacementLines(TradingOverlay trading)
    {
        if (PlacementAt(_cursorPosition) is not { IsAtMarket: false } placement)
        {
            return [];
        }

        var order = new TradingOrder
        {
            Id = -1, Side = placement.Side, Type = placement.Type, Quantity = trading.Commands.OrderQuantity, Price = placement.Price,
            Bracket = trading.Commands.OrderBracket, PlacedAt = default,
        };
        var preview = trading with { View = trading.View with { State = new TradingState { Cash = 0, Orders = [order] } } };
        return TradeLines(preview, null, null).Select(l => l with { IsDraft = true });
    }

    /// <summary>Kliknięcie ceny w trakcie wstawiania zlecenia (true – obsłużone).</summary>
    private bool TryPlaceOrder(Point position, int clickCount)
    {
        if (clickCount == 2 && _tradeJustPlaced)
        {
            return true;
        }

        _tradeJustPlaced = false;
        if (PlacementAt(position) is not { } placement || Trading?.Commands is not { } commands)
        {
            return false;
        }

        var result = placement.IsAtMarket
            ? TradingResult.Fail("Kliknij powyżej albo poniżej bieżącej ceny")
            : commands.PlaceAt(placement.Side, placement.Type, placement.Price);
        if (result.Ok)
        {
            _tradeJustPlaced = true;
            commands.StopPlacing();
        }

        ShowTradeResult(result, position);
        return true;
    }

    /// <summary>Ruch myszy w trakcie wstawiania zlecenia: podgląd jedzie za kursorem (true – obsłużone).</summary>
    private bool TrackPlacement()
    {
        if (Trading?.Commands.PlacingSide is null || _dragStart is not null)
        {
            return false;
        }

        if (!IsKeyboardFocused)
        {
            Focus(); // Esc ma działać bez klikania wykresu
        }

        Cursor = Cursors.Cross;
        UpdateTradingLayer();
        return true;
    }

    /// <summary>Rezygnacja ze wstawiania zlecenia (Esc, prawy przycisk). True – było z czego rezygnować.</summary>
    private bool CancelPlacement()
    {
        if (Trading?.Commands is not { PlacingSide: not null } commands)
        {
            return false;
        }

        commands.StopPlacing();
        Cursor = CrosshairEnabled || RulerEnabled ? Cursors.Cross : null;
        return true;
    }

    /// <summary>Linia handlu pod kursorem: najpierw etykiety, potem same linie (najbliższa).</summary>
    private (TradeHit Hit, TradeAction Action, bool OnLabel)? HitTestTrade(Point position)
    {
        foreach (var hit in Enumerable.Reverse(_tradeHits))
        {
            if (hit.Label.Contains(position))
            {
                return (hit, hit.Segments.FirstOrDefault(s => s.Rect.Contains(position))?.Action ?? TradeAction.None, true);
            }
        }

        if (position.X > ActualWidth - AxisWidth || position.Y < HeaderHeight)
        {
            return null;
        }

        var nearest = _tradeHits.Where(h => Math.Abs(h.Y - position.Y) <= LineHitTolerance).MinBy(h => Math.Abs(h.Y - position.Y));
        return nearest is null ? null : (nearest, TradeAction.None, false);
    }

    /// <summary>Wciśnięcie na linii albo etykiecie handlu (true – obsłużone).</summary>
    private bool TryStartTradeDrag(Point position, int clickCount)
    {
        if (HitTestTrade(position) is not var (hit, action, onLabel) || Trading is null)
        {
            return false;
        }

        var line = hit.Line;
        if (!onLabel && (line.Ref.Kind == TradeLineKind.Position || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            return false; // cena wejścia się nie rusza, a Shift to linijka
        }

        if (action == TradeAction.None && clickCount == 2)
        {
            RequestTradeEdit(line);
            return true;
        }

        if (action == TradeAction.Remove)
        {
            _tradePressed = (line.Ref, action);
        }
        else if (action is TradeAction.AddStop or TradeAction.AddTarget)
        {
            _tradeDrag = new TradeDrag(line, action == TradeAction.AddStop ? OrderRole.StopLoss : OrderRole.TakeProfit, position, 0);
        }
        else if (line.Ref.Kind != TradeLineKind.Position)
        {
            _tradeDrag = new TradeDrag(line, null, position, position.Y - PriceToY(line.Price));
        }
        else
        {
            return true; // etykieta pozycji – nic do przeciągania
        }

        _tradeDraft = null;
        CaptureMouse();
        return true;
    }

    /// <summary>Ruch myszy przy przeciąganiu poziomu (true – obsłużone).</summary>
    private bool TrackTradeDrag(Point position)
    {
        if (_tradePressed is not null)
        {
            return true;
        }

        if (_tradeDrag is not { } drag)
        {
            return false;
        }

        if (_tradeDraft is null && Math.Abs(position.Y - drag.Start.Y) < TradeDragThreshold)
        {
            return true;
        }

        var price = YToTickPrice(Math.Clamp(position.Y - drag.GrabOffset, HeaderHeight, ActualHeight));
        if (price != _tradeDraft)
        {
            _tradeDraft = price;
            UpdateTradingLayer();
        }

        return true;
    }

    /// <summary>Puszczenie przycisku (true – obsłużone): zapis nowej ceny, nowy SL / TP albo ✕.</summary>
    private bool EndTradeDrag(Point position)
    {
        if (_tradePressed is { } pressed)
        {
            _tradePressed = null;
            ReleaseMouseCapture();
            if (Trading is { } t && HitTestTrade(position) is var (hit, action, _) && (hit.Line.Ref, action) == pressed)
            {
                ShowTradeResult(t.Commands.RemoveLine(pressed.Line), position);
            }

            return true;
        }

        if (_tradeDrag is not { } drag)
        {
            return false;
        }

        var draft = _tradeDraft;
        _tradeDrag = null; // przed ReleaseMouseCapture – utrata przechwycenia przerywa przeciąganie
        _tradeDraft = null;
        ReleaseMouseCapture();
        if (Trading?.Commands is { } commands)
        {
            // Samo kliknięcie uchwytu SL / TP – poziom w odległości z panelu.
            var result = drag.NewRole is { } role ? commands.AddLevel(drag.Line.Ref, role, draft)
                : draft is { } price && price != drag.Line.Price ? commands.MoveLine(drag.Line.Ref, price)
                : TradingResult.Success();
            ShowTradeResult(result, position);
        }

        return true;
    }

    /// <summary>Przerywa przeciąganie bez zmian (Esc, realizacja zlecenia, utrata myszy). True – było co przerwać.</summary>
    private bool CancelTradeDrag()
    {
        if (_tradeDrag is null && _tradePressed is null)
        {
            return false;
        }

        _tradeDrag = null;
        _tradeDraft = null;
        _tradePressed = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        UpdateTradingLayer();
        return true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelTradeDrag();
    }

    /// <summary>Kursor nad linią handlu i podświetlenie przycisku etykiety.</summary>
    private Cursor? TradeHoverCursor(Point? position)
    {
        var hit = position is { } p ? HitTestTrade(p) : null;
        (TradeLineRef, TradeAction)? hover = hit is var (h, a, _) && a != TradeAction.None ? (h.Line.Ref, a) : null;
        if (hover != _tradeHover)
        {
            _tradeHover = hover;
            UpdateTradingLayer();
        }

        return hit is not var (target, action, onLabel) ? null
            : action != TradeAction.None ? Cursors.Hand
            : target.Line.Ref.Kind != TradeLineKind.Position ? Cursors.SizeNS
            : onLabel ? Cursors.Arrow : null;
    }

    private void RequestTradeEdit(TradeLine line)
    {
        if (line.Ref.Kind != TradeLineKind.Position)
        {
            EditTradeLineRequested?.Invoke(line.Ref, line.Name, line.Price, line.Ref.Kind == TradeLineKind.Order ? line.Quantity : null);
        }
    }

    /// <summary>
    /// Shift+B kup, Shift+S sprzedaj (po rynku), Shift+E break even, Shift+X zamknij wszystko. Tylko gdy wykres ma fokus, a panel
    /// jest widoczny. Przytrzymany klawisz działa raz.
    /// </summary>
    private bool TryTradeShortcut(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Shift || Trading?.Commands is not { ShortcutsEnabled: true } commands ||
            TradeShortcut(commands, e.Key) is not { } action)
        {
            return false;
        }

        if (!e.IsRepeat)
        {
            var mouse = Mouse.GetPosition(this);
            var inside = mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= ActualWidth && mouse.Y <= ActualHeight;
            ShowTradeResult(action(), inside ? mouse : ChartCenter);
        }

        return true;
    }

    private static Func<TradingResult>? TradeShortcut(ITradingChartCommands commands, Key key) => key switch
    {
        Key.B => () => commands.PlaceAt(OrderSide.Buy, OrderType.Market, 0),
        Key.S => () => commands.PlaceAt(OrderSide.Sell, OrderType.Market, 0),
        Key.E => commands.BreakEvenAll,
        Key.X => commands.CloseAll,
        _ => null,
    };

    // =====================================================================
    // Menu prawego przycisku
    // =====================================================================

    /// <summary>Menu linii handlu pod kursorem; false – kursor nie wskazuje takiej linii.</summary>
    private bool AddTradeLineMenu(ContextMenu menu, Point position)
    {
        if (Trading is not { } trading || HitTestTrade(position) is not var (hit, _, _))
        {
            return false;
        }

        var line = hit.Line;
        var commands = trading.Commands;
        MenuItem Item(string header, Func<TradingResult> action, bool enabled = true)
        {
            var item = CreateMenuItem(header, () => ShowTradeResult(action(), position));
            item.IsEnabled = enabled;
            return item;
        }

        if (line.Ref.Kind != TradeLineKind.Position)
        {
            menu.Items.Add(CreateMenuItem($"Edytuj {line.Name} {FormatPrice(line.Price)}…", () => RequestTradeEdit(line)));
            menu.Items.Add(Item(line.Role == OrderRole.Entry ? "Anuluj zlecenie" : $"Usuń {line.Name}", () => commands.RemoveLine(line.Ref)));
        }

        if (trading.View.State.Positions.Find(p => p.Id == line.Owner) is { } target)
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            var breakEven = trading.View.BreakEven(target.Sign);
            var name = $"Break even wszystkich {(target.Sign > 0 ? "long" : "short")}";
            menu.Items.Add(Item(breakEven switch
            {
                { IsSet: true } => $"{name}: ustawiony",
                { Missing: > 0 } b => $"{name} (brakuje {b.Missing.ToString(PriceFormat.PatternFor(_lastTickSize), TradeText.Numbers)} pkt)",
                _ => $"{name}: {FormatPrice(breakEven?.Price ?? 0)}",
            }, () => commands.MoveToBreakEven(target.Sign), breakEven is { IsSet: false, Missing: 0 }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item($"Zamknij pozycję #{target.Number}", () => commands.ClosePosition(target.Id)));
            menu.Items.Add(Item("Zamknij połowę", () => commands.ClosePosition(target.Id, target.Size / 2), target.Size > 1));
            menu.Items.Add(Item("Odwróć pozycję", () => commands.ReversePosition(target.Id)));
        }

        return true;
    }

    /// <summary>Podmenu „Handel”: zlecenie, SL albo TP na klikniętej cenie i na poziomach profilu.</summary>
    private void AddTradeMenu(ContextMenu menu, Point position)
    {
        if (Trading is not { View.LastPrice: { } last } trading || _latest is not { } latest)
        {
            return;
        }

        var root = new MenuItem { Header = "Handel" };
        var price = YToTickPrice(position.Y);
        AddTradeItems(root, trading, price, last, position);

        var profile = HitTestColumn(position)?.Profile ?? latest;
        var levels = new List<(string Name, decimal? Price)>
        {
            ("POC", profile.Poc), ("VAH", profile.ValueAreaHigh), ("VAL", profile.ValueAreaLow),
            ("IBH", profile.InitialBalanceHigh), ("IBL", profile.InitialBalanceLow),
            ("High", profile.High), ("Low", profile.Low), ("HB", ProfileLineLevelsExtensions.Halfback(profile)),
        };
        root.Items.Add(new Separator());
        root.Items.Add(new MenuItem { Header = $"Na poziomie profilu {profile.TradingDate:dd.MM}", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        foreach (var (name, level) in levels.Where(l => l.Price is not null).OrderByDescending(l => l.Price))
        {
            var exact = trading.View.Rules.RoundToTick(level!.Value);
            var item = new MenuItem { Header = $"{name}  {FormatPrice(exact)}" };
            AddTradeItems(item, trading, exact, last, position);
            item.IsEnabled = item.Items.Count > 0;
            root.Items.Add(item);
        }

        menu.Items.Insert(0, root);
        menu.Items.Insert(1, new Separator());
    }

    /// <summary>Limit czy stop wynika z położenia ceny względem rynku; SL i TP – ze strony pozycji.</summary>
    private void AddTradeItems(MenuItem parent, TradingOverlay trading, decimal price, decimal last, Point position)
    {
        var commands = trading.Commands;
        var text = FormatPrice(price);
        void Add(string header, Func<TradingResult> action) =>
            parent.Items.Add(CreateMenuItem(header, () => ShowTradeResult(action(), position)));

        if (price != last)
        {
            var below = price < last;
            var quantity = commands.OrderQuantity;
            Add($"Kup {(below ? "limit" : "stop")} {quantity} na {text}",
                () => commands.PlaceAt(OrderSide.Buy, below ? OrderType.Limit : OrderType.Stop, price));
            Add($"Sprzedaj {(below ? "stop" : "limit")} {quantity} na {text}",
                () => commands.PlaceAt(OrderSide.Sell, below ? OrderType.Stop : OrderType.Limit, price));

            foreach (var open in trading.View.State.Positions)
            {
                var role = (price - last) * open.Sign > 0 ? OrderRole.TakeProfit : OrderRole.StopLoss;
                Add($"{(role == OrderRole.TakeProfit ? "TP" : "SL")} pozycji #{open.Number} {(open.Sign > 0 ? "long" : "short")} na {text}", () => commands.SetProtection(open.Id, role, price));
            }
        }
    }
}
