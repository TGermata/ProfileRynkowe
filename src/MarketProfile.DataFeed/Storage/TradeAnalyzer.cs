using MarketProfile.Core;
using MarketProfile.Core.Trading;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Kontekst TPO wejścia i MAE / MFE transakcji, liczone z bazy tymi samymi danymi co symulator. Dane do kontekstu urywają się na chwili
/// wejścia, więc wynik nie zna przyszłości – także gdy transakcja jest analizowana dużo później.
/// Obiekt pamięta historię ostatniej sesji: transakcje najlepiej podawać po kolei. Nie jest bezpieczny wielowątkowo.
/// </summary>
public sealed class TradeAnalyzer(MarketDataStore store, string symbol, ProfileSettings settings)
{
    /// <summary>Historia przed sesją – wystarcza na poprzednią sesję dzienną także po długim weekendzie.</summary>
    private static readonly TimeSpan History = TimeSpan.FromDays(6);

    private readonly string? _source = store.SimulationSource(symbol);
    private (DateTimeOffset Start, IReadOnlyList<ProfileSnapshot> Profiles)? _history;

    /// <returns>Null – w bazie nie ma już danych z czasu transakcji.</returns>
    public (TradeContext? Context, TradeExcursion Excursion)? Analyze(ClosedTrade trade)
    {
        // Świeca jest oddawana w chwili zamknięcia minuty, a zaczyna się minutę wcześniej.
        var from = BarAggregator.FloorToMinute(trade.OpenedAt.AddMinutes(-1));
        var ranges = new List<(decimal Low, decimal High, bool IsBar)>();
        var enteredOnBar = false;
        var hasData = false;
        foreach (var item in BarAggregator.Replay(store, symbol, from, BarAggregator.FloorToMinute(trade.ClosedAt).AddMinutes(1), _source))
        {
            hasData = true;
            if (item.Time < trade.OpenedAt)
            {
                continue;
            }

            if (item.Time > trade.ClosedAt)
            {
                break;
            }

            if (item.Tick is { } tick)
            {
                ranges.Add((tick.Price, tick.Price, false));
            }
            else if (item.Bar is { } bar)
            {
                enteredOnBar |= item.Time == trade.OpenedAt;

                // Świeca wyjścia: nie wiadomo, które jej ceny były jeszcze przed wyjściem – pewne są tylko otwarcie i cena wyjścia.
                ranges.Add(item.Time == trade.ClosedAt ? (bar.Open, bar.Open, true) : (bar.Low, bar.High, true));
            }
        }

        // Bez cen pomiędzy, ale z danymi obok: wejście i wyjście w tej samej minucie bez ticków.
        if (!hasData)
        {
            return null;
        }

        ranges.Add((trade.ExitPrice, trade.ExitPrice, false));
        return (ContextAt(trade.OpenedAt, trade.EntryPrice, enteredOnBar), TradeExcursion.Of(trade.Direction, trade.EntryPrice, ranges));
    }

    /// <param name="enteredOnBar">Wejście w minucie bez ticków: znane są tylko dane sprzed tej minuty.</param>
    private TradeContext? ContextAt(DateTimeOffset time, decimal price, bool enteredOnBar)
    {
        var moment = enteredOnBar ? time.AddMinutes(-1) : time;
        if (SessionBoundaries.CurrentSessionStart(settings, moment) is not { } start)
        {
            return null;
        }

        var builder = new ProfileBuilder(settings);
        foreach (var item in BarAggregator.Replay(store, symbol, start, BarAggregator.FloorToMinute(moment).AddMinutes(1), _source))
        {
            if (item.Time > moment)
            {
                break;
            }

            if (item.Tick is { } tick)
            {
                builder.ProcessTick(tick);
            }
            else if (item.Bar is { } bar)
            {
                builder.ProcessBar(bar);
            }
        }

        var local = TimeZoneInfo.ConvertTime(moment, settings.TimeZone).DateTime;
        return TradeContext.Create(settings, [.. Earlier(start), .. builder.Profiles.Select(p => p.GetSnapshot())], price, local);
    }

    private IReadOnlyList<ProfileSnapshot> Earlier(DateTimeOffset sessionStart)
    {
        if (_history is { } known && known.Start == sessionStart)
        {
            return known.Profiles;
        }

        var builder = new ProfileBuilder(settings);
        foreach (var bar in BarAggregator.LoadMinuteBars(store, symbol, sessionStart - History, sessionStart, _source))
        {
            builder.ProcessBar(bar);
        }

        IReadOnlyList<ProfileSnapshot> profiles = [.. builder.Profiles.Select(p => p.GetSnapshot())];
        _history = (sessionStart, profiles);
        return profiles;
    }
}
