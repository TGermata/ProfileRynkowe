using System.Text.Json;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Zapis sesji tradingowej: stan po ponownym uruchomieniu, cofnięte wpisy, nazwane sesje, obok słabych poziomów.</summary>
public sealed class TradingStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly TradingRules Rules = new() { TickSize = 0.25m, PointValue = 50m, Commission = 2.25m, InitialCapital = 50_000m };
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"mp-trading-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            File.Delete(file);
        }
    }

    private TradingAccount Reopen()
    {
        var store = new TradingStore(_path);
        return TradingAccount.Open(store, store.Active("ES")!, Rules with { InitialCapital = 1m });
    }

    private static void Ticks(TradingSession s, int from, params decimal[] prices)
    {
        for (var i = 0; i < prices.Length; i++)
        {
            s.OnTick(T0.AddSeconds(from + i), prices[i]);
        }
    }

    private static string Dump(TradingSession s) => JsonSerializer.Serialize(s.Journal);

    private long Count(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Transakcja zamknięta, otwarta pozycja z SL i dwoma TP oraz oczekujący limit z własnym SL podanym jako cena.</summary>
    private static void Trade(TradingSession s)
    {
        Ticks(s, 0, 6000m);
        s.Place(OrderSide.Sell, OrderType.Market, 1);
        Ticks(s, 1, 6000m, 5990m);
        s.ClosePosition(1);
        Ticks(s, 3, 5990m);
        s.Place(OrderSide.Buy, OrderType.Market, 2, bracket: new Bracket(ProtectiveLevel.Points(8),
            [new TakeProfitLeg(ProtectiveLevel.Points(4), 1), new TakeProfitLeg(ProtectiveLevel.Points(12), 1)]));
        Ticks(s, 4, 5990m, 5992m);
        s.Place(OrderSide.Buy, OrderType.Limit, 1, 5985m, Bracket.Of(ProtectiveLevel.At(5980m), null, 1));
    }

    [Fact]
    public void PonowneUruchomienie_TenSamStanICzas_ADalszyPrzebiegIdentyczny()
    {
        var account = TradingAccount.New(new TradingStore(_path), Rules, "ES 1");
        Trade(account.Session);
        account.Session.AdvanceClock(T0.AddSeconds(5.4));
        Assert.True(account.Save("ES", withTime: false));

        var restored = Reopen();
        Assert.Equal("ES 1", restored.Name);
        Assert.Equal(Dump(account.Session), Dump(restored.Session));
        Assert.Equal(T0.AddSeconds(5.4), restored.Session.Time);
        Assert.Equal(T0.AddSeconds(5), restored.Session.MarketTime);
        Assert.Equal(50_000m, restored.Session.Rules.InitialCapital); // z bazy, nie z ustawień

        // Symulacja po uruchomieniu powtarza dane od początku sesji.
        restored.Session.ResumeAt(restored.Session.Time!.Value);
        Ticks(restored.Session, 0, 6000m, 6000m, 5990m, 5990m, 5990m, 5992m);
        foreach (var s in new[] { account.Session, restored.Session })
        {
            Ticks(s, 6, 5994.5m, 5984m, 5979m, 5979m);
        }

        Assert.Equal(account.Session.Snapshot().Equity, restored.Session.Snapshot().Equity);
        Assert.Equal(account.Session.Snapshot().State.Trades, restored.Session.Snapshot().State.Trades);
        Assert.Equal(3, restored.Session.Snapshot().State.Trades.Count);
    }

    [Fact]
    public void Cofniecie_OznaczaWpisy_NieKasuje()
    {
        var account = TradingAccount.New(new TradingStore(_path), Rules, "ES 1");
        Trade(account.Session);
        account.Save("ES", withTime: true);
        var all = Count("SELECT COUNT(*) FROM trading_events");
        Assert.Equal(1, Count("SELECT COUNT(*) FROM trades WHERE undone_at IS NULL"));

        account.Session.ResumeAt(T0.AddSeconds(1));
        account.Save("ES", withTime: true);
        Assert.Equal(all, Count("SELECT COUNT(*) FROM trading_events"));
        Assert.Equal(2, Count("SELECT COUNT(*) FROM trading_events WHERE undone_at IS NULL"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM trades WHERE undone_at IS NULL"));

        Ticks(account.Session, 2, 5995m);
        Assert.True(account.Session.ClosePosition(1).Ok);
        account.Save("ES", withTime: true);
        var restored = Reopen();
        Assert.Equal(Dump(account.Session), Dump(restored.Session));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM trades WHERE undone_at IS NULL"));
    }

    [Fact]
    public void ZapisPrzyrostowy_IBezZmianNicNieRobi()
    {
        var account = TradingAccount.New(new TradingStore(_path), Rules, "ES 1");
        Ticks(account.Session, 0, 6000m);
        Assert.False(account.Save("ES", withTime: true)); // samo oglądanie nie tworzy sesji
        Assert.Null(new TradingStore(_path).Active("ES"));

        account.Session.Place(OrderSide.Buy, OrderType.Market, 1);
        Assert.True(account.Save("ES", withTime: false));
        Assert.False(account.Save("ES", withTime: false));
        account.Session.AdvanceClock(T0.AddSeconds(30));
        Assert.False(account.Save("ES", withTime: false));
        Assert.True(account.Save("ES", withTime: true));
        Assert.Equal(T0.AddSeconds(30), Reopen().Session.Time);
        Assert.Equal(2, Count("SELECT COUNT(*) FROM trading_events")); // zlecenie i realizacja

        // Po wczytaniu dopisujemy dalej, bez powtarzania wpisów.
        var restored = Reopen();
        restored.Session.ResumeAt(T0.AddSeconds(30));
        Ticks(restored.Session, 31, 6001m);
        Assert.True(restored.Session.ClosePosition(1).Ok);
        restored.Save("ES", withTime: true);
        Assert.Equal(4, Count("SELECT COUNT(*) FROM trading_events WHERE undone_at IS NULL"));
        Assert.Equal(Dump(restored.Session), Dump(Reopen().Session));
    }

    [Fact]
    public void Sesje_WyborNazwaArchiwum_OsobnoDlaInstrumentu()
    {
        var store = new TradingStore(_path);
        var first = store.Create("ES 1", "ES", "USD", 50_000m);
        var nq = store.Create("NQ 1", "NQ", "USD", 25_000m);
        var second = store.Create("ES 2", "ES", "USD", 10_000.5m);
        Assert.Equal(second.Id, store.Active("ES")!.Id);
        Assert.Equal(nq.Id, store.Active("NQ")!.Id);
        Assert.Equal([second.Id, first.Id], store.List("ES").Select(s => s.Id));
        Assert.Equal(10_000.5m, store.Active("ES")!.InitialCapital);

        store.SetActive(first.Id);
        store.Rename(first.Id, "Odbicia od VAL");
        Assert.Equal("Odbicia od VAL", store.Active("ES")!.Name);
        Assert.Equal(nq.Id, store.Active("NQ")!.Id);

        store.Archive(first.Id);
        Assert.Null(store.Active("ES"));
        store.SetActive(first.Id);
        Assert.False(store.Active("ES")!.IsArchived);
    }

    [Fact]
    public void IstniejacaBazaSymulacji_ZachowujeSlabePoziomy()
    {
        var weak = new WeakLevelStore(_path);
        weak.Save("ES", new WeakLevel(WeakLevelKind.WeakHigh, LevelSide.High, 6010.25m, new DateOnly(2026, 11, 9), new DateTime(2026, 11, 9, 11, 0, 0)));
        var account = TradingAccount.New(new TradingStore(_path), Rules, "ES 1");
        Trade(account.Session);
        account.Save("ES", withTime: true);
        Assert.Equal(6010.25m, Assert.Single(new WeakLevelStore(_path).Read("ES")).Price);
    }

    [Fact]
    public void KoniecDanych_ZamkniecePoOstatniejCenie()
    {
        var s = new TradingSession(Rules);
        Trade(s);
        s.ClosePosition(s.Snapshot().State.Positions[0].Id, 1); // czekające zamknięcie nie blokuje
        Assert.True(s.CloseAtLastPrice().Ok);
        var state = s.Snapshot().State;
        Assert.Empty(state.Positions);
        Assert.Equal(5991.75m, state.Trades[^1].ExitPrice);
        Assert.Equal(OrderRole.Entry, Assert.Single(state.Orders).Role); // oczekujące wejście zostaje
    }

    [Fact]
    public void ZdarzeniaPoChwili()
    {
        var s = new TradingSession(Rules);
        Trade(s);
        Assert.Equal(0, s.EventsAfter(T0.AddSeconds(10)));
        Assert.Equal(s.Journal.Count, s.EventsAfter(T0.AddSeconds(-1)));
        Assert.Equal(s.Journal.Count - 2, s.EventsAfter(T0.AddSeconds(1)));
    }
}
