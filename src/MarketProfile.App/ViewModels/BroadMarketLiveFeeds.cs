using MarketProfile.Core;
using MarketProfile.DataFeed.IB;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Dodatkowe połączenia na żywo z IB dla zakładki „Szeroki rynek” (obok głównego źródła danych wykresu TPO):
///  - rynek szeroki (indeks, np. SPX) – notowania do bieżącej świecy 30 min,
///  - SPY – transakcje z notowaniami bid/ask (rzeczywista strona kupno / sprzedaż) do wskaźnika „Oddech rynku · SPY”,
///  - VOL-NYSE – wolumen spółek NYSE rosnących / spadających do wskaźnika „Oddech rynku · NYSE”,
///  - AD-NYSE i AD-NASD – liczba spółek rosnących / spadających NYSE i NASDAQ.
/// Każde źródło IB (TWS) obsługuje jeden instrument i ma własny Client ID: główny + 3 (indeks), + 4 (SPY), + 5 (VOL-NYSE),
/// + 6 (AD-NYSE), + 7 (AD-NASD).
/// Instrument, który jest już instrumentem głównym, nie dostaje osobnego połączenia – jego ticki przekazuje model widoku.
/// Ticki SPY są zapisywane w bazie (gdy włączone „Zapisuj do bazy”) – po ponownym uruchomieniu wskaźnik liczy od 9:30.
/// Połączenia są pilnowane: w sesji kasowej wskaźnik bez danych przez 5 min (albo z nieudanym / zamkniętym połączeniem)
/// jest łączony od nowa, co 5 min, aż dane przyjdą.
/// </summary>
public sealed class BroadMarketLiveFeeds : IAsyncDisposable
{
    /// <summary>ETF, z którego liczony jest „Oddech rynku” (rzeczywisty agresor z bid/ask).</summary>
    public const string BreathSymbol = "SPY";

    /// <summary>
    /// IB „NYSE Volume Index” – cała NYSE: bid = wolumen spółek rosnących, ask = spadających (od otwarcia,
    /// względem zamknięcia poprzedniej sesji). Drugi „Oddech rynku” (NYSE). Wskaźnik rynku, nie instrument z listy.
    /// </summary>
    public static Instrument NyseVolumeIndex { get; } = new()
    {
        Symbol = "VOL-NYSE",
        Description = "NYSE Volume Index",
        Type = InstrumentType.Index,
        Exchange = "NYSE",
        TickSize = 10m, // min. tick w IB (inny – ostrzeżenie o niezgodnym ticku)
        HasNightSession = false,
    };

    /// <summary>
    /// IB „NYSE Advance/Decline” – liczba spółek NYSE rosnących (bid) i spadających (ask) względem zamknięcia
    /// poprzedniej sesji. Przez TWS API IB może tych pól nie podawać (sprawdzone 23–24.11.2026) – wtedy komunikat.
    /// </summary>
    public static Instrument NyseAdvanceDecline { get; } = AdvanceDeclineIndex("AD-NYSE", "NYSE Advance/Decline", "NYSE");

    /// <summary>IB „NASDAQ Advance/Decline” – jak <see cref="NyseAdvanceDecline"/> (wymaga subskrypcji danych NASDAQ).</summary>
    public static Instrument NasdaqAdvanceDecline { get; } = AdvanceDeclineIndex("AD-NASD", "NASDAQ Advance/Decline", "NASDAQ");

    private static Instrument AdvanceDeclineIndex(string symbol, string description, string exchange) => new()
    {
        Symbol = symbol,
        Description = description,
        Type = InstrumentType.Index,
        Exchange = exchange,
        TickSize = 1m,
        HasNightSession = false,
    };

    /// <summary>
    /// Wskaźnik bez żadnych danych przez tyle czasu w sesji kasowej (albo bez działającego połączenia) – łączymy go od nowa.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);

    /// <summary>Odstęp między kolejnymi próbami ponownego połączenia jednego wskaźnika.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan SuperviseEvery = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Jedno dodatkowe połączenie (instrument + odbiorcy danych) wraz ze stanem strażnika: ostatnie dane, próby ponownego
    /// łączenia. Pola zmieniane z wątków źródeł danych i strażnika – przez Interlocked / blokadę slotu.
    /// </summary>
    private sealed class Slot(IbConnectionSettings connection, Instrument instrument, Action<Tick> onTick,
        Action<decimal?, decimal?>? onBidAsk, Action<string> report)
    {
        public IbConnectionSettings Connection { get; } = connection;
        public Instrument Instrument { get; } = instrument;
        public Action<Tick> OnTick { get; } = onTick;
        public Action<decimal?, decimal?>? OnBidAsk { get; } = onBidAsk;
        public Action<string> Report { get; } = report;
        public readonly Lock Sync = new();
        public IMarketDataFeed? Feed;               // null – połączenie nie działa
        public long LastDataUtcTicks;                // ostatnie dane (tick albo para bid / ask)
        public long StartedUtcTicks;                 // ostatnie (ponowne) połączenie
        public volatile bool Lost;                   // TWS zamknął to połączenie – łączyć od razu
        public int Attempts;                         // kolejne próby bez danych
        public DateTimeOffset NextRetryAt;
        public bool Reconnecting;
    }

    private readonly List<Slot> _slots = [];
    private readonly CancellationTokenSource _supervisorCts = new();
    private Task _supervisor = Task.CompletedTask;
    private Slot? _indexSlot;
    private long _lastIndexTickUtcTicks;

    /// <summary>Czy działa osobne połączenie dla indeksu (false – brak albo błąd połączenia).</summary>
    public bool IndexFeedRunning => _indexSlot?.Feed is not null;

    /// <summary>Notowania indeksu opóźnione (true), na żywo (false), nieznane (null – nic nie przyszło).</summary>
    public bool? IndexDelayed => (_indexSlot?.Feed as IMarketDataKindSource)?.IsDelayedData;

    /// <summary>Czas otrzymania ostatniego notowania indeksu (null – jeszcze żadnego).</summary>
    public DateTimeOffset? LastIndexTickAt => Interlocked.Read(ref _lastIndexTickUtcTicks) is var t and > 0
        ? new DateTimeOffset(t, TimeSpan.Zero)
        : null;
    private MarketDataRecorder? _recorder;

    /// <summary>Tick rynku szerokiego (indeks) – z wątku źródła danych.</summary>
    public event Action<Tick>? IndexTick;

    /// <summary>Tick SPY (ze stroną transakcji z bid/ask) – z wątku źródła danych.</summary>
    public event Action<Tick>? BreathTick;

    /// <summary>Wolumen spółek NYSE rosnących i spadających (VOL-NYSE, bid / ask) – z wątku źródła danych.</summary>
    public event Action<decimal, decimal>? NyseVolume;

    /// <summary>
    /// Liczba spółek rosnących i spadających (symbol AD-NYSE / AD-NASD, bid / ask) – z wątku źródła danych.
    /// </summary>
    public event Action<string, decimal, decimal>? AdvanceDecline;

    /// <summary>
    /// Problem połączenia AD-NYSE / AD-NASD (symbol, komunikat) – pokazywany w kolumnie wskaźnika, nie jako błąd aplikacji
    /// (np. brak subskrypcji NASDAQ zgłaszałby się przy każdym połączeniu). Z wątku źródła danych.
    /// </summary>
    public event Action<string, string>? AdvanceDeclineProblem;

    /// <summary>Komunikat o problemie (np. brak uprawnień, zerwane połączenie) – z wątku źródła danych.</summary>
    public event Action<string>? Problem;

    /// <summary>
    /// Łączy się i uruchamia strumienie. <paramref name="index"/> / <paramref name="breath"/> = null – bez osobnego
    /// połączenia (instrument główny). Błąd jednego połączenia nie przerywa drugiego – trafia do <see cref="Problem"/>.
    /// Potem strażnik (<see cref="SuperviseAsync"/>) łączy ponownie wskaźniki, które w sesji kasowej nie dostają danych.
    /// </summary>
    public async Task StartAsync(IbConnectionSettings mainConnection, Instrument? index, Instrument? breath,
        MarketDataStore? recordTo, CancellationToken token)
    {
        if (index is not null)
        {
            _indexSlot = await StartSlotAsync(mainConnection with { ClientId = mainConnection.ClientId + 3 }, index, tick =>
            {
                Interlocked.Exchange(ref _lastIndexTickUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
                IndexTick?.Invoke(tick);
            }, token).ConfigureAwait(false);
        }

        // NYSE Volume Index – wartości w polach bid / ask (pole „last” jest puste).
        await StartSlotAsync(mainConnection with { ClientId = mainConnection.ClientId + 5 }, NyseVolumeIndex, _ => { }, token,
            (bid, ask) =>
            {
                if (bid is { } up && ask is { } down)
                {
                    NyseVolume?.Invoke(up, down);
                }
            }).ConfigureAwait(false);

        // Liczba spółek rosnących / spadających NYSE i NASDAQ – też w polach bid / ask.
        var clientOffset = 6;
        foreach (var market in new[] { NyseAdvanceDecline, NasdaqAdvanceDecline })
        {
            var symbol = market.Symbol;
            await StartSlotAsync(mainConnection with { ClientId = mainConnection.ClientId + clientOffset++ }, market, _ => { }, token,
                (bid, ask) =>
                {
                    if (bid is { } advancing && ask is { } declining)
                    {
                        AdvanceDecline?.Invoke(symbol, advancing, declining);
                    }
                },
                message => AdvanceDeclineProblem?.Invoke(symbol, message)).ConfigureAwait(false);
        }

        if (breath is not null)
        {
            _recorder = recordTo is null ? null : new MarketDataRecorder(recordTo, breath.Symbol, MarketDataStore.SourceBroker);
            var recorder = _recorder;
            await StartSlotAsync(mainConnection with { ClientId = mainConnection.ClientId + 4 }, breath, tick =>
            {
                recorder?.Record(tick);
                BreathTick?.Invoke(tick);
            }, token).ConfigureAwait(false);
        }

        _supervisor = Task.Run(() => SuperviseAsync(_supervisorCts.Token));
    }

    /// <summary>
    /// Opis ponownego łączenia wskaźnika dla użytkownika, np. „łączę ponownie co 5 min – próba 2, następna 21:25”
    /// (null – połączenie dostaje dane albo jeszcze nie było potrzeby ponawiać).
    /// </summary>
    public string? RetryNote(string symbol)
    {
        Slot? slot;
        lock (_slots)
        {
            slot = _slots.FirstOrDefault(s => s.Instrument.Symbol == symbol);
        }

        if (slot is null)
        {
            return null;
        }

        lock (slot.Sync)
        {
            if (slot.Reconnecting)
            {
                return "łączę ponownie…";
            }

            return slot.Attempts == 0
                ? null
                : $"ponawiam połączenie co {RetryInterval.TotalMinutes:0} min – prób: {slot.Attempts}, następna {slot.NextRetryAt.ToLocalTime():HH:mm}";
        }
    }

    private async Task<Slot> StartSlotAsync(IbConnectionSettings connection, Instrument instrument, Action<Tick> onTick,
        CancellationToken token, Action<decimal?, decimal?>? onBidAsk = null, Action<string>? onProblem = null)
    {
        var report = onProblem ?? (message => Problem?.Invoke($"{instrument.Symbol} (szeroki rynek): {message}"));
        var slot = new Slot(connection, instrument, onTick, onBidAsk, report);
        lock (_slots)
        {
            _slots.Add(slot);
        }

        await ConnectSlotAsync(slot, token).ConfigureAwait(false);
        return slot;
    }

    /// <summary>Łączy połączenie slotu (wcześniejsze – jeśli było – zamyka). Błąd zgłasza odbiorcy problemów slotu.</summary>
    private async Task ConnectSlotAsync(Slot slot, CancellationToken token)
    {
        IMarketDataFeed? old;
        lock (slot.Sync)
        {
            old = slot.Feed;
            slot.Feed = null;
            slot.Lost = false;
            slot.StartedUtcTicks = DateTimeOffset.UtcNow.UtcTicks;
        }

        if (old is not null)
        {
            await DisposeQuietlyAsync(old).ConfigureAwait(false);
        }

        var instrument = slot.Instrument;
        var feed = IbFeeds.Create(slot.Connection);
        try
        {
            await feed.ConnectAsync(instrument, token).ConfigureAwait(false);
            feed.TickReceived += (_, tick) =>
            {
                MarkData(slot);
                slot.OnTick(tick);
            };
            if (slot.OnBidAsk is { } onBidAsk && feed is IBidAskSource quotes)
            {
                quotes.BidAskChanged += (bid, ask) =>
                {
                    if (bid is not null && ask is not null)
                    {
                        MarkData(slot);
                    }

                    onBidAsk(bid, ask);
                };
            }

            feed.StatusChanged += (_, message) =>
            {
                if (IsProblem(message))
                {
                    slot.Report(message);
                }
            };

            if (feed is IConnectionLossAware aware)
            {
                aware.ConnectionLost += (_, reason) =>
                {
                    slot.Lost = true;
                    slot.Report(reason);
                };
            }

            await feed.StartLiveAsync(token).ConfigureAwait(false);
            lock (slot.Sync)
            {
                slot.Feed = feed;
            }
        }
        catch (Exception ex)
        {
            await DisposeQuietlyAsync(feed).ConfigureAwait(false);
            if (ex is OperationCanceledException && token.IsCancellationRequested)
            {
                throw;
            }

            AppLog.Error("Szeroki rynek", $"połączenie {instrument.Symbol} (Client ID {slot.Connection.ClientId}) nie powiodło się", ex);
            slot.Report(ex.Message);
        }
    }

    private static void MarkData(Slot slot)
    {
        Interlocked.Exchange(ref slot.LastDataUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
        if (Volatile.Read(ref slot.Attempts) > 0)
        {
            lock (slot.Sync)
            {
                if (slot.Attempts > 0)
                {
                    AppLog.Info("Szeroki rynek", $"{slot.Instrument.Symbol}: dane płyną po ponownym połączeniu (prób: {slot.Attempts})");
                    slot.Attempts = 0;
                }
            }
        }
    }

    /// <summary>
    /// Strażnik połączeń: co 15 s sprawdza każdy wskaźnik. W sesji kasowej wskaźnik bez danych przez
    /// <see cref="StaleAfter"/> (albo bez działającego połączenia) łączy od nowa, najwyżej co <see cref="RetryInterval"/>.
    /// Połączenie zamknięte przez TWS – od razu. Poza sesją brak danych jest normalny – nic nie robimy.
    /// </summary>
    private async Task SuperviseAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(SuperviseEvery, token).ConfigureAwait(false);
                Slot[] slots;
                lock (_slots)
                {
                    slots = [.. _slots];
                }

                foreach (var slot in slots)
                {
                    token.ThrowIfCancellationRequested();
                    if (!ShouldReconnect(slot, DateTimeOffset.UtcNow, out var why))
                    {
                        continue;
                    }

                    int attempt;
                    lock (slot.Sync)
                    {
                        attempt = ++slot.Attempts;
                        slot.Reconnecting = true;
                    }

                    AppLog.Warning("Szeroki rynek", $"{slot.Instrument.Symbol}: {why} – łączę ponownie (próba {attempt})");
                    try
                    {
                        await ConnectSlotAsync(slot, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (slot.Sync)
                        {
                            slot.Reconnecting = false;
                            slot.NextRetryAt = DateTimeOffset.UtcNow + RetryInterval;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Zatrzymanie połączeń szerokiego rynku.
        }
    }

    private static bool ShouldReconnect(Slot slot, DateTimeOffset now, out string why)
    {
        lock (slot.Sync)
        {
            why = string.Empty;
            if (slot.Lost)
            {
                why = "TWS zamknął połączenie";
                return true;
            }

            if (!CashSession.Contains(slot.Instrument, now) || now < slot.NextRetryAt)
            {
                return false;
            }

            var started = new DateTimeOffset(slot.StartedUtcTicks, TimeSpan.Zero);
            if (slot.Feed is null)
            {
                why = "połączenie nie działa";
                return now - started > TimeSpan.FromSeconds(30);
            }

            var lastData = Interlocked.Read(ref slot.LastDataUtcTicks);
            var since = lastData > started.UtcTicks ? new DateTimeOffset(lastData, TimeSpan.Zero) : started;
            if (now - since <= StaleAfter)
            {
                return false;
            }

            why = lastData > 0
                ? $"brak danych od {since.ToLocalTime():HH:mm}"
                : $"brak danych od połączenia ({since.ToLocalTime():HH:mm})";
            return true;
        }
    }

    /// <summary>Komunikaty źródła, które są problemem (a nie rutynowym stanem połączenia).</summary>
    private static bool IsProblem(string message) =>
        !message.Contains("UWAGA – tick", StringComparison.Ordinal) && // inny tick niż w definicji – bez znaczenia dla tych połączeń
        (message.Contains("błąd", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("brak subskrypcji", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("UWAGA", StringComparison.Ordinal) ||
        message.Contains("zamknięte", StringComparison.OrdinalIgnoreCase));

    private static async Task DisposeQuietlyAsync(IMarketDataFeed feed)
    {
        try
        {
            await feed.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Rozłączanie dodatkowego połączenia – błąd bez znaczenia.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _supervisorCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _supervisor.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Strażnik kończy się przy anulowaniu.
        }

        Slot[] slots;
        lock (_slots)
        {
            slots = [.. _slots];
            _slots.Clear();
        }

        _indexSlot = null;

        foreach (var slot in slots)
        {
            IMarketDataFeed? feed;
            lock (slot.Sync)
            {
                feed = slot.Feed;
                slot.Feed = null;
            }

            if (feed is not null)
            {
                await DisposeQuietlyAsync(feed).ConfigureAwait(false);
            }
        }

        if (_recorder is { } recorder)
        {
            _recorder = null;
            await recorder.DisposeAsync().ConfigureAwait(false);
        }

        _supervisorCts.Dispose();
    }
}
