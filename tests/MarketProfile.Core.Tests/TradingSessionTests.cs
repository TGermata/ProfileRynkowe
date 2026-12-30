using MarketProfile.Core.Trading;

namespace MarketProfile.Core.Tests;

/// <summary>Wirtualne konto: realizacja zleceń, SL / TP, koszty, break even, limity ryzyka i cofanie czasu.</summary>
public class TradingSessionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    private static TradingRules Rules(int slippage = 0, decimal commission = 0, RiskLimits? limits = null) => new()
    {
        TickSize = 0.25m, PointValue = 50m, SlippageTicks = slippage, Commission = commission, InitialCapital = 50_000m,
        Limits = limits ?? new RiskLimits(),
    };

    private static TradingSession Start(decimal price = 6000m, TradingRules? rules = null)
    {
        var s = new TradingSession(rules ?? Rules());
        s.OnTick(T0, price);
        return s;
    }

    private static void Ticks(TradingSession s, int fromSecond, params decimal[] prices)
    {
        for (var i = 0; i < prices.Length; i++)
        {
            s.OnTick(T0.AddSeconds(fromSecond + i), prices[i]);
        }
    }

    private static Bracket Points(decimal? sl, decimal? tp, int quantity) =>
        Bracket.Of(sl is { } a ? ProtectiveLevel.Points(a) : null, tp is { } b ? ProtectiveLevel.Points(b) : null, quantity);

    private static TradingSession Long(int quantity, decimal? sl, decimal? tp, TradingRules? rules = null)
    {
        var s = Start(6000m, rules);
        Assert.True(s.Place(OrderSide.Buy, OrderType.Market, quantity, bracket: Points(sl, tp, quantity)).Ok);
        Ticks(s, 1, 6000m);
        return s;
    }

    private static int Id(TradingSession s) => s.Snapshot().State.Positions[0].Id;

    [Fact]
    public void Rynkowe_RealizujeNastepnaCena_ZPoslizgiemIProwizja()
    {
        var s = Start(6000m, Rules(slippage: 1, commission: 2m));
        s.Place(OrderSide.Buy, OrderType.Market, 2);
        Assert.Empty(s.Snapshot().State.Positions); // czeka na cenę po złożeniu

        Ticks(s, 1, 6001m);
        var v = s.Snapshot();
        Assert.Equal(6001.25m, v.State.Positions.Single().EntryPrice);
        Assert.Equal(49_996m, v.State.Cash);
        Assert.Equal(49_996m - 25m, v.Equity); // 0,25 pkt × 2 × 50
    }

    [Theory]
    [InlineData(false, 5999.75)]
    [InlineData(true, 6000)]
    public void Limit_DomyslniePoPrzejsciuPoziomu_OpcjaDotkniecie(bool onTouch, double fillsAt)
    {
        var s = Start(6002m, Rules() with { FillLimitOnTouch = onTouch });
        Assert.True(s.Place(OrderSide.Buy, OrderType.Limit, 1, 6000m).Ok);
        Ticks(s, 1, 6000.25m);
        Assert.Empty(s.Snapshot().State.Positions);
        Ticks(s, 2, (decimal)fillsAt);
        Assert.Equal(6000m, s.Snapshot().State.Positions.Single().EntryPrice); // po cenie limitu
    }

    [Fact]
    public void Stop_PoLuce_RealizacjaPoCenieRynku()
    {
        var s = Long(1, 8, null, Rules(slippage: 1));
        Ticks(s, 2, 5980m); // luka przez SL
        var trade = Assert.Single(s.Snapshot().State.Trades);
        Assert.Equal(6000.25m, trade.EntryPrice);
        Assert.Equal(5979.75m, trade.ExitPrice);
        Assert.Empty(s.Snapshot().State.Orders);
    }

    [Fact]
    public void TakeProfit_AnulujeStop()
    {
        var s = Long(2, 8, 16);
        Ticks(s, 2, 6016.25m);
        var v = s.Snapshot();
        Assert.Empty(v.State.Positions);
        Assert.Empty(v.State.Orders);
        Assert.Equal(1_600m, v.State.Trades[0].NetProfit);
        Assert.Equal(800m, v.State.Trades[0].InitialRisk);
        Assert.Equal(51_600m, v.Equity);
    }

    [Fact]
    public void DwaTp_PoPierwszymZostajeStopNaReszte()
    {
        var s = Start();
        s.Place(OrderSide.Buy, OrderType.Market, 3, bracket: new Bracket(ProtectiveLevel.Points(8),
            [new TakeProfitLeg(ProtectiveLevel.Points(4), 1), new TakeProfitLeg(ProtectiveLevel.Points(12), 2)]));
        Ticks(s, 1, 6000m, 6004.25m);
        var v = s.Snapshot();
        Assert.Equal(2, v.State.Positions.Single().Quantity);
        Assert.Equal(2, v.State.Orders.Single(o => o.Role == OrderRole.StopLoss).Quantity);
        Assert.Equal(2, v.State.Orders.Single(o => o.Role == OrderRole.TakeProfit).Quantity);

        Ticks(s, 5, 5992m);
        Assert.Empty(s.Snapshot().State.Positions);
        Assert.Empty(s.Snapshot().State.Orders);
        Assert.Equal((4m - 16m) * 50m, s.Snapshot().State.Trades.Single().NetProfit);
    }

    [Fact]
    public void Swieca_SlITpWJednejMinucie_LiczySieSl_Niepewna()
    {
        var s = Long(1, 8, 8);
        s.OnBar(new Bar(T0.AddMinutes(1), 6000m, 6010m, 5990m, 6005m, 100));
        var trade = Assert.Single(s.Snapshot().State.Trades);
        Assert.Equal(5992m, trade.ExitPrice);
        Assert.True(trade.IsUncertain);
    }

    [Fact]
    public void Swieca_SamTp_NieJestNiepewna()
    {
        var s = Long(1, 8, 8);
        s.OnBar(new Bar(T0.AddMinutes(1), 6000m, 6010m, 5999m, 6005m, 100));
        var trade = Assert.Single(s.Snapshot().State.Trades);
        Assert.Equal(6008m, trade.ExitPrice);
        Assert.False(trade.IsUncertain);
    }

    [Fact]
    public void Swieca_WejscieLimitISlWTejSamejMinucie_SlLiczySie()
    {
        var s = Start(6010m);
        s.Place(OrderSide.Buy, OrderType.Limit, 1, 6005m, Points(5, 5, 1));
        s.OnBar(new Bar(T0.AddMinutes(1), 6010m, 6012m, 5999m, 6011m, 100));
        var trade = Assert.Single(s.Snapshot().State.Trades);
        Assert.Equal(6000m, trade.ExitPrice);
        Assert.True(trade.IsUncertain);
    }

    [Fact]
    public void Odwrocenie_ZamykaTransakcjeIUsuwaStareZabezpieczenia()
    {
        var s = Long(2, 8, 16);
        Assert.True(s.Reverse(Id(s), Points(5, null, 2)).Ok);
        Ticks(s, 2, 6004m);
        var v = s.Snapshot();
        Assert.Equal(-2, v.State.Positions.Single().Quantity);
        Assert.Equal(6004m, v.State.Positions.Single().EntryPrice);
        Assert.Equal(400m, v.State.Trades.Single().NetProfit);
        var stop = Assert.Single(v.State.Orders);
        Assert.Equal((OrderSide.Buy, 6009m, 2), (stop.Side, stop.Price, stop.Quantity));
    }

    [Fact]
    public void ZamknieciePolowy_ZmniejszaSlITp_DrugieKlikniecieNieOdwraca()
    {
        var s = Long(2, 8, 16);
        Assert.True(s.ClosePosition(Id(s), 1).Ok);
        Ticks(s, 2, 6002m);
        Assert.All(s.Snapshot().State.Orders, o => Assert.Equal(1, o.Quantity));

        Assert.True(s.ClosePosition(Id(s)).Ok);
        Assert.False(s.ClosePosition(Id(s)).Ok);
        Ticks(s, 3, 6004m, 6005m);
        var v = s.Snapshot();
        Assert.Empty(v.State.Positions);
        Assert.Empty(v.State.Orders);
        Assert.Equal(6m, v.State.Trades.Single().Points); // 2 + 4
        Assert.Equal(6003m, v.State.Trades.Single().ExitPrice);
    }

    // --- Wiele pozycji naraz ---

    [Fact]
    public void KilkaWejsc_OsobnePozycje_WlasneSlTpIWynik()
    {
        var s = Long(1, 8, 4);
        s.Place(OrderSide.Buy, OrderType.Market, 2, bracket: Points(8, 16, 2));
        Ticks(s, 2, 6002m);
        s.Place(OrderSide.Sell, OrderType.Market, 1, bracket: Points(20, null, 1));
        Ticks(s, 3, 6003m);

        var v = s.Snapshot();
        Assert.Equal([(1, 1, 6000m), (2, 2, 6002m), (3, -1, 6003m)], v.State.Positions.Select(p => (p.Number, p.Quantity, p.EntryPrice)));
        Assert.Equal((3m + 2m) * 50m, v.OpenProfit);
        Assert.Equal(5, v.State.Orders.Count);

        Ticks(s, 4, 6004.25m); // TP tylko pierwszej
        v = s.Snapshot();
        var trade = Assert.Single(v.State.Trades);
        Assert.Equal((1, 200m), (trade.Id, trade.NetProfit));
        Assert.Equal([2, 3], v.State.Positions.Select(p => p.Number));
        Assert.Equal([(OrderRole.StopLoss, 2), (OrderRole.TakeProfit, 2), (OrderRole.StopLoss, 1)], v.State.Orders.Select(o => (o.Role, o.Quantity)));

        s.ClosePosition(v.State.Positions[1].Id); // short
        Ticks(s, 5, 6005m);
        Assert.Equal(2, Assert.Single(s.Snapshot().State.Positions).Number);
        Assert.Equal(-100m, s.Snapshot().State.Trades[^1].NetProfit);
        s.Place(OrderSide.Buy, OrderType.Market, 1);
        Ticks(s, 6, 6005m);
        Assert.Equal(4, s.Snapshot().State.Positions[^1].Number); // numery się nie powtarzają
    }

    [Fact]
    public void ZamknijWszystkie_LongiShort()
    {
        var s = Long(1, 8, 16);
        s.Place(OrderSide.Sell, OrderType.Market, 2);
        Ticks(s, 2, 6004m);
        Assert.True(s.CloseAll().Ok);
        Assert.False(s.CloseAll().Ok); // już czekają
        Ticks(s, 3, 6006m);
        var v = s.Snapshot();
        Assert.Empty(v.State.Positions);
        Assert.Empty(v.State.Orders);
        Assert.Equal(50_000m + 300m - 200m, v.Equity);
    }

    [Fact]
    public void BreakEven_WszystkiePozycjeKierunku_DrugiKierunekBezZmian()
    {
        var s = Long(1, 30, null, Rules(slippage: 1, commission: 2.25m));
        Ticks(s, 2, 6010m);
        s.Place(OrderSide.Buy, OrderType.Market, 1); // bez SL
        s.Place(OrderSide.Sell, OrderType.Market, 1, bracket: Points(30, null, 1));
        Ticks(s, 3, 6010m, 6012m);
        var shortStop = s.Snapshot().State.Orders.Single(o => o.Side == OrderSide.Buy);

        Assert.True(s.MoveToBreakEven(1).Ok);
        var state = s.Snapshot().State;
        var stops = state.Orders.Where(o => o.Side == OrderSide.Sell).ToList();
        Assert.Equal(state.Positions.Where(p => p.Sign > 0).Select(p => p.Id), stops.Select(o => o.Group));
        var price = Assert.Single(stops.Select(o => o.Price).Distinct());
        Assert.Contains(shortStop, state.Orders);
        Assert.True(s.Snapshot().BreakEvenLong!.IsSet);
        Assert.False(s.Snapshot().BreakEvenShort!.IsSet);

        Ticks(s, 5, price);
        Assert.InRange(s.Snapshot().State.Trades.Sum(t => t.NetProfit), 0m, 0.25m * 50m * 2);
        Assert.Equal(-1, Assert.Single(s.Snapshot().State.Positions).Sign);
    }

    [Fact]
    public void Swieca_TpJednejISlDrugiejPozycji_NieJestNiepewne()
    {
        var s = Long(1, null, 8);
        s.Place(OrderSide.Sell, OrderType.Market, 1, bracket: Points(8, null, 1));
        Ticks(s, 2, 6000m);
        s.OnBar(new Bar(T0.AddMinutes(1), 6000m, 6010m, 5999m, 6005m, 100));
        Assert.Equal(2, s.Snapshot().State.Trades.Count);
        Assert.All(s.Snapshot().State.Trades, t => Assert.False(t.IsUncertain));
    }

    [Fact]
    public void Limity_LiczaWszystkiePozycjeIOczekujaceWejscia()
    {
        var s = Long(1, null, null, Rules(limits: new RiskLimits { MaxPosition = 4, MaxTradesPerDay = 3 }));
        Assert.True(s.Place(OrderSide.Sell, OrderType.Limit, 1, 6010m).Ok);
        Assert.Contains("Limit pozycji", s.Place(OrderSide.Sell, OrderType.Market, 3).Error);
        Assert.True(s.Reverse(Id(s)).Ok); // zamiana, nie dokładanie
        Assert.Contains("Limit transakcji", s.Place(OrderSide.Buy, OrderType.Limit, 1, 5990m).Error);
    }

    [Fact]
    public void ZleZlecenia_SaOdrzucaneZPowodem()
    {
        var s = Start();
        Assert.Equal("Limit kupna musi być poniżej ceny", s.Place(OrderSide.Buy, OrderType.Limit, 1, 6001m).Error);
        Assert.Equal("Stop kupna musi być powyżej ceny", s.Place(OrderSide.Buy, OrderType.Stop, 1, 5999m).Error);
        Assert.Equal("Stop loss musi być powyżej wejścia",
            s.Place(OrderSide.Sell, OrderType.Market, 1, bracket: Bracket.Of(ProtectiveLevel.At(5990m), null, 1)).Error);
        Assert.False(s.Place(OrderSide.Buy, OrderType.Market, 0).Ok);
        Assert.False(new TradingSession(Rules()).Place(OrderSide.Buy, OrderType.Market, 1).Ok); // brak ceny
        Assert.Empty(s.Snapshot().State.Orders);
    }

    [Fact]
    public void PrzesuniecieLimitu_PrzesuwaSlPodanyJakoCena()
    {
        var s = Start(6010m);
        var id = s.Place(OrderSide.Buy, OrderType.Limit, 1, 6000m, Bracket.Of(ProtectiveLevel.At(5992m), ProtectiveLevel.Points(10), 1)).OrderId;
        Assert.True(s.Modify(id, price: 5996m).Ok);
        Ticks(s, 1, 5995m);
        Assert.Equal([5988m, 6006m], s.Snapshot().State.Orders.Select(o => o.Price));
    }

    [Fact]
    public void PrzesuniecieSl_TylkoZaCena()
    {
        var s = Long(1, 8, null);
        var id = s.Snapshot().State.Orders.Single().Id;
        Assert.Equal("Stop loss musi być poniżej ceny", s.Modify(id, price: 6001m).Error);
        Assert.True(s.Modify(id, price: 5999m).Ok);
        Assert.False(s.Modify(id, quantity: 2).Ok);
    }

    [Theory]
    [InlineData(3, "1,2")] // bez zmian
    [InlineData(5, "1,4")] // TP dalej obejmują całość
    [InlineData(2, "1,1")]
    [InlineData(1, "1")]
    public void ZmianaIlosciWejscia_DopasowujeTp(int quantity, string legs)
    {
        var s = Start(6010m);
        var id = s.Place(OrderSide.Buy, OrderType.Limit, 3, 6000m, new Bracket(null,
            [new TakeProfitLeg(ProtectiveLevel.Points(4), 1), new TakeProfitLeg(ProtectiveLevel.Points(8), 2)])).OrderId;
        Assert.True(s.Modify(id, quantity: quantity).Ok);
        Assert.Equal(legs, string.Join(",", s.Snapshot().State.Orders.Single().Bracket.TakeProfits.Select(l => l.Quantity)));
    }

    [Fact]
    public void ZmianaIlosci_GdyCenaStoiNaPoziomie_JestPrzyjeta()
    {
        var s = Start(6002m);
        var id = s.Place(OrderSide.Buy, OrderType.Limit, 1, 6000m).OrderId;
        Ticks(s, 1, 6000m); // dotknięcie – limit jeszcze czeka
        Assert.True(s.Modify(id, price: 6000m, quantity: 2).Ok);
    }

    [Fact]
    public void ObowiazkowySl_NieDaSieUsunacZOczekujacegoWejscia()
    {
        var s = Start(6010m, Rules(limits: new RiskLimits { RequireStopLoss = true }));
        var id = s.Place(OrderSide.Buy, OrderType.Limit, 1, 6000m, Points(8, null, 1)).OrderId;
        Assert.False(s.Modify(id, bracket: Bracket.None).Ok);
        Assert.NotNull(s.Snapshot().State.Orders.Single().Bracket.StopLoss);
    }

    // --- Break even ---

    [Theory]
    [InlineData(OrderSide.Buy)]
    [InlineData(OrderSide.Sell)]
    public void BreakEven_WszystkieSl_WynikPoTrafieniuNiePonizejZera(OrderSide side)
    {
        var sign = side == OrderSide.Buy ? 1 : -1;
        var s = Start(6000m, Rules(slippage: 1, commission: 2.25m));
        s.Place(side, OrderType.Market, 1, bracket: Points(8, null, 1));
        Ticks(s, 1, 6000m);
        s.Place(side, OrderType.Market, 2, bracket: Points(6, null, 2));
        Ticks(s, 2, 6000m + sign * 1m);
        Assert.Contains("brakuje", s.MoveToBreakEven(sign).Error);

        Ticks(s, 3, 6000m + sign * 10m);
        Assert.True(s.MoveToBreakEven(sign).Ok);
        var stops = s.Snapshot().State.Orders;
        Assert.Equal(2, stops.Count);
        Assert.Single(stops.Select(o => o.Price).Distinct());
        Assert.True(s.Snapshot().BreakEven(sign)!.IsSet);

        Ticks(s, 4, stops[0].Price);
        Assert.Equal(2, s.Snapshot().State.Trades.Count);
        Assert.InRange(s.Snapshot().State.Trades.Sum(t => t.NetProfit), 0m, 0.25m * 50m * 3); // zero albo mniej niż tick na plus
    }

    [Fact]
    public void BreakEven_LepszySlZostaje_CzescBezSlDostajeNowy()
    {
        var s = Long(3, null, null);
        Ticks(s, 2, 6010m);
        s.AddProtection(Id(s), OrderRole.StopLoss, 6005m, 1);
        Assert.True(s.MoveToBreakEven(1).Ok);
        Assert.Equal([(6005m, 1), (6000m, 2)], s.Snapshot().State.Orders.Select(o => (o.Price, o.Quantity)));
    }

    [Theory]
    [InlineData(OrderSide.Buy)]
    [InlineData(OrderSide.Sell)]
    public void BreakEven_PozycjaBezSl_TworzyStopNaZero(OrderSide side)
    {
        var sign = side == OrderSide.Buy ? 1 : -1;
        var s = Start(6000m, Rules(slippage: 1, commission: 2.25m));
        s.Place(side, OrderType.Market, 2);
        Ticks(s, 1, 6000m, 6000m + sign * 5m);
        Assert.Empty(s.Snapshot().State.Orders);

        Assert.True(s.MoveToBreakEven(sign).Ok);
        var stop = Assert.Single(s.Snapshot().State.Orders);
        Assert.Equal((OrderRole.StopLoss, 2), (stop.Role, stop.Quantity));
        Ticks(s, 3, stop.Price);
        Assert.InRange(s.Snapshot().State.Trades.Single().NetProfit, 0m, 25m);
    }

    // --- Ryzyko ---

    [Fact]
    public void WielkoscZRyzyka_ZKosztami_WDol()
    {
        var rules = Rules(slippage: 1, commission: 2.5m);
        Assert.Equal(417.5m, PositionSizer.LossPerContract(rules, 8m)); // 8,25 × 50 + 5
        Assert.Equal(2, PositionSizer.Contracts(rules, 1_000m, 8m));
        Assert.Equal(0, PositionSizer.Contracts(rules, 400m, 8m));
    }

    [Theory]
    [InlineData(4, "50,50", "2,2")]
    [InlineData(3, "50,50", "2,1")]
    [InlineData(1, "50,50", "1,0")]
    [InlineData(1, "30,70", "0,1")]
    [InlineData(3, "34,33,33", "1,1,1")]
    [InlineData(10, "50,25,25", "5,3,2")]
    [InlineData(5, "100", "5")]
    public void PodzialNaKilkaTp_ZawszeDajeCalosc(int quantity, string percents, string expected) =>
        Assert.Equal(expected, string.Join(",", PositionSizer.Split(quantity, [.. percents.Split(',').Select(int.Parse)])));

    [Fact]
    public void Limity_BlokujaWejscia_NieZamykanie()
    {
        var s = Long(2, 8, null, Rules(limits: new RiskLimits { MaxPosition = 2, MaxDailyLoss = 300m, RequireStopLoss = true }));
        Assert.Contains("Limit pozycji", s.Place(OrderSide.Buy, OrderType.Market, 1, bracket: Points(8, null, 1)).Error);
        Ticks(s, 2, 5996m); // −400
        Assert.True(s.ClosePosition(Id(s)).Ok);
        Ticks(s, 3, 5996m);
        Assert.Contains("straty dziennej", s.Place(OrderSide.Buy, OrderType.Market, 1, bracket: Points(8, null, 1)).Error);
    }

    [Fact]
    public void LimitTransakcji_LiczySieOdNowaNastepnegoDnia()
    {
        var s = Long(1, null, null, Rules(limits: new RiskLimits { MaxTradesPerDay = 1 }));
        s.ClosePosition(Id(s));
        Ticks(s, 2, 6010m);
        Assert.Contains("Limit transakcji", s.Place(OrderSide.Buy, OrderType.Market, 1).Error);
        Assert.Equal(500m, s.Snapshot().DayProfit);
        s.OnTick(T0.AddDays(1), 6010m);
        Assert.Equal(0m, s.Snapshot().DayProfit);
        Assert.True(s.Place(OrderSide.Buy, OrderType.Market, 1).Ok);
    }

    // --- Czas ---

    [Fact]
    public void CofniecieIPonowneDane_DajaTenSamStan_BezPodwojnegoLiczenia()
    {
        decimal[] prices = [6000m, 6003m, 6007m, 6001m, 5996m, 5991m, 6004m];
        var straight = Start();
        straight.Place(OrderSide.Buy, OrderType.Market, 2, bracket: Points(8, 16, 2));
        Ticks(straight, 1, prices);

        var s = Start();
        s.Place(OrderSide.Buy, OrderType.Market, 2, bracket: Points(8, 16, 2));
        Ticks(s, 1, prices);
        Assert.Single(s.Snapshot().State.Trades);

        s.ResumeAt(T0.AddSeconds(3));
        Assert.Single(s.Snapshot().State.Positions);
        Assert.Empty(s.Snapshot().State.Trades);

        s.OnTick(T0, 6000m); // wczytanie symulacji powtarza dane od początku sesji
        Ticks(s, 1, prices);
        Assert.Equal(straight.Snapshot().State.Trades, s.Snapshot().State.Trades);
        Assert.Equal(straight.Snapshot().Equity, s.Snapshot().Equity);
    }

    [Fact]
    public void CofnieciePrzedPierwszeZlecenie_KapitalPoczatkowy()
    {
        var s = Long(1, 8, null);
        s.ResumeAt(T0.AddSeconds(-5));
        Assert.False(s.IsActive);
        Assert.Equal(50_000m, s.Snapshot().Equity);
    }

    [Fact]
    public void KilkaTickowZTaSamaChwila_WszystkieSieLicza()
    {
        var s = Long(1, 8, null);
        s.OnTick(T0.AddSeconds(5), 5999m);
        s.OnTick(T0.AddSeconds(5), 5992m);
        Assert.Single(s.Snapshot().State.Trades);
    }

    [Fact]
    public void WartoscPunktu_DomyslnaWlasnaINieznana()
    {
        Assert.Equal(50m, Instrument.ES.EffectivePointValue);
        Assert.Equal(12.5m, (Instrument.ES with { PointValue = 12.5m }).EffectivePointValue);
        Assert.Null((Instrument.ES with { Symbol = "ZZZ" }).EffectivePointValue);
        Assert.Equal(1m, Instrument.BuiltIn.First(i => i.Symbol == "AAPL").EffectivePointValue);
        Assert.All(Instrument.BuiltIn, i => Assert.NotNull(i.EffectivePointValue));
    }

    [Theory]
    [InlineData("2026-11-10T15:00", "2026-11-10")]  // wtorek 10:00 ET
    [InlineData("2026-11-10T23:30", "2026-11-11")]  // wtorek 18:30 ET – noc przed środą
    [InlineData("2026-11-15T23:30", "2026-11-16")]  // niedziela 18:30 ET – poniedziałek
    public void DataHandlowa(string utc, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), Instrument.ES.TradingDateOf(DateTimeOffset.Parse(utc + "Z")));
}
