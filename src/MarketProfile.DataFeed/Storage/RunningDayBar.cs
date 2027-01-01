using MarketProfile.Core;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Trwająca świeca dzienna w symulacji: z minut i ticków zapisanych do tej chwili, a dla instrumentu bez nich (np. indeks SPX) – z zamkniętych
/// świec 30 min. Zamknięte minuty są sumowane raz, więc przy płynącym czasie czytany jest tylko nowy odcinek. Bezpieczny wielowątkowo.
/// </summary>
public sealed class RunningDayBar(MarketDataStore store)
{
    private readonly Lock _lock = new();
    private (string Symbol, DateTimeOffset From) _key;
    private DateTimeOffset _upTo;
    private Bar? _closed;

    /// <returns>Null – w tym dniu nie ma jeszcze danych.</returns>
    public Bar? Read(Instrument instrument, DateOnly date, bool cashOnly, DateTimeOffset now)
    {
        var symbol = instrument.Symbol;
        var from = SimulatedBars.DayStart(instrument, date, cashOnly);
        if (now <= from)
        {
            return null;
        }

        lock (_lock)
        {
            var minute = BarAggregator.FloorToMinute(now);
            if (_key != (symbol, from) || minute < _upTo)
            {
                _key = (symbol, from);
                _upTo = from;
                _closed = null;
            }

            var source = store.SimulationSource(symbol);
            if (minute > _upTo)
            {
                foreach (var bar in BarAggregator.LoadMinuteBars(store, symbol, _upTo, minute, source))
                {
                    _closed = SimulatedBars.Join(_closed, bar);
                }

                _upTo = minute;
            }

            // Trwająca minuta – tylko z ticków; świeca z bazy zna już jej koniec.
            var result = _closed;
            foreach (var tick in store.ReadTicks(symbol, minute, now, source))
            {
                result = SimulatedBars.Join(result, new Bar(minute, tick.Price, tick.Price, tick.Price, tick.Price, tick.Volume));
            }

            if (result is null)
            {
                foreach (var bar in SimulatedBars.ClosedHalfHours(store.ReadOhlcBars(symbol, BarInterval.Minutes30, from, now), now))
                {
                    result = SimulatedBars.Join(result, bar);
                }
            }

            return result is { } day ? day with { Time = SimulatedBars.Midnight(date) } : null;
        }
    }
}
