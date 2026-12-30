using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>
/// Ten sam silnik w symulatorze (<see cref="DatabaseReplayFeed"/>) i w szybkim przebiegu bez okna
/// (<see cref="BarAggregator.Replay"/>) daje identyczne transakcje.
/// </summary>
public sealed class TradingReplayParityTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mp-test-{Guid.NewGuid():N}.db");
    private readonly MarketDataStore _store;

    public TradingReplayParityTests()
    {
        _store = new MarketDataStore(_dbPath);
        var random = new Random(7);
        var price = 6000m;
        var ticks = new List<Tick>();
        for (var i = 0; i < 60 * 40; i++) // 40 minut ticków, potem 40 minut samych świec
        {
            price += random.Next(-3, 4) * 0.25m;
            ticks.Add(new Tick(T0.AddSeconds(i), price, 1));
        }

        _store.InsertTicks("ES", ticks, MarketDataStore.SourceBroker);
        _store.InsertBars("ES", Enumerable.Range(40, 40).Select(m =>
        {
            var open = price;
            price += random.Next(-12, 13) * 0.25m;
            return new Bar(T0.AddMinutes(m), open, Math.Max(open, price) + 2, Math.Min(open, price) - 2, price, 100);
        }), MarketDataStore.SourceBroker);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            File.Delete(file);
        }
    }

    private static TradingSession NewSession()
    {
        var session = new TradingSession(new TradingRules { TickSize = 0.25m, PointValue = 50m, Commission = 2m });

        // Prosty automat: po każdej zamkniętej transakcji nowe wejście, na przemian kupno i sprzedaż.
        session.Filled += _ => Enter(session);
        return session;
    }

    private static void Enter(TradingSession session)
    {
        var state = session.Snapshot().State;
        if (state.Positions.Count == 0 && state.Orders.Count == 0)
        {
            var side = state.Trades.Count % 2 == 0 ? OrderSide.Buy : OrderSide.Sell;
            session.Place(side, OrderType.Market, 2, bracket: new Bracket(ProtectiveLevel.Points(3),
                [new TakeProfitLeg(ProtectiveLevel.Points(3), 1), new TakeProfitLeg(ProtectiveLevel.Points(6), 1)]));
        }
    }

    [Fact]
    public async Task SymulatorISzybkiPrzebieg_TeSameTransakcje()
    {
        var fast = NewSession();
        foreach (var item in BarAggregator.Replay(_store, "ES", T0, T0.AddMinutes(81)))
        {
            Feed(fast, item.Tick, item.Bar);
        }

        var live = NewSession();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var feed = new DatabaseReplayFeed(_store, T0, T0.AddMinutes(81), speed: 3600, TimeZoneInfo.Utc);
        feed.TickReceived += (_, t) => Feed(live, t, null);
        feed.BarReceived += (_, b) => Feed(live, null, b);
        feed.Completed += (_, _) => done.TrySetResult();
        await feed.ConnectAsync(Instrument.ES);
        await feed.StartLiveAsync();
        Assert.Same(done.Task, await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20))));

        Assert.True(fast.Snapshot().State.Trades.Count > 5);
        Assert.Equal(fast.Snapshot().State.Trades, live.Snapshot().State.Trades);
        Assert.Equal(fast.Snapshot().Equity, live.Snapshot().Equity);
    }

    [Fact]
    public async Task PauzaPoZdarzeniu_NieOddajeDalszychDanych_AWznowienieNiczegoNieGubi()
    {
        var times = new List<DateTimeOffset>();
        var halted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var feed = new DatabaseReplayFeed(_store, T0, T0.AddMinutes(30), speed: 3600, TimeZoneInfo.Utc);
        feed.TickReceived += (_, t) =>
        {
            lock (times)
            {
                times.Add(t.Time);
            }

            if (t.Time == T0.AddSeconds(100) && feed.PauseAfterCurrent())
            {
                halted.TrySetResult();
            }
        };
        feed.Completed += (_, _) => done.TrySetResult();
        await feed.ConnectAsync(Instrument.ES);
        await feed.StartLiveAsync();
        await halted.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        lock (times)
        {
            Assert.Equal(T0.AddSeconds(100), times[^1]);
        }

        feed.Resume();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(times.Distinct().Count(), times.Count);
        Assert.Equal(Enumerable.Range(0, times.Count).Select(i => times[0].AddSeconds(i)), times); // bez luk
    }

    private static void Feed(TradingSession session, Tick? tick, Bar? bar)
    {
        if (tick is { } t)
        {
            session.OnTick(t.Time, t.Price);
        }
        else if (bar is { } b)
        {
            session.OnBar(b);
        }

        Enter(session); // pierwsze wejście – gdy jest już cena
    }
}
