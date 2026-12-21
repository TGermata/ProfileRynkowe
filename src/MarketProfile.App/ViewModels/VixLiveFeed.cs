using MarketProfile.Core;
using MarketProfile.DataFeed.IB;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Osobne połączenie IB z notowaniami VIX na żywo (Client ID główny + 9) – do paska oczekiwanego ruchu VIX/16 na wykresie
/// TPO. Strażnik co 30 s: połączenie zamknięte albo nieudane – łączy ponownie najwyżej co minutę; w sesji kasowej
/// brak notowań przez 5 min – też. Poza sesją brak danych jest normalny.
/// </summary>
public sealed class VixLiveFeed : IAsyncDisposable
{
    /// <summary>Przesunięcie Client ID względem głównego połączenia (wolne: +1…+8 zajęte przez inne połączenia).</summary>
    public const int ClientIdOffset = 9;

    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);

    private readonly IbConnectionSettings _connection;
    private readonly Instrument _vix;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _sync = new();
    private IMarketDataFeed? _feed;
    private volatile bool _lost;
    private long _lastDataUtcTicks;
    private DateTimeOffset _startedAt;
    private Task _supervisor = Task.CompletedTask;

    public VixLiveFeed(IbConnectionSettings mainConnection, Instrument vix)
    {
        _connection = mainConnection with { ClientId = mainConnection.ClientId + ClientIdOffset };
        _vix = vix;
    }

    /// <summary>Nowa wartość VIX – z wątku źródła danych.</summary>
    public event Action<decimal>? VixTick;

    /// <summary>Instrument VIX (indeks CBOE) z listy indeksów analitycznych.</summary>
    public static Instrument? VixInstrument =>
        Instrument.AnalysisIndices.FirstOrDefault(i => i.Instrument.Symbol == "VIX")?.Instrument;

    public async Task StartAsync()
    {
        await ConnectAsync(_cts.Token).ConfigureAwait(false);
        _supervisor = Task.Run(() => SuperviseAsync(_cts.Token));
    }

    private async Task ConnectAsync(CancellationToken token)
    {
        IMarketDataFeed? old;
        lock (_sync)
        {
            old = _feed;
            _feed = null;
            _lost = false;
            _startedAt = DateTimeOffset.UtcNow;
        }

        if (old is not null)
        {
            await DisposeQuietlyAsync(old).ConfigureAwait(false);
        }

        var feed = IbFeeds.Create(_connection);
        try
        {
            await feed.ConnectAsync(_vix, token).ConfigureAwait(false);
            feed.TickReceived += (_, tick) =>
            {
                if (tick.Price > 0)
                {
                    Interlocked.Exchange(ref _lastDataUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
                    VixTick?.Invoke(tick.Price);
                }
            };
            if (feed is IConnectionLossAware aware)
            {
                aware.ConnectionLost += (_, reason) =>
                {
                    _lost = true;
                    AppLog.Warning("VIX/16", $"połączenie VIX zamknięte: {reason}");
                };
            }

            await feed.StartLiveAsync(token).ConfigureAwait(false);
            lock (_sync)
            {
                _feed = feed;
            }
        }
        catch (Exception ex)
        {
            await DisposeQuietlyAsync(feed).ConfigureAwait(false);
            if (ex is OperationCanceledException && token.IsCancellationRequested)
            {
                throw;
            }

            AppLog.Warning("VIX/16", $"połączenie VIX (Client ID {_connection.ClientId}) nie powiodło się: {ex.Message}");
        }
    }

    private async Task SuperviseAsync(CancellationToken token)
    {
        var nextRetry = DateTimeOffset.MinValue;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(CheckEvery, token).ConfigureAwait(false);
                var now = DateTimeOffset.UtcNow;
                if (now < nextRetry || !NeedsReconnect(now))
                {
                    continue;
                }

                nextRetry = now + RetryInterval;
                AppLog.Info("VIX/16", "łączę ponownie notowania VIX");
                await ConnectAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Zatrzymanie połączenia VIX.
        }
    }

    private bool NeedsReconnect(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_lost || _feed is null)
            {
                return true;
            }

            if (!CashSession.Contains(_vix, now))
            {
                return false;
            }

            var lastData = Interlocked.Read(ref _lastDataUtcTicks);
            var since = lastData > _startedAt.UtcTicks ? new DateTimeOffset(lastData, TimeSpan.Zero) : _startedAt;
            return now - since > StaleAfter;
        }
    }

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
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _supervisor.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Strażnik kończy się przy anulowaniu.
        }

        IMarketDataFeed? feed;
        lock (_sync)
        {
            feed = _feed;
            _feed = null;
        }

        if (feed is not null)
        {
            await DisposeQuietlyAsync(feed).ConfigureAwait(false);
        }

        _cts.Dispose();
    }
}
