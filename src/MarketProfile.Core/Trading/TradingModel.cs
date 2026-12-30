using System.Collections.Immutable;

namespace MarketProfile.Core.Trading;

/// <summary>Strona zlecenia.</summary>
public enum OrderSide
{
    Buy,
    Sell,
}

/// <summary>Rodzaj zlecenia.</summary>
public enum OrderType
{
    /// <summary>Po cenie rynku – pierwsza cena po złożeniu.</summary>
    Market,

    /// <summary>Po podanej cenie albo lepszej.</summary>
    Limit,

    /// <summary>Po rynku, gdy cena dojdzie do poziomu.</summary>
    Stop,
}

/// <summary>Rola zlecenia. <see cref="Entry"/> otwiera nową pozycję, pozostałe zmniejszają swoją (<see cref="TradingOrder.Group"/>).</summary>
public enum OrderRole
{
    Entry,
    StopLoss,
    TakeProfit,
    Close,
}

/// <summary>Kto złożył zlecenie.</summary>
public enum OrderOrigin
{
    Manual,
    Strategy,
    Ai,
}

/// <summary>
/// Poziom SL albo TP: odległość w punktach od ceny wejścia (<paramref name="IsOffset"/>, zawsze dodatnia) albo cena.
/// </summary>
public readonly record struct ProtectiveLevel(decimal Value, bool IsOffset)
{
    public static ProtectiveLevel Points(decimal points) => new(points, true);

    public static ProtectiveLevel At(decimal price) => new(price, false);

    /// <summary>Cena poziomu dla wejścia po <paramref name="entry"/>; <paramref name="direction"/>: +1 = w górę od wejścia, −1 = w dół.</summary>
    public decimal PriceFrom(decimal entry, int direction) => IsOffset ? entry + direction * Value : Value;
}

/// <summary>Część pozycji zamykana na jednym poziomie TP.</summary>
public sealed record TakeProfitLeg(ProtectiveLevel Level, int Quantity);

/// <summary>Zabezpieczenie wejścia: SL dla całości i dowolnie wiele TP.</summary>
public sealed record Bracket(ProtectiveLevel? StopLoss, ImmutableList<TakeProfitLeg> TakeProfits)
{
    public static Bracket None { get; } = new(null, []);

    /// <summary>SL i jeden TP na całą ilość.</summary>
    public static Bracket Of(ProtectiveLevel? stopLoss, ProtectiveLevel? takeProfit, int quantity) =>
        new(stopLoss, takeProfit is { } tp ? [new TakeProfitLeg(tp, quantity)] : []);

    /// <summary>Kontrakty objęte przez TP.</summary>
    public int TargetQuantity => TakeProfits.Sum(l => l.Quantity);

    /// <summary>
    /// Dopasowuje TP do nowej wielkości wejścia: TP obejmujące całość dalej obejmują całość, a nadmiar znika od ostatniego.
    /// </summary>
    public Bracket Resize(int oldQuantity, int newQuantity)
    {
        var total = TargetQuantity;
        if (TakeProfits.Count == 0 || (newQuantity >= total && total < oldQuantity))
        {
            return this;
        }

        var legs = TakeProfits;
        var change = newQuantity - total;
        while (legs.Count > 0 && change != 0)
        {
            var last = legs[^1];
            if (last.Quantity + change > 0)
            {
                return this with { TakeProfits = legs.SetItem(legs.Count - 1, last with { Quantity = last.Quantity + change }) };
            }

            change += last.Quantity;
            legs = legs.RemoveAt(legs.Count - 1);
        }

        return this with { TakeProfits = legs };
    }
}

/// <summary>Zlecenie czekające na realizację.</summary>
public sealed record TradingOrder
{
    public required int Id { get; init; }
    public required OrderSide Side { get; init; }
    public required OrderType Type { get; init; }
    public OrderRole Role { get; init; } = OrderRole.Entry;
    public required int Quantity { get; init; }

    /// <summary>Cena limitu / stopu (0 dla zlecenia rynkowego).</summary>
    public decimal Price { get; init; }

    public DateTimeOffset PlacedAt { get; init; }
    public OrderOrigin Origin { get; init; }

    /// <summary>Pozycja, której dotyczy SL, TP albo zamknięcie (<see cref="TradingPosition.Id"/>); 0 dla wejść.</summary>
    public int Group { get; init; }

    /// <summary>SL i TP, które powstaną po realizacji wejścia.</summary>
    public Bracket Bracket { get; init; } = Bracket.None;

    public bool IsProtective => Role is OrderRole.StopLoss or OrderRole.TakeProfit;
    public int Sign => Side == OrderSide.Buy ? 1 : -1;
}

/// <summary>Otwarta pozycja z jednego wejścia. Pozycje są niezależne – także long i short w tym samym czasie.</summary>
public sealed record TradingPosition
{
    /// <summary>Identyfikator: numer zlecenia wejścia.</summary>
    public required int Id { get; init; }

    /// <summary>Kolejny numer transakcji w sesji (od 1) – dla użytkownika.</summary>
    public required int Number { get; init; }

    /// <summary>Liczba kontraktów ze znakiem: dodatnia = long, ujemna = short.</summary>
    public required int Quantity { get; init; }

    public required decimal EntryPrice { get; init; }

    public required DateTimeOffset OpenedAt { get; init; }
    public OrderOrigin Origin { get; init; }

    // --- Dane całej transakcji (także części już zamkniętych) ---
    public int EntryQuantity { get; init; }
    public int ExitQuantity { get; init; }
    public decimal ExitNotional { get; init; }
    public decimal RealizedPoints { get; init; }
    public decimal Commission { get; init; }
    public decimal InitialRisk { get; init; }
    public bool IsUncertain { get; init; }

    public int Sign => Math.Sign(Quantity);
    public int Size => Math.Abs(Quantity);

    /// <summary>Wynik w punktach na kontrakt po cenie <paramref name="price"/>.</summary>
    public decimal PointsAt(decimal price) => (price - EntryPrice) * Sign;
}

/// <summary>Zamknięta transakcja (jedna pozycja, także zamykana częściami).</summary>
public sealed record ClosedTrade
{
    /// <summary>Numer transakcji (<see cref="TradingPosition.Number"/>).</summary>
    public required int Id { get; init; }

    /// <summary>+1 = long, −1 = short.</summary>
    public required int Direction { get; init; }
    public required int Quantity { get; init; }
    public required DateTimeOffset OpenedAt { get; init; }
    public required DateTimeOffset ClosedAt { get; init; }
    public required decimal EntryPrice { get; init; }
    public required decimal ExitPrice { get; init; }

    /// <summary>Punkty × kontrakty, bez kosztów.</summary>
    public required decimal Points { get; init; }
    public required decimal Commission { get; init; }

    /// <summary>Wynik w walucie po prowizji.</summary>
    public required decimal NetProfit { get; init; }

    /// <summary>Strata na pierwotnych SL (waluta); 0 = wejście bez SL.</summary>
    public decimal InitialRisk { get; init; }

    /// <summary>Kolejność zdarzeń w minucie bez ticków nieznana – przyjęto gorszy wariant.</summary>
    public bool IsUncertain { get; init; }
    public OrderOrigin Origin { get; init; }
}

/// <summary>Realizacja zlecenia; <paramref name="PositionId"/> – pozycja, którą otworzyła albo zmniejszyła.</summary>
public sealed record TradingFill(int OrderId, int PositionId, OrderSide Side, OrderRole Role, int Quantity, decimal Price, DateTimeOffset Time,
    decimal Commission, bool IsUncertain);

/// <summary>Zasady rachunku i realizacji zleceń (z instrumentu i ustawień).</summary>
public sealed record TradingRules
{
    public required decimal TickSize { get; init; }

    /// <summary>Ile waluty wart jest 1 punkt na 1 kontrakcie.</summary>
    public required decimal PointValue { get; init; }
    public string Currency { get; init; } = "USD";

    /// <summary>Prowizja za kontrakt i stronę.</summary>
    public decimal Commission { get; init; }

    /// <summary>Poślizg zleceń rynkowych i stop (w tickach).</summary>
    public int SlippageTicks { get; init; } = 1;

    /// <summary>Limit realizowany już przy dotknięciu poziomu (domyślnie dopiero, gdy cena go przejdzie).</summary>
    public bool FillLimitOnTouch { get; init; }
    public decimal InitialCapital { get; init; } = 50_000m;
    public RiskLimits Limits { get; init; } = new();

    /// <summary>Data handlowa danej chwili (limity i wynik dnia).</summary>
    public Func<DateTimeOffset, DateOnly> TradingDay { get; init; } = t => DateOnly.FromDateTime(t.UtcDateTime);

    public decimal Slippage => SlippageTicks * TickSize;

    public decimal RoundToTick(decimal price) => Math.Round(price / TickSize, MidpointRounding.AwayFromZero) * TickSize;
}

/// <summary>Limity ryzyka – blokują nowe wejścia, nigdy zamykanie. Null = bez limitu.</summary>
public sealed record RiskLimits
{
    /// <summary>Kontrakty wszystkich otwartych pozycji razem (long i short się sumują).</summary>
    public int? MaxPosition { get; init; }
    public decimal? MaxDailyLoss { get; init; }
    public int? MaxTradesPerDay { get; init; }
    public bool RequireStopLoss { get; init; }
}

/// <summary>Wynik polecenia: przyjęte albo powód odrzucenia.</summary>
public readonly record struct TradingResult(bool Ok, string? Error, int OrderId = 0)
{
    public static TradingResult Success(int orderId = 0) => new(true, null, orderId);

    public static TradingResult Fail(string error) => new(false, error);
}

/// <summary>Pełny stan konta po jednym zdarzeniu – niezmienny, więc cofnięcie czasu to powrót do starszego stanu.</summary>
public sealed record TradingState
{
    /// <summary>Otwarte pozycje – od najstarszej.</summary>
    public ImmutableList<TradingPosition> Positions { get; init; } = [];
    public ImmutableList<TradingOrder> Orders { get; init; } = [];

    /// <summary>Kapitał po zamkniętych częściach i prowizjach (bez wyniku otwartych pozycji).</summary>
    public required decimal Cash { get; init; }
    public ImmutableList<ClosedTrade> Trades { get; init; } = [];
    public ImmutableList<TradingFill> Fills { get; init; } = [];
    public int LastOrderId { get; init; }
}

/// <summary>Wpis dziennika zdarzeń: co się stało i stan konta po zdarzeniu.</summary>
public sealed record TradingEntry(DateTimeOffset Time, string Event, TradingState State);

/// <summary>Break even jednego kierunku: wspólna cena SL, przy której łączny wynik jego pozycji = 0 po kosztach.</summary>
/// <param name="Price">Cena SL.</param>
/// <param name="Missing">Ile punktów brakuje cenie, żeby SL można było tam ustawić (0 = można).</param>
/// <param name="IsSet">Wszystkie SL są już na tym poziomie albo lepiej i obejmują wszystkie kontrakty.</param>
public sealed record BreakEvenInfo(decimal Price, decimal Missing, bool IsSet);

/// <summary>Niezmienna migawka konta dla widoku.</summary>
public sealed record TradingSnapshot
{
    public required TradingState State { get; init; }
    public required TradingRules Rules { get; init; }
    public DateTimeOffset? Time { get; init; }
    public decimal? LastPrice { get; init; }

    /// <summary>Wynik wszystkich otwartych pozycji w walucie (bez prowizji, które są już w <see cref="TradingState.Cash"/>).</summary>
    public decimal OpenProfit { get; init; }
    public decimal Equity { get; init; }
    public decimal DayProfit { get; init; }

    /// <summary>Break even longów i shortów; null – brak pozycji w tym kierunku.</summary>
    public BreakEvenInfo? BreakEvenLong { get; init; }
    public BreakEvenInfo? BreakEvenShort { get; init; }

    public BreakEvenInfo? BreakEven(int direction) => direction > 0 ? BreakEvenLong : BreakEvenShort;
}
