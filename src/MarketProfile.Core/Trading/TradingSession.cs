using System.Collections.Immutable;

namespace MarketProfile.Core.Trading;

/// <summary>
/// Wirtualne konto: zlecenia, niezależne pozycje (każde wejście to osobna) i wynik na jednym instrumencie. Nie zna okna, zegara ani źródła danych –
/// ten sam silnik obsługuje handel ręczny w symulatorze i (później) testy strategii.
///
/// Dane rynku podaje <see cref="OnTick"/> / <see cref="OnBar"/> (wątek odtwarzania), polecenia przychodzą z okna – dlatego
/// wszystko jest pod jedną blokadą, a widok dostaje niezmienną migawkę (<see cref="Snapshot"/>).
///
/// Realizacja jest celowo ostrożna: zlecenie rynkowe – po pierwszej cenie PO złożeniu i z poślizgiem, stop – po cenie rynku
/// (także po luce) i z poślizgiem, limit – gdy cena przejdzie poziom. W minucie bez ticków (świeca) kolejność cen nie jest
/// znana: SL ma pierwszeństwo przed TP, a transakcja dostaje znak <see cref="ClosedTrade.IsUncertain"/>.
/// </summary>
public sealed class TradingSession
{
    private readonly Lock _sync = new();
    private readonly List<TradingEntry> _journal = [];
    private TradingRules _rules;
    private TradingState _state;
    private DateTimeOffset? _time;        // czas konta: ostatnie zdarzenie rynku albo zegar symulacji
    private DateTimeOffset? _marketTime;  // czas ostatnich przetworzonych danych rynku
    private DateTimeOffset? _commandTime; // czas realizacji z polecenia (w jego trakcie); null – realizują dane rynku
    private DateTimeOffset? _skipThrough; // dane do tej chwili są już rozliczone (ponowne wczytanie symulacji)
    private decimal? _lastPrice;
    private long _version;                // rośnie przy każdej zmianie dziennika (zapis sesji)

    public TradingSession(TradingRules rules)
    {
        _rules = rules;
        _state = new TradingState { Cash = rules.InitialCapital };
    }

    /// <summary>Konto odtworzone z zapisanego dziennika. Dalej trzeba wczytać symulację i wywołać <see cref="ResumeAt"/>.</summary>
    public static TradingSession Restore(TradingRules rules, IEnumerable<TradingEntry> journal, DateTimeOffset? time, DateTimeOffset? marketTime)
    {
        var session = new TradingSession(rules);
        session._journal.AddRange(journal);
        if (session._journal.Count > 0)
        {
            session._state = session._journal[^1].State;
        }

        session._time = time ?? session._journal.LastOrDefault()?.Time;
        session._marketTime = marketTime ?? session._time;
        return session;
    }

    /// <summary>Realizacje zleceń – wywoływane na wątku danych, poza blokadą.</summary>
    public event Action<IReadOnlyList<TradingFill>>? Filled;

    /// <summary>
    /// Zasady rachunku. Zmiana działa od teraz (np. prowizja); kapitał początkowy można zmienić tylko przed pierwszym zdarzeniem.
    /// </summary>
    public TradingRules Rules
    {
        get
        {
            lock (_sync)
            {
                return _rules;
            }
        }

        set
        {
            lock (_sync)
            {
                if (_journal.Count == 0)
                {
                    _state = _state with { Cash = value.InitialCapital };
                }
                else
                {
                    value = value with { InitialCapital = _rules.InitialCapital };
                }

                _rules = value;
            }
        }
    }

    /// <summary>Czas konta – do tej chwili rynek jest rozliczony.</summary>
    public DateTimeOffset? Time
    {
        get
        {
            lock (_sync)
            {
                return _time;
            }
        }
    }

    /// <summary>Czas ostatnich rozliczonych danych rynku (od niego trzeba dogonić dane przy skoku w przód).</summary>
    public DateTimeOffset? MarketTime
    {
        get
        {
            lock (_sync)
            {
                return _marketTime;
            }
        }
    }

    /// <summary>Czy jest pozycja albo zlecenie, które rynek może zmienić.</summary>
    public bool IsActive
    {
        get
        {
            lock (_sync)
            {
                return _state.Positions.Count > 0 || _state.Orders.Count > 0;
            }
        }
    }

    /// <summary>Dziennik zdarzeń (kopia) – od najstarszego.</summary>
    public IReadOnlyList<TradingEntry> Journal
    {
        get
        {
            lock (_sync)
            {
                return [.. _journal];
            }
        }
    }

    /// <summary>Spójny stan do zapisu; dziennik jest kopiowany tylko, gdy zmienił się od wersji <paramref name="knownVersion"/>.</summary>
    public (long Version, IReadOnlyList<TradingEntry>? Journal, DateTimeOffset? Time, DateTimeOffset? MarketTime) Capture(long knownVersion)
    {
        lock (_sync)
        {
            return (_version, _version == knownVersion ? null : [.. _journal], _time, _marketTime);
        }
    }

    /// <summary>Ile zdarzeń zniknie po cofnięciu do <paramref name="time"/>.</summary>
    public int EventsAfter(DateTimeOffset time)
    {
        lock (_sync)
        {
            return _journal.Count - _journal.FindLastIndex(e => e.Time <= time) - 1;
        }
    }

    // =====================================================================
    // Czas
    // =====================================================================

    /// <summary>Zegar symulacji doszedł do tej chwili (bez danych) – czas nowych zleceń. Nie cofa.</summary>
    public void AdvanceClock(DateTimeOffset time)
    {
        lock (_sync)
        {
            if (_time is not { } t || time > t)
            {
                _time = time;
            }
        }
    }

    /// <summary>
    /// Symulacja wczytana od <paramref name="time"/>: dane do tej chwili zostaną podane drugi raz i mają być pominięte
    /// (poza ostatnią ceną). Wcześniejsza chwila cofa konto (<see cref="RewindTo"/>).
    /// </summary>
    public void ResumeAt(DateTimeOffset time)
    {
        lock (_sync)
        {
            if (_time is { } t && time < t)
            {
                Rewind(time);
            }

            _time = _marketTime = _skipThrough = time;
            _lastPrice = null; // cena z tej chwili przyjdzie z powtórzonych danych
        }
    }

    /// <summary>Cofa konto do stanu z chwili <paramref name="time"/> – późniejsze zdarzenia znikają. Zwraca ich liczbę.</summary>
    public int RewindTo(DateTimeOffset time)
    {
        lock (_sync)
        {
            return Rewind(time);
        }
    }

    private int Rewind(DateTimeOffset time)
    {
        var keep = _journal.Count;
        while (keep > 0 && _journal[keep - 1].Time > time)
        {
            keep--;
        }

        var removed = _journal.Count - keep;
        _journal.RemoveRange(keep, removed);
        _version += removed > 0 ? 1 : 0;
        _state = keep > 0 ? _journal[keep - 1].State : new TradingState { Cash = _rules.InitialCapital };
        if (_time > time)
        {
            _time = time;
        }

        if (_marketTime > time)
        {
            _marketTime = time;
        }

        return removed;
    }

    // =====================================================================
    // Rynek
    // =====================================================================

    /// <summary>Transakcja z rynku.</summary>
    public void OnTick(DateTimeOffset time, decimal price)
    {
        List<TradingFill> fills = [];
        lock (_sync)
        {
            _lastPrice = price;
            if (IsAlreadySettled(time))
            {
                return;
            }

            SetMarketTime(time);
            MatchAt(price, fills);
        }

        Raise(fills);
    }

    /// <summary>Świeca 1-min dla minuty bez ticków (podana po jej zamknięciu).</summary>
    public void OnBar(Bar bar)
    {
        List<TradingFill> fills = [];
        lock (_sync)
        {
            _lastPrice = bar.Close;
            var end = bar.Time.AddMinutes(1);
            if (IsAlreadySettled(end))
            {
                return;
            }

            SetMarketTime(end);
            if (_state.Orders.Count > 0)
            {
                // Otwarcie świecy to zwykła cena (zlecenia rynkowe, luki), a kolejność reszty cen nie jest znana.
                _lastPrice = bar.Open;
                MatchAt(bar.Open, fills);
                MatchRange(bar.Low, bar.High, fills);
                _lastPrice = bar.Close;
            }
        }

        Raise(fills);
    }

    private bool IsAlreadySettled(DateTimeOffset time) => time <= _skipThrough;

    private void SetMarketTime(DateTimeOffset time)
    {
        _skipThrough = null; // pierwsze nowe dane – od teraz liczą się wszystkie (także kilka ticków z tą samą chwilą)
        _marketTime = time;
        if (_time is not { } t || time > t)
        {
            _time = time;
        }
    }

    /// <summary>Zlecenia, które realizuje pojedyncza cena. SL i TP powstałe z realizacji czekają na następną cenę.</summary>
    private void MatchAt(decimal price, List<TradingFill> fills)
    {
        foreach (var id in _state.Orders.OrderBy(Priority).ThenBy(o => o.Id).Select(o => o.Id).ToList())
        {
            if (Find(id) is not { } order || !IsHit(order, price, price))
            {
                continue;
            }

            Fill(order, order.Type == OrderType.Limit ? order.Price : price + order.Sign * _rules.Slippage, false, fills);
        }
    }

    private void MatchRange(decimal low, decimal high, List<TradingFill> fills)
    {
        // 1. Zabezpieczenia, które już są: najpierw SL (gorszy wariant), potem TP.
        var protective = _state.Orders.Where(o => o.IsProtective).ToList();
        var stops = protective.Where(o => o.Role == OrderRole.StopLoss).ToList();
        foreach (var order in stops.Concat(protective.Where(o => o.Role == OrderRole.TakeProfit)))
        {
            if (Find(order.Id) is { } live && IsHit(live, low, high))
            {
                // Niepewne, gdy w tej samej minucie padły SL i TP tej samej pozycji.
                var ambiguous = protective.Any(o => o.Group == order.Group && o.Role != order.Role && IsHit(o, low, high));
                Fill(live, LevelPrice(live), ambiguous, fills);
            }
        }

        // 2. Wejścia, a po nich ich własne SL – cena mogła wrócić w tej samej minucie. Ich TP czeka na następne dane.
        foreach (var order in _state.Orders.Where(o => o.Role == OrderRole.Entry).ToList())
        {
            if (Find(order.Id) is not { } live || !IsHit(live, low, high))
            {
                continue;
            }

            var before = _state.LastOrderId;
            Fill(live, LevelPrice(live), false, fills);
            foreach (var stop in _state.Orders.Where(o => o.Id > before && o.Role == OrderRole.StopLoss).ToList())
            {
                if (Find(stop.Id) is { } liveStop && IsHit(liveStop, low, high))
                {
                    Fill(liveStop, LevelPrice(liveStop), true, fills);
                }
            }
        }
    }

    private decimal LevelPrice(TradingOrder order) =>
        order.Type == OrderType.Limit ? order.Price : order.Price + order.Sign * _rules.Slippage;

    /// <summary>Najpierw rynkowe, potem SL, wejścia i na końcu TP.</summary>
    private static int Priority(TradingOrder order) => order switch
    {
        { Type: OrderType.Market } => 0,
        { Role: OrderRole.StopLoss } => 1,
        { Role: OrderRole.TakeProfit } => 3,
        _ => 2,
    };

    private bool IsHit(TradingOrder order, decimal low, decimal high) => (order.Type, order.Side) switch
    {
        (OrderType.Market, _) => true,
        (OrderType.Stop, OrderSide.Buy) => high >= order.Price,
        (OrderType.Stop, _) => low <= order.Price,
        (_, OrderSide.Buy) => _rules.FillLimitOnTouch ? low <= order.Price : low < order.Price,
        _ => _rules.FillLimitOnTouch ? high >= order.Price : high > order.Price,
    };

    // =====================================================================
    // Realizacja
    // =====================================================================

    private DateTimeOffset FillTime => _commandTime ?? _marketTime!.Value;

    /// <summary>
    /// Zlecenie rynkowe z polecenia: od razu po ostatniej cenie, czyli tej z ekranu, z poślizgiem. Czekanie na następne dane dawałoby
    /// w minucie bez ticków wejście do minuty później, po cenie otwarcia świecy, która już minęła.
    /// </summary>
    private void FillNow(int orderId, List<TradingFill> fills)
    {
        if (Find(orderId) is not { } order || _lastPrice is not { } last)
        {
            return;
        }

        // Ostatnie dane były przed kliknięciem – czas transakcji jest zawsze po nich, choćby o milisekundę.
        _commandTime = _marketTime is { } market && _time!.Value <= market ? market.AddMilliseconds(1) : _time!.Value;
        try
        {
            Fill(order, last + order.Sign * _rules.Slippage, false, fills);
        }
        finally
        {
            _commandTime = null;
        }
    }

    private void Fill(TradingOrder order, decimal price, bool uncertain, List<TradingFill> fills)
    {
        if (order.Role == OrderRole.Entry)
        {
            Open(order, price, uncertain, fills);
        }
        else if (Position(order.Group) is { } position)
        {
            Reduce(position, order, price, uncertain, fills);
        }
        else
        {
            Commit($"CANCEL {order.Id}", _state with { Orders = _state.Orders.Remove(order) });
        }
    }

    /// <summary>Wejście: nowa pozycja z własnym SL i TP, obok już otwartych.</summary>
    private void Open(TradingOrder order, decimal price, bool uncertain, List<TradingFill> fills)
    {
        var commission = order.Quantity * _rules.Commission;
        var stop = order.Bracket.StopLoss is { } sl ? _rules.RoundToTick(sl.PriceFrom(price, -order.Sign)) : (decimal?)null;
        var position = new TradingPosition
        {
            Id = order.Id,
            Number = _state.Trades.Count + _state.Positions.Count + 1,
            Quantity = order.Sign * order.Quantity,
            EntryPrice = price,
            OpenedAt = FillTime,
            Origin = order.Origin,
            EntryQuantity = order.Quantity,
            Commission = commission,
            InitialRisk = stop is { } s ? Math.Max(0, (price - s) * order.Sign) * order.Quantity * _rules.PointValue : 0,
            IsUncertain = uncertain,
        };

        var orders = _state.Orders.Remove(order);
        var lastId = _state.LastOrderId;
        if (stop is { } level)
        {
            orders = orders.Add(Protective(++lastId, OrderRole.StopLoss, position, order.Quantity, level, order.Origin));
        }

        var left = order.Quantity;
        foreach (var leg in order.Bracket.TakeProfits)
        {
            var size = Math.Min(left, leg.Quantity);
            if (size <= 0)
            {
                break;
            }

            left -= size;
            orders = orders.Add(Protective(++lastId, OrderRole.TakeProfit, position, size,
                _rules.RoundToTick(leg.Level.PriceFrom(price, order.Sign)), order.Origin));
        }

        Complete(order, position.Id, order.Quantity, price, uncertain, fills, _state with
        {
            Positions = _state.Positions.Add(position),
            Orders = orders,
            Cash = _state.Cash - commission,
            LastOrderId = lastId,
        });
    }

    /// <summary>SL, TP albo zamknięcie: zmniejsza swoją pozycję, najwyżej do zera.</summary>
    private void Reduce(TradingPosition position, TradingOrder order, decimal price, bool uncertain, List<TradingFill> fills)
    {
        var quantity = Math.Min(order.Quantity, position.Size);
        var points = position.PointsAt(price) * quantity;
        var commission = quantity * _rules.Commission;
        var reduced = position with
        {
            Quantity = position.Quantity - position.Sign * quantity,
            ExitQuantity = position.ExitQuantity + quantity,
            ExitNotional = position.ExitNotional + price * quantity,
            RealizedPoints = position.RealizedPoints + points,
            Commission = position.Commission + commission,
            IsUncertain = position.IsUncertain || uncertain,
        };

        var closed = reduced.Quantity == 0;
        var orders = _state.Orders.Remove(order);
        if (closed)
        {
            orders = orders.RemoveAll(o => o.Group == position.Id);
        }
        else
        {
            // SL i TP nie mogą obejmować więcej kontraktów, niż zostało – np. po częściowym TP zostaje SL na resztę.
            orders = Trim(orders, o => o.Group == position.Id && o.Role == OrderRole.StopLoss, reduced.Size);
            orders = Trim(orders, o => o.Group == position.Id && o.Role == OrderRole.TakeProfit, reduced.Size);
        }

        Complete(order, position.Id, quantity, price, uncertain, fills, _state with
        {
            Positions = closed ? _state.Positions.Remove(position) : _state.Positions.Replace(position, reduced),
            Orders = orders,
            Cash = _state.Cash + points * _rules.PointValue - commission,
            Trades = closed ? _state.Trades.Add(CloseTrade(reduced, position.Sign)) : _state.Trades,
        });
    }

    private void Complete(TradingOrder order, int positionId, int quantity, decimal price, bool uncertain, List<TradingFill> fills, TradingState state)
    {
        var fill = new TradingFill(order.Id, positionId, order.Side, order.Role, quantity, price, FillTime, quantity * _rules.Commission, uncertain);
        fills.Add(fill);
        Commit($"FILL {order.Id}", state with { Fills = state.Fills.Add(fill) });
    }

    private TradingOrder Protective(int id, OrderRole role, TradingPosition position, int quantity, decimal price, OrderOrigin origin) => new()
    {
        Id = id,
        Role = role,
        Side = position.Sign > 0 ? OrderSide.Sell : OrderSide.Buy,
        Type = role == OrderRole.StopLoss ? OrderType.Stop : OrderType.Limit,
        Quantity = quantity,
        Price = price,
        Group = position.Id,
        Origin = origin,
        PlacedAt = _time!.Value,
    };

    private ClosedTrade CloseTrade(TradingPosition p, int direction) => new()
    {
        Id = p.Number,
        Direction = direction,
        Quantity = p.EntryQuantity,
        OpenedAt = p.OpenedAt,
        ClosedAt = FillTime > p.OpenedAt ? FillTime : p.OpenedAt, // tick z tą samą chwilą co kliknięcie
        EntryPrice = p.EntryPrice,
        ExitPrice = p.ExitNotional / p.ExitQuantity,
        Points = p.RealizedPoints,
        Commission = p.Commission,
        NetProfit = p.RealizedPoints * _rules.PointValue - p.Commission,
        InitialRisk = p.InitialRisk,
        IsUncertain = p.IsUncertain,
        Origin = p.Origin,
    };

    /// <summary>Zmniejsza zlecenia (od najnowszego), żeby razem miały najwyżej <paramref name="limit"/> kontraktów.</summary>
    private static ImmutableList<TradingOrder> Trim(ImmutableList<TradingOrder> orders, Predicate<TradingOrder> match, int limit)
    {
        var excess = orders.Where(o => match(o)).Sum(o => o.Quantity) - limit;
        for (var i = orders.Count - 1; i >= 0 && excess > 0; i--)
        {
            var order = orders[i];
            if (!match(order))
            {
                continue;
            }

            var cut = Math.Min(excess, order.Quantity);
            excess -= cut;
            orders = cut == order.Quantity ? orders.RemoveAt(i) : orders.SetItem(i, order with { Quantity = order.Quantity - cut });
        }

        return orders;
    }

    // =====================================================================
    // Polecenia
    // =====================================================================

    /// <summary>Nowe zlecenie wejścia: po realizacji powstaje osobna pozycja, niezależna od już otwartych.</summary>
    public TradingResult Place(OrderSide side, OrderType type, int quantity, decimal? price = null, Bracket? bracket = null,
        OrderOrigin origin = OrderOrigin.Manual)
    {
        List<TradingFill> fills = [];
        int id;
        lock (_sync)
        {
            if (_lastPrice is not { } last || _time is not { } time)
            {
                return TradingResult.Fail("Brak ceny – uruchom symulację");
            }

            if (quantity <= 0)
            {
                return TradingResult.Fail("Ilość musi być większa od 0");
            }

            var level = 0m;
            if (type != OrderType.Market)
            {
                if (price is not { } p || p <= 0)
                {
                    return TradingResult.Fail("Podaj cenę zlecenia");
                }

                level = _rules.RoundToTick(p);
                if (CheckLevel(side, type, level, last) is { } wrong)
                {
                    return TradingResult.Fail(wrong);
                }
            }

            var order = new TradingOrder
            {
                Id = _state.LastOrderId + 1,
                Side = side,
                Type = type,
                Quantity = quantity,
                Price = level,
                Bracket = bracket ?? Bracket.None,
                Origin = origin,
                PlacedAt = time,
            };
            if (CheckBracket(order, type == OrderType.Market ? last : level) is { } error)
            {
                return TradingResult.Fail(error);
            }

            var (dayStart, tradesToday) = DayStart();
            if (RiskGuard.Check(order, _state, _rules.Limits, Equity() - dayStart, tradesToday) is { } blocked)
            {
                return TradingResult.Fail(blocked);
            }

            Commit($"PLACE {order.Id}", _state with { Orders = _state.Orders.Add(order), LastOrderId = order.Id });
            id = order.Id;
            if (type == OrderType.Market)
            {
                FillNow(id, fills);
            }
        }

        Raise(fills);
        return TradingResult.Success(id);
    }

    /// <summary>Zamknięcie po rynku całości albo części pozycji.</summary>
    public TradingResult ClosePosition(int positionId, int? quantity = null, OrderOrigin origin = OrderOrigin.Manual)
    {
        List<TradingFill> fills = [];
        TradingResult result;
        lock (_sync)
        {
            result = Close(positionId, quantity, origin, fills);
        }

        Raise(fills);
        return result;
    }

    private TradingResult Close(int positionId, int? quantity, OrderOrigin origin, List<TradingFill> fills)
    {
        if (Position(positionId) is not { } position)
        {
            return TradingResult.Fail("Pozycja jest już zamknięta");
        }

        if (_lastPrice is null || _time is null)
        {
            return TradingResult.Fail("Brak ceny – uruchom symulację");
        }

        // Czekające zamknięcia mogą być tylko w sesji zapisanej przed natychmiastową realizacją.
        var waiting = _state.Orders.Where(o => o.Role == OrderRole.Close && o.Group == positionId).Sum(o => o.Quantity);
        var size = Math.Min(quantity ?? position.Size, position.Size - waiting);
        if (size <= 0)
        {
            return TradingResult.Fail(waiting > 0 ? "Zamknięcie już czeka na realizację" : "Ilość musi być większa od 0");
        }

        var order = CloseOrder(_state.LastOrderId + 1, position, size, origin);
        Commit($"CLOSE {order.Id}", _state with { Orders = _state.Orders.Add(order), LastOrderId = order.Id });
        FillNow(order.Id, fills);
        return TradingResult.Success(order.Id);
    }

    /// <summary>Zamyka po rynku wszystkie otwarte pozycje.</summary>
    public TradingResult CloseAll(OrderOrigin origin = OrderOrigin.Manual)
    {
        List<TradingFill> fills = [];
        var result = TradingResult.Fail("Brak otwartej pozycji");
        lock (_sync)
        {
            foreach (var position in _state.Positions)
            {
                var one = Close(position.Id, null, origin, fills);
                result = result.Ok ? result : one;
            }
        }

        Raise(fills);
        return result;
    }

    private TradingOrder CloseOrder(int id, TradingPosition position, int quantity, OrderOrigin origin) => new()
    {
        Id = id,
        Side = position.Sign > 0 ? OrderSide.Sell : OrderSide.Buy,
        Type = OrderType.Market,
        Role = OrderRole.Close,
        Quantity = quantity,
        Group = position.Id,
        Origin = origin,
        PlacedAt = _time!.Value,
    };

    /// <summary>
    /// Koniec danych: zamyka wszystkie pozycje po ostatniej znanej cenie (z poślizgiem), bo następna już nie przyjdzie.
    /// </summary>
    public TradingResult CloseAtLastPrice()
    {
        List<TradingFill> fills = [];
        lock (_sync)
        {
            if (_state.Positions.Count == 0 || _lastPrice is null || _time is null)
            {
                return TradingResult.Fail("Brak pozycji albo ceny");
            }

            foreach (var order in _state.Orders.Where(o => o.Role == OrderRole.Close))
            {
                FillNow(order.Id, fills); // czekające z dawniej zapisanej sesji
            }

            foreach (var position in _state.Positions)
            {
                Close(position.Id, null, OrderOrigin.Manual, fills);
            }
        }

        Raise(fills);
        return TradingResult.Success();
    }

    /// <summary>Odwraca pozycję: zamyka ją i otwiera nową, tak samo dużą, po drugiej stronie.</summary>
    public TradingResult Reverse(int positionId, Bracket? bracket = null, OrderOrigin origin = OrderOrigin.Manual)
    {
        List<TradingFill> fills = [];
        int id;
        lock (_sync)
        {
            if (Position(positionId) is not { } position || _lastPrice is not { } last)
            {
                return TradingResult.Fail("Pozycja jest już zamknięta");
            }

            if (_state.Orders.Any(o => o.Role == OrderRole.Close && o.Group == positionId))
            {
                return TradingResult.Fail("Zamknięcie już czeka na realizację");
            }

            var close = CloseOrder(_state.LastOrderId + 1, position, position.Size, origin);
            var entry = close with { Id = close.Id + 1, Role = OrderRole.Entry, Group = 0, Bracket = bracket ?? Bracket.None };
            var (dayStart, tradesToday) = DayStart();
            var error = CheckBracket(entry, last) ??
                        RiskGuard.Check(entry, _state with { Positions = _state.Positions.Remove(position) }, _rules.Limits, Equity() - dayStart, tradesToday);
            if (error is not null)
            {
                return TradingResult.Fail(error);
            }

            Commit($"REVERSE {positionId}", _state with { Orders = _state.Orders.Add(close).Add(entry), LastOrderId = entry.Id });
            id = entry.Id;
            FillNow(close.Id, fills);
            FillNow(id, fills);
        }

        Raise(fills);
        return TradingResult.Success(id);
    }

    /// <summary>Zmienia cenę i / albo ilość zlecenia. SL i TP podane jako ceny przesuwają się razem z wejściem.</summary>
    public TradingResult Modify(int orderId, decimal? price = null, int? quantity = null, Bracket? bracket = null)
    {
        lock (_sync)
        {
            if (Find(orderId) is not { } order)
            {
                return TradingResult.Fail("Zlecenie już nie istnieje");
            }

            var changed = order;
            if (price is { } p && order.Type != OrderType.Market)
            {
                var level = _rules.RoundToTick(p);
                if (level <= 0)
                {
                    return TradingResult.Fail("Podaj cenę zlecenia");
                }

                if (level != order.Price && _lastPrice is { } last && CheckLevel(order.Side, order.Type, level, last, order.Role) is { } wrong)
                {
                    return TradingResult.Fail(wrong);
                }

                changed = changed with { Price = level, Bracket = Shift(order.Bracket, level - order.Price) };
            }

            if (bracket is not null && order.Role == OrderRole.Entry)
            {
                changed = changed with { Bracket = bracket };
            }

            if (quantity is { } q)
            {
                if (q <= 0)
                {
                    return TradingResult.Fail("Ilość musi być większa od 0");
                }

                if (order.IsProtective)
                {
                    var others = _state.Orders.Where(o => o.Role == order.Role && o.Group == order.Group && o.Id != order.Id).Sum(o => o.Quantity);
                    if (q + others > (Position(order.Group)?.Size ?? 0))
                    {
                        return TradingResult.Fail("Więcej niż ma pozycja");
                    }
                }

                changed = changed with { Quantity = q, Bracket = changed.Bracket.Resize(order.Quantity, q) };
            }

            if (order.Role == OrderRole.Entry && CheckBracket(changed, changed.Type == OrderType.Market ? _lastPrice ?? 0 : changed.Price) is { } error)
            {
                return TradingResult.Fail(error);
            }

            // Limity ryzyka liczone tak, jakby zlecenie składano od nowa.
            var without = _state with { Orders = _state.Orders.Remove(order) };
            var (dayStart, tradesToday) = DayStart();
            var riskier = changed.Quantity > order.Quantity || (order.Bracket.StopLoss is not null && changed.Bracket.StopLoss is null);
            if (riskier &&
                RiskGuard.Check(changed, without, _rules.Limits, Equity() - dayStart, tradesToday) is { } blocked)
            {
                return TradingResult.Fail(blocked);
            }

            if (changed != order)
            {
                Commit($"MODIFY {orderId}", _state with { Orders = _state.Orders.Replace(order, changed) });
            }

            return TradingResult.Success(orderId);
        }
    }

    public TradingResult Cancel(int orderId)
    {
        lock (_sync)
        {
            if (Find(orderId) is not { } order)
            {
                return TradingResult.Fail("Zlecenie już nie istnieje");
            }

            Commit($"CANCEL {orderId}", _state with { Orders = _state.Orders.Remove(order) });
            return TradingResult.Success(orderId);
        }
    }

    /// <summary>Anuluje oczekujące wejścia. SL i TP otwartych pozycji zostają.</summary>
    public int CancelEntries()
    {
        lock (_sync)
        {
            var rest = _state.Orders.RemoveAll(o => o.Role == OrderRole.Entry);
            var removed = _state.Orders.Count - rest.Count;
            if (removed > 0)
            {
                Commit("CANCEL ENTRIES", _state with { Orders = rest });
            }

            return removed;
        }
    }

    /// <summary>Dodaje SL albo TP dla części pozycji, która go jeszcze nie ma.</summary>
    public TradingResult AddProtection(int positionId, OrderRole role, decimal price, int? quantity = null, OrderOrigin origin = OrderOrigin.Manual)
    {
        lock (_sync)
        {
            if (Position(positionId) is not { } position || _lastPrice is not { } last)
            {
                return TradingResult.Fail("Pozycja jest już zamknięta");
            }

            var free = position.Size - _state.Orders.Where(o => o.Role == role && o.Group == positionId).Sum(o => o.Quantity);
            if (free <= 0)
            {
                return TradingResult.Fail(role == OrderRole.StopLoss ? "Cała pozycja ma już SL" : "Cała pozycja ma już TP");
            }

            var order = Protective(_state.LastOrderId + 1, role, position, Math.Min(free, quantity ?? free), _rules.RoundToTick(price), origin);
            if (order.Quantity <= 0)
            {
                return TradingResult.Fail("Ilość musi być większa od 0");
            }

            if (CheckLevel(order.Side, order.Type, order.Price, last, role) is { } wrong)
            {
                return TradingResult.Fail(wrong);
            }

            Commit($"PROTECT {order.Id}", _state with { Orders = _state.Orders.Add(order), LastOrderId = order.Id });
            return TradingResult.Success(order.Id);
        }
    }

    /// <summary>
    /// Break even wszystkich pozycji jednego kierunku (+1 long, −1 short): ich SL na wspólną cenę, przy której łączny wynik = 0
    /// po prowizji i poślizgu. SL ustawiony już lepiej zostaje, a kontrakty bez SL dostają nowy.
    /// </summary>
    public TradingResult MoveToBreakEven(int direction)
    {
        lock (_sync)
        {
            if (BreakEven(direction) is not { } info)
            {
                return TradingResult.Fail("Brak otwartej pozycji");
            }

            if (info.IsSet)
            {
                return TradingResult.Fail("Stop loss jest już na break even");
            }

            if (info.Missing > 0)
            {
                return TradingResult.Fail($"Break even: brakuje {info.Missing:0.#####} pkt");
            }

            var orders = _state.Orders;
            var lastId = _state.LastOrderId;
            foreach (var position in _state.Positions.Where(p => p.Sign == direction))
            {
                orders = orders.ConvertAll(o => o.Role == OrderRole.StopLoss && o.Group == position.Id && (info.Price - o.Price) * direction > 0
                    ? o with { Price = info.Price }
                    : o);
                var free = position.Size - StopsOf(position, orders).Sum(o => o.Quantity);
                if (free > 0)
                {
                    orders = orders.Add(Protective(++lastId, OrderRole.StopLoss, position, free, info.Price, OrderOrigin.Manual));
                }
            }

            Commit(direction > 0 ? "BREAK EVEN LONG" : "BREAK EVEN SHORT", _state with { Orders = orders, LastOrderId = lastId });
            return TradingResult.Success();
        }
    }

    private static IEnumerable<TradingOrder> StopsOf(TradingPosition position, IEnumerable<TradingOrder> orders) =>
        orders.Where(o => o.Role == OrderRole.StopLoss && o.Group == position.Id);

    // =====================================================================
    // Widok
    // =====================================================================

    public TradingSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new TradingSnapshot
            {
                State = _state,
                Rules = _rules,
                Time = _time,
                LastPrice = _lastPrice,
                OpenProfit = OpenProfit(),
                Equity = Equity(),
                DayProfit = Equity() - DayStart().Cash,
                BreakEvenLong = BreakEven(1),
                BreakEvenShort = BreakEven(-1),
            };
        }
    }

    private decimal OpenProfit() =>
        _lastPrice is { } last ? _state.Positions.Sum(p => p.PointsAt(last) * p.Size) * _rules.PointValue : 0;

    private decimal Equity() => _state.Cash + OpenProfit();

    /// <summary>Kapitał z początku dnia handlowego i liczba transakcji rozpoczętych tego dnia.</summary>
    private (decimal Cash, int Trades) DayStart()
    {
        if (_time is not { } time)
        {
            return (_state.Cash, 0);
        }

        var today = _rules.TradingDay(time);
        var index = _journal.Count - 1;
        while (index >= 0 && _rules.TradingDay(_journal[index].Time) >= today)
        {
            index--;
        }

        var trades = 0;
        for (var i = _state.Trades.Count - 1; i >= 0 && _rules.TradingDay(_state.Trades[i].ClosedAt) >= today; i--)
        {
            trades += _rules.TradingDay(_state.Trades[i].OpenedAt) >= today ? 1 : 0;
        }

        trades += _state.Positions.Count(p => _rules.TradingDay(p.OpenedAt) >= today);
        return (index >= 0 ? _journal[index].State.Cash : _rules.InitialCapital, trades);
    }

    private BreakEvenInfo? BreakEven(int direction)
    {
        var positions = _state.Positions.FindAll(p => p.Sign == direction);
        if (positions.Count == 0 || _lastPrice is not { } last)
        {
            return null;
        }

        // Cena realizacji stopu = SL − poślizg; ma pokryć średnią cenę wejść i prowizję w obie strony.
        var average = positions.Sum(p => p.EntryPrice * p.Size) / positions.Sum(p => p.Size);
        var costs = _rules.Slippage + 2 * _rules.Commission / _rules.PointValue;
        var raw = (average + direction * costs) / _rules.TickSize;
        var price = (direction > 0 ? Math.Ceiling(raw) : Math.Floor(raw)) * _rules.TickSize;

        // SL musi stać za ceną, choćby o tick.
        var missing = Math.Max(0, (price - last) * direction + _rules.TickSize);
        var isSet = positions.TrueForAll(p =>
        {
            var stops = StopsOf(p, _state.Orders).ToList();
            return stops.Sum(o => o.Quantity) >= p.Size && stops.TrueForAll(o => (o.Price - price) * direction >= 0);
        });
        return new BreakEvenInfo(price, missing, isSet);
    }

    // =====================================================================
    // Pomocnicze
    // =====================================================================

    private TradingPosition? Position(int id) => _state.Positions.Find(p => p.Id == id);

    private TradingOrder? Find(int id) => _state.Orders.Find(o => o.Id == id);

    private void Commit(string description, TradingState state)
    {
        _state = state;
        _journal.Add(new TradingEntry(_time!.Value, description, state));
        _version++;
    }

    private void Raise(List<TradingFill> fills)
    {
        if (fills.Count > 0)
        {
            Filled?.Invoke(fills);
        }
    }

    private static Bracket Shift(Bracket bracket, decimal delta)
    {
        ProtectiveLevel Move(ProtectiveLevel level) => level.IsOffset ? level : level with { Value = level.Value + delta };

        return delta == 0
            ? bracket
            : new Bracket(bracket.StopLoss is { } sl ? Move(sl) : null, bracket.TakeProfits.ConvertAll(l => l with { Level = Move(l.Level) }));
    }

    /// <summary>Czy poziom leży po właściwej stronie ceny; null = tak.</summary>
    private static string? CheckLevel(OrderSide side, OrderType type, decimal level, decimal last, OrderRole role = OrderRole.Entry)
    {
        var mustBeBelow = type == OrderType.Limit == (side == OrderSide.Buy);
        if (mustBeBelow ? level < last : level > last)
        {
            return null;
        }

        var name = role switch
        {
            OrderRole.StopLoss => "Stop loss",
            OrderRole.TakeProfit => "Take profit",
            _ => (type == OrderType.Limit ? "Limit " : "Stop ") + (side == OrderSide.Buy ? "kupna" : "sprzedaży"),
        };
        return $"{name} musi być {(mustBeBelow ? "poniżej" : "powyżej")} ceny";
    }

    private string? CheckBracket(TradingOrder order, decimal entry)
    {
        if (order.Bracket.StopLoss is { } sl && !IsBeyond(sl, entry, -order.Sign))
        {
            return $"Stop loss musi być {(order.Sign > 0 ? "poniżej" : "powyżej")} wejścia";
        }

        if (order.Bracket.TakeProfits.Any(l => l.Quantity <= 0 || !IsBeyond(l.Level, entry, order.Sign)))
        {
            return $"Take profit musi być {(order.Sign > 0 ? "powyżej" : "poniżej")} wejścia";
        }

        return null;
    }

    /// <summary>Poziom co najmniej o tick od wejścia we właściwą stronę.</summary>
    private bool IsBeyond(ProtectiveLevel level, decimal entry, int direction)
    {
        var price = _rules.RoundToTick(level.PriceFrom(entry, direction));
        return price > 0 && (price - entry) * direction >= _rules.TickSize;
    }
}
