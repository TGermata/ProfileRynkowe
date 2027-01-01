using MarketProfile.Core;
using MarketProfile.Core.Trading;

namespace MarketProfile.Core.Tests;

/// <summary>Zlecenie rynkowe realizuje się od razu po cenie widocznej na ekranie – nie minutę później po otwarciu minionej świecy.</summary>
public class TradingMarketOrderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 18, 53, 0, TimeSpan.Zero);

    private static TradingSession Session(decimal slippage = 1) => new(new TradingRules
    {
        TickSize = 0.25m, PointValue = 50m, Currency = "USD", SlippageTicks = (int)slippage, InitialCapital = 50_000m,
    });

    [Fact]
    public void Kupno_MiedzySwiecami_OdRazuPoCenieZEkranu()
    {
        var s = Session();
        s.OnBar(new Bar(T0.AddMinutes(-1), 7650m, 7650m, 7643m, 7643.50m, 100));
        s.AdvanceClock(T0.AddSeconds(20));
        Assert.True(s.Place(OrderSide.Buy, OrderType.Market, 1).Ok);

        var position = Assert.Single(s.Snapshot().State.Positions); // bez czekania na następną świecę
        Assert.Equal(7643.75m, position.EntryPrice);
        Assert.Equal(T0.AddSeconds(20), position.OpenedAt);

        s.OnBar(new Bar(T0, 7643.50m, 7644m, 7631m, 7636m, 100));
        Assert.Equal(7643.75m, Assert.Single(s.Snapshot().State.Positions).EntryPrice);
    }

    public static TheoryData<bool, OrderSide> Warianty => new()
    {
        { true, OrderSide.Buy }, { true, OrderSide.Sell }, { false, OrderSide.Buy }, { false, OrderSide.Sell },
    };

    /// <summary>Kolejne ceny na ekranie: jako ticki albo jako świece, których otwarcie jest inne niż cena bieżąca.</summary>
    private static void Price(TradingSession s, bool ticks, int minute, decimal price)
    {
        if (ticks)
        {
            s.OnTick(T0.AddMinutes(minute), price);
        }
        else
        {
            s.OnBar(new Bar(T0.AddMinutes(minute - 1), price - 3, price + 1, price - 4, price, 100));
        }
    }

    [Theory]
    [MemberData(nameof(Warianty))]
    public void KazdePolecenieRynkowe_CenaZEkranuZPoslizgiem(bool ticks, OrderSide side)
    {
        var sign = side == OrderSide.Buy ? 1 : -1;
        var s = Session();
        Price(s, ticks, 0, 7643.50m);
        s.Place(side, OrderType.Market, 4, bracket: Bracket.Of(ProtectiveLevel.Points(20), ProtectiveLevel.Points(30), 4));
        var position = s.Snapshot().State.Positions.Single();
        Assert.Equal(7643.50m + sign * 0.25m, position.EntryPrice);
        Assert.Equal([position.EntryPrice - sign * 20, position.EntryPrice + sign * 30], s.Snapshot().State.Orders.Select(o => o.Price));

        Price(s, ticks, 1, 7646m);
        Assert.True(s.ClosePosition(position.Id, 2).Ok); // połowa
        Assert.Equal(2, s.Snapshot().State.Positions.Single().Size);
        Assert.Equal(7646m - sign * 0.25m, s.Snapshot().State.Fills[^1].Price);

        Price(s, ticks, 2, 7648m);
        Assert.True(s.Reverse(position.Id).Ok);
        var reversed = s.Snapshot().State.Positions.Single();
        Assert.Equal((-sign, 2, 7648m - sign * 0.25m), (reversed.Sign, reversed.Size, reversed.EntryPrice));

        Price(s, ticks, 3, 7645m);
        Assert.True(s.CloseAll().Ok);
        Assert.Empty(s.Snapshot().State.Positions);
        Assert.Empty(s.Snapshot().State.Orders);
        Assert.Equal(7645m + sign * 0.25m, s.Snapshot().State.Trades[^1].ExitPrice);
    }

    [Fact]
    public void WejscieIWyjscieWJednejMinucie_KosztTylkoPoslizg()
    {
        var s = Session();
        Price(s, ticks: false, 0, 7643.50m);
        s.AdvanceClock(T0.AddSeconds(10));
        s.Place(OrderSide.Buy, OrderType.Market, 1);
        s.AdvanceClock(T0.AddSeconds(40));
        s.ClosePosition(1);
        var trade = Assert.Single(s.Snapshot().State.Trades);
        Assert.Equal((T0.AddSeconds(10), T0.AddSeconds(40), -0.50m), (trade.OpenedAt, trade.ClosedAt, trade.Points));
    }

    /// <summary>Świeca, po której cenie kliknięto, była przed wejściem – nie może trafić nowego SL ani liczyć się do MAE.</summary>
    [Fact]
    public void WejscieNaKoncuSwiecy_TaSwiecaNieDotyczyPozycji()
    {
        var s = Session();
        Price(s, ticks: false, 0, 7643.50m); // zakres świecy obejmuje SL
        s.Place(OrderSide.Buy, OrderType.Market, 1, bracket: Bracket.Of(ProtectiveLevel.Points(2), null, 1));
        Assert.True(Assert.Single(s.Snapshot().State.Positions).OpenedAt > s.MarketTime);

        s.OnBar(new Bar(T0, 7643.50m, 7644m, 7640m, 7641m, 100)); // dopiero następna
        Assert.Equal(7641.50m, Assert.Single(s.Snapshot().State.Trades).ExitPrice); // SL 7641,75 − 1 tick
    }

    [Fact]
    public void Cofniecie_UsuwaWejscieIPrzywracaPozycje()
    {
        var s = Session();
        Price(s, ticks: false, 0, 7643.50m);
        s.AdvanceClock(T0.AddSeconds(10));
        s.Place(OrderSide.Buy, OrderType.Market, 1);
        s.AdvanceClock(T0.AddSeconds(40));
        s.ClosePosition(1);

        s.RewindTo(T0.AddSeconds(39));
        Assert.Single(s.Snapshot().State.Positions);
        s.RewindTo(T0.AddSeconds(9));
        Assert.Empty(s.Snapshot().State.Positions);
        Assert.Empty(s.Snapshot().State.Orders);
    }

    /// <summary>Sesja zapisana starszą wersją mogła mieć zlecenie rynkowe czekające na następną cenę – nie może w niej utknąć.</summary>
    [Fact]
    public void CzekajaceZlecenieZeStarejSesji_RealizujeSieNaNastepnejCenie()
    {
        var order = new TradingOrder { Id = 1, Side = OrderSide.Buy, Type = OrderType.Market, Quantity = 1, PlacedAt = T0 };
        var state = new TradingState { Cash = 50_000m, Orders = [order], LastOrderId = 1 };
        var s = TradingSession.Restore(Session().Rules, [new TradingEntry(T0, "PLACE 1", state)], T0, T0);
        s.OnTick(T0.AddSeconds(1), 7640m);
        Assert.Equal(7640.25m, Assert.Single(s.Snapshot().State.Positions).EntryPrice);
        Assert.Empty(s.Snapshot().State.Orders);
    }

    [Fact]
    public void ZdarzenieRealizacji_PozaPoleceniem_WidziNowaPozycje()
    {
        var s = Session();
        Price(s, ticks: true, 0, 7643.50m);
        var seen = new List<int>();
        s.Filled += fills => seen.Add(fills.Count * 10 + s.Snapshot().State.Positions.Count);
        s.Place(OrderSide.Buy, OrderType.Market, 1);
        s.Place(OrderSide.Sell, OrderType.Market, 1);
        s.CloseAll();
        Assert.Equal([11, 12, 20], seen);
    }
}
