using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Dziennik transakcji: statystyki, krzywa kapitału, kontekst TPO bez znajomości przyszłości, MAE / MFE i zapis szczegółów.</summary>
public sealed class TradingJournalTests : IDisposable
{
    // Poniedziałek 9.11.2026 i wtorek 10.11.2026, sesja 9:30–16:00 ET (14:30–21:00 UTC).
    private static readonly DateTimeOffset Monday = new(2026, 11, 9, 14, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Tuesday = Monday.AddDays(1);
    private static readonly ProfileSettings Settings = new()
    {
        TickSize = 0.25m,
        TicksPerRow = 4,
        TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"),
        TpoPeriod = TimeSpan.FromMinutes(30),
        Sessions = [new SessionDefinition { Name = SessionNames.Day, Start = new TimeOnly(9, 30), End = new TimeOnly(16, 0) }],
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("mp-journal-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static ClosedTrade Trade(int id, decimal net, decimal points, decimal risk = 0, int quantity = 1, int closedMinute = -1, int direction = 1) => new()
    {
        Id = id,
        Direction = direction,
        Quantity = quantity,
        OpenedAt = Monday,
        ClosedAt = Monday.AddMinutes(closedMinute < 0 ? id : closedMinute),
        EntryPrice = 100,
        ExitPrice = 100 + points / quantity * direction,
        Points = points,
        Commission = 5,
        NetProfit = net,
        InitialRisk = risk,
    };

    // --- Statystyki ---

    [Fact]
    public void Statystyki_ReczniePoliczonyPrzyklad()
    {
        // Kapitał: +200, +100, −50, +350, +350 → szczyt 200, dołek −50: obsunięcie 250.
        var s = TradingStatistics.Of([Trade(1, 200, 8, risk: 100, quantity: 2), Trade(2, -100, -2, risk: 100), Trade(3, -150, -3), Trade(4, 400, 8, risk: 200), Trade(5, 0, 0)]);

        Assert.Equal((5, 2, 2), (s.Count, s.Wins, s.Losses));
        Assert.Equal(0.4m, s.WinRate);
        Assert.Equal(350m, s.NetProfit);
        Assert.Equal(25m, s.Commission);
        Assert.Equal((300m, -125m, 70m), (s.AverageWin, s.AverageLoss, s.Expectancy));
        Assert.Equal((6m, -2.5m, 1.4m), (s.AverageWinPoints, s.AverageLossPoints, s.ExpectancyPoints)); // 8 pkt na 2 kontraktach = 4
        Assert.Equal(2.4m, s.ProfitFactor);
        Assert.Equal(250m, s.MaxDrawdown);
        Assert.Equal(3, s.CountWithRisk);
        Assert.Equal(1m, s.AverageR); // (2 − 1 + 2) / 3
    }

    [Fact]
    public void Statystyki_PustaLista_SameZyski_BrakSl()
    {
        Assert.Equal(0, TradingStatistics.Of([]).Count);
        Assert.Null(TradingStatistics.Of([]).WinRate);

        var wins = TradingStatistics.Of([Trade(1, 50, 1), Trade(2, 70, 2)]);
        Assert.Null(wins.ProfitFactor);
        Assert.Null(wins.AverageLoss);
        Assert.Null(wins.AverageR);
        Assert.Equal(0m, wins.MaxDrawdown);

        Assert.Equal(80m, TradingStatistics.Of([Trade(1, -80, -1)]).MaxDrawdown); // pierwsza strata spada od kapitału początkowego
    }

    [Fact]
    public void KrzywaKapitalu_WedlugWyjscia_JednoczesneZamknieciaToJedenPunkt()
    {
        ClosedTrade[] trades = [Trade(1, -300, -6, closedMinute: 9), Trade(2, 100, 2, closedMinute: 4), Trade(3, 500, 10, closedMinute: 9)];
        var curve = TradingStatistics.EquityCurve(trades, 1000);

        Assert.Equal([1100m, 1300m], curve.Select(p => p.Equity));
        Assert.Equal(0m, TradingStatistics.Of(trades).MaxDrawdown);
    }

    // --- MAE / MFE ---

    [Fact]
    public void MaeMfe_LongIShort_TickiISwiece()
    {
        (decimal, decimal, bool)[] ticks = [(101, 101, false), (97, 97, false), (104, 104, false)];
        Assert.Equal(new TradeExcursion(3, 4, false), TradeExcursion.Of(1, 100, ticks));
        Assert.Equal(new TradeExcursion(4, 3, false), TradeExcursion.Of(-1, 100, ticks));
        Assert.Equal(new TradeExcursion(0, 5, true), TradeExcursion.Of(1, 100, [(102, 105, true)])); // cena nigdy nie poszła przeciw
    }

    // --- Kontekst i analiza z bazy ---

    private MarketDataStore Market() => new(Path.Combine(_dir, "market.db"));

    private static Bar Bar(DateTimeOffset time, decimal low, decimal high, decimal? open = null) => new(time, open ?? low, high, low, high, 100);

    /// <summary>Poniedziałek: 390 minut w zakresie 100–110, najwięcej liter przy 100–102.</summary>
    private static IEnumerable<Bar> MondayBars() => Enumerable.Range(0, 390).Select(m => m < 30 ? Bar(Monday.AddMinutes(m), 100, 110) : Bar(Monday.AddMinutes(m), 100, 102));

    private static ClosedTrade At(DateTimeOffset opened, DateTimeOffset closed, decimal entry, decimal exit, int direction = 1) => new()
    {
        Id = 1, Direction = direction, Quantity = 1, OpenedAt = opened, ClosedAt = closed, EntryPrice = entry, ExitPrice = exit,
        Points = (exit - entry) * direction, Commission = 0, NetProfit = 0,
    };

    [Fact]
    public void Kontekst_MiejsceWzgledemWczoraj_TypOtwarciaDopieroPoLiterzeB()
    {
        var store = Market();
        store.InsertBars("ES", MondayBars(), MarketDataStore.SourceBroker);
        // Wtorek: otwarcie 120 (nad zakresem) i ruch w górę bez powrotu – Open-Drive.
        store.InsertBars("ES", Enumerable.Range(0, 120).Select(m => Bar(Tuesday.AddMinutes(m), 120 + m * 0.25m, 121 + m * 0.25m)), MarketDataStore.SourceBroker);
        var analyzer = new TradeAnalyzer(store, "ES", Settings);

        var inB = analyzer.Analyze(At(Tuesday.AddMinutes(45), Tuesday.AddMinutes(50), 131, 132))!.Value.Context!;
        Assert.Equal('B', inB.Letter);
        Assert.Equal(OpenType.None, inB.OpenType);
        Assert.Equal(ValueLocation.AboveRange, inB.EntryVsPreviousValue);
        Assert.Equal(ValueLocation.AboveRange, inB.OpenVsPreviousValue);
        Assert.InRange(inB.PreviousPoc!.Value, 100, 102);
        Assert.NotEqual("IBH", inB.NearestLevel); // IB jeszcze trwa

        var inC = analyzer.Analyze(At(Tuesday.AddMinutes(70), Tuesday.AddMinutes(75), 135.75m, 138))!.Value.Context!;
        Assert.Equal('C', inC.Letter);
        Assert.Equal((OpenType.OpenDrive, 1), (inC.OpenType, inC.OpenDirection));
        Assert.Equal("IBH", inC.NearestLevel);
        Assert.Equal(135.75m, inC.NearestLevelPrice);
    }

    [Fact]
    public void Kontekst_NieZnaPrzyszlosci_AniMinutyWejscia()
    {
        var store = Market();
        store.InsertBars("ES", MondayBars(), MarketDataStore.SourceBroker);
        store.InsertBars("ES", Enumerable.Range(0, 40).Select(m => Bar(Tuesday.AddMinutes(m), 100, 103)), MarketDataStore.SourceBroker);
        var opened = Tuesday.AddMinutes(41); // realizacja w świecy 10:10, rozliczonej o 10:11
        store.InsertBars("ES", [Bar(Tuesday.AddMinutes(40), 100, 101)], MarketDataStore.SourceBroker);
        var trade = At(opened, opened, 100, 101);
        var before = new TradeAnalyzer(store, "ES", Settings).Analyze(trade)!.Value.Context;

        // Inna minuta wejścia i gwałtowny ruch później – kontekst ma być ten sam.
        store.InsertBars("ES", Enumerable.Range(41, 300).Select(m => Bar(Tuesday.AddMinutes(m), 80, 160)), MarketDataStore.SourceBroker);
        var after = new TradeAnalyzer(store, "ES", Settings).Analyze(trade)!.Value.Context;

        Assert.NotNull(before);
        Assert.Equal(before, after);
        Assert.Equal('B', before.Letter);
    }

    [Fact]
    public void Kontekst_WejscieWPierwszejMinucieSesji_BezBiezacegoProfilu()
    {
        var store = Market();
        store.InsertBars("ES", MondayBars().Append(Bar(Tuesday, 105, 106)), MarketDataStore.SourceBroker);
        var context = new TradeAnalyzer(store, "ES", Settings).Analyze(At(Tuesday.AddMinutes(1), Tuesday.AddMinutes(1), 105, 106))!.Value.Context!;

        Assert.Equal('A', context.Letter);
        Assert.Null(context.Poc);
        Assert.Equal(ValueLocation.None, context.EntryVsValue);
        Assert.Equal(ValueLocation.AboveValue, context.EntryVsPreviousValue);
        Assert.Equal(new DateOnly(2026, 11, 10), context.TradingDate);
    }

    [Fact]
    public void Analiza_TickiOdWejsciaDoWyjscia_SwiecaWyjsciaTylkoDoCenyWyjscia_BrakDanychNull()
    {
        var store = Market();
        store.InsertTicks("ES", [new(Tuesday, 90, 1), new(Tuesday.AddSeconds(10), 100, 1), new(Tuesday.AddSeconds(20), 98, 1),
            new(Tuesday.AddSeconds(30), 103, 1), new(Tuesday.AddSeconds(40), 120, 1)], MarketDataStore.SourceBroker);
        var analyzer = new TradeAnalyzer(store, "ES", Settings);
        Assert.Equal(new TradeExcursion(2, 3, false), analyzer.Analyze(At(Tuesday.AddSeconds(10), Tuesday.AddSeconds(30), 100, 103))!.Value.Excursion);

        store.InsertBars("ES", [Bar(Tuesday.AddMinutes(5), 99, 104, open: 100), Bar(Tuesday.AddMinutes(6), 70, 101, open: 101)], MarketDataStore.SourceBroker);
        Assert.Equal(new TradeExcursion(5, 4, true), analyzer.Analyze(At(Tuesday.AddMinutes(6), Tuesday.AddMinutes(7), 100, 95))!.Value.Excursion);

        // Wejście i wyjście w tej samej minucie bez ticków: cena się nie zmieniła, ale kontekst jest.
        var inside = analyzer.Analyze(At(Tuesday.AddMinutes(6).AddSeconds(10), Tuesday.AddMinutes(6).AddSeconds(40), 100.25m, 99.75m))!.Value;
        Assert.Equal(new TradeExcursion(0.5m, 0, false), inside.Excursion);
        Assert.NotNull(inside.Context);

        Assert.Null(analyzer.Analyze(At(Tuesday.AddDays(3), Tuesday.AddDays(3).AddMinutes(5), 100, 95)));
    }

    // --- Zapis ---

    [Fact]
    public void Szczegoly_NotatkaPrzezywaPrzeliczenie_ACofnietaTransakcjaZnika()
    {
        var path = Path.Combine(_dir, "simulation.db");
        var rules = new TradingRules { TickSize = 0.25m, PointValue = 50m };
        var account = TradingAccount.New(new TradingStore(path), rules, "ES 1");
        var s = account.Session;
        s.OnTick(Monday, 100);
        s.Place(OrderSide.Buy, OrderType.Market, 1, bracket: Bracket.Of(ProtectiveLevel.Points(5), null, 1));
        s.OnTick(Monday.AddSeconds(1), 100);
        s.OnTick(Monday.AddSeconds(2), 104);
        s.ClosePosition(1);
        account.Save("ES", withTime: true);

        var store = new TradingStore(path); // ponowne uruchomienie
        var id = account.Stored!.Id;
        var trade = Assert.Single(store.Trades(id));
        Assert.Equal(s.Snapshot().State.Trades[0], trade.Trade);
        Assert.Null(trade.Excursion);
        Assert.Equal(TradeNote.Empty, trade.Note);

        var note = new TradeNote("odbicie od VAL", "wejście za wcześnie", false);
        var context = new TradeContext
        {
            Session = SessionNames.Day, TradingDate = new DateOnly(2026, 11, 9), Letter = 'C', TpoMinutes = 30, Poc = 100.25m, ValueAreaHigh = 103, ValueAreaLow = 99,
            EntryVsValue = ValueLocation.InValue, PreviousPoc = 98, EntryVsPreviousValue = ValueLocation.AboveRange, OpenVsPreviousValue = ValueLocation.BelowValue,
            OpenType = OpenType.OpenTestDrive, OpenDirection = -1, NearestLevel = "POC", NearestLevelPrice = 100.25m,
        };
        store.SaveNote(trade.Id, note);
        store.SaveAnalysis(trade.Id, null, new TradeExcursion(9, 9, true));
        store.SaveAnalysis(trade.Id, context, new TradeExcursion(1.25m, 4, false));
        Assert.Equal(trade with { Context = context, Excursion = new TradeExcursion(1.25m, 4, false), Note = note }, Assert.Single(store.Trades(id)));
        store.SaveNote(trade.Id, note with { FollowedPlan = null });
        Assert.Equal(context, store.Trades(id)[0].Context);
        Assert.Equal(["odbicie od VAL"], store.Setups());

        s.RewindTo(Monday.AddSeconds(1));
        account.Save("ES", withTime: true);
        Assert.Empty(store.Trades(id));
    }
}
