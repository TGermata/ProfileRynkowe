using MarketProfile.App.Controls;
using MarketProfile.Core.Trading;

namespace MarketProfile.App.ViewModels;

/// <summary>Zlecenia na wykresie: stan do narysowania i polecenia wydawane myszą (ta sama sesja i komunikaty co w panelu).</summary>
public sealed partial class TradingPanelViewModel : ITradingChartCommands
{
    private TradingOverlay? _overlay;

    /// <summary>Stan handlu dla wykresu; null – nie ma czego rysować (np. dane na żywo).</summary>
    public TradingOverlay? Overlay
    {
        get => _overlay;
        private set => SetProperty(ref _overlay, value);
    }

    public int OrderQuantity => Quantity;

    public OrderSide? PlacingSide { get; private set; }
    public Bracket OrderBracket => BracketFor(Quantity);
    public bool IsPlacingBuy => PlacingSide == OrderSide.Buy;
    public bool IsPlacingSell => PlacingSide == OrderSide.Sell;

    public void StopPlacing() => SetPlacing(null);

    private void TogglePlacing(OrderSide side) => SetPlacing(PlacingSide == side ? null : side);

    private void SetPlacing(OrderSide? side)
    {
        PlacingSide = side;
        if (side is not null)
        {
            SetMessage(string.Empty, false); // widać podpowiedź, co dalej
        }

        Refresh();
    }

    public TradingResult PlaceAt(OrderSide side, OrderType type, decimal price) => Send(side, type, price);

    public TradingResult MoveLine(TradeLineRef line, decimal price, int? quantity = null) => line.Kind switch
    {
        TradeLineKind.Order => Run(s => s.Modify(line.OrderId, price, quantity)),
        TradeLineKind.EntryStop => EditBracket(line.OrderId, (_, b) => b with { StopLoss = ProtectiveLevel.At(price) }),
        TradeLineKind.EntryTarget => EditBracket(line.OrderId, (_, b) => line.Leg < b.TakeProfits.Count
            ? b with { TakeProfits = b.TakeProfits.SetItem(line.Leg, b.TakeProfits[line.Leg] with { Level = ProtectiveLevel.At(price) }) }
            : b),
        _ => TradingResult.Fail("Ceny wejścia nie można zmienić"),
    };

    public TradingResult RemoveLine(TradeLineRef line) => line.Kind switch
    {
        TradeLineKind.Position => ClosePosition(line.OrderId),
        TradeLineKind.EntryStop => EditBracket(line.OrderId, (_, b) => b with { StopLoss = null }),
        TradeLineKind.EntryTarget => EditBracket(line.OrderId, (_, b) => line.Leg < b.TakeProfits.Count
            ? b with { TakeProfits = b.TakeProfits.RemoveAt(line.Leg) }
            : b),
        _ => Run(s => s.Cancel(line.OrderId)),
    };

    public TradingResult AddLevel(TradeLineRef owner, OrderRole role, decimal? price)
    {
        var isStop = role == OrderRole.StopLoss;
        var distance = (isStop ? Settings.StopLossTicks : Settings.TakeProfitTicks) * TickSize;
        if (owner.Kind == TradeLineKind.Position)
        {
            return FindPosition(owner.OrderId) is not { } position
                ? TradingResult.Fail("Pozycja jest już zamknięta")
                : Run(s => s.AddProtection(position.Id, role, price ?? position.EntryPrice + (isStop ? -1 : 1) * position.Sign * distance));
        }

        return EditBracket(owner.OrderId, (order, bracket) =>
        {
            var level = price is { } p ? ProtectiveLevel.At(p) : ProtectiveLevel.Points(distance);
            var free = order.Quantity - bracket.TargetQuantity;
            return isStop ? bracket with { StopLoss = level }
                : free > 0 ? bracket with { TakeProfits = bracket.TakeProfits.Add(new TakeProfitLeg(level, free)) }
                : bracket;
        });
    }

    public TradingResult SetProtection(int positionId, OrderRole role, decimal price)
    {
        var orders = _view?.State.Orders.Where(o => o.Role == role && o.Group == positionId).ToList() ?? [];
        return orders.Count == 0 || orders.Sum(o => o.Quantity) < (FindPosition(positionId)?.Size ?? 0)
            ? Run(s => s.AddProtection(positionId, role, price))
            : Run(s => s.Modify(orders.MinBy(o => Math.Abs(o.Price - price))!.Id, price));
    }

    public TradingResult ClosePosition(int positionId, int? quantity = null) => Run(s => s.ClosePosition(positionId, quantity));

    public TradingResult ReversePosition(int positionId) => Run(s => s.Reverse(positionId, BracketFor(FindPosition(positionId)?.Size ?? 1)));

    public TradingResult MoveToBreakEven(int direction) => Run(s => s.MoveToBreakEven(direction));

    /// <summary>Break even obu kierunków, w których jest to teraz możliwe; w pozostałych nic się nie zmienia.</summary>
    public TradingResult BreakEvenAll()
    {
        var directions = new[] { 1, -1 }.Where(d => _view?.BreakEven(d) is not null).ToList();
        var ready = directions.Where(CanBreakEven).ToList();
        if (ready.Count == 0)
        {
            return Run(s => s.MoveToBreakEven(directions.Count > 0 ? directions[0] : 1)); // powód odmowy
        }

        return ready.Select(MoveToBreakEven).ToList()[^1];
    }

    public TradingResult CloseAll() => Run(s => s.CloseAll());

    public bool ShortcutsEnabled => _host.IsPanelVisible;

    private TradingPosition? FindPosition(int id) => _view?.State.Positions.Find(p => p.Id == id);

    /// <summary>Zmienia SL / TP oczekującego wejścia.</summary>
    private TradingResult EditBracket(int orderId, Func<TradingOrder, Bracket, Bracket> change) => Run(s =>
        s.Snapshot().State.Orders.Find(o => o.Id == orderId) is { } order
            ? s.Modify(orderId, bracket: change(order, order.Bracket))
            : TradingResult.Fail("Zlecenie już nie istnieje"));
}
