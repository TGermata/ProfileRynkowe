using MarketProfile.Core.Trading;

namespace MarketProfile.DataFeed.Storage;

/// <summary>
/// Sesja tradingowa razem z jej zapisem. Nowa sesja trafia do bazy dopiero z pierwszym zdarzeniem – samo oglądanie symulacji
/// niczego nie tworzy.
/// </summary>
public sealed class TradingAccount
{
    private readonly TradingStore _store;
    private IReadOnlyList<TradingEntry> _saved = [];
    private long _savedVersion;
    private DateTimeOffset? _savedTime;

    private TradingAccount(TradingStore store, TradingSession session, StoredTradingSession? stored, string name)
    {
        _store = store;
        Session = session;
        Stored = stored;
        Name = name;
    }

    public TradingSession Session { get; }

    /// <summary>Zapis w bazie; null – sesja jeszcze nie zapisana.</summary>
    public StoredTradingSession? Stored { get; private set; }
    public string Name { get; private set; }

    /// <summary>Nowa sesja na podanych zasadach.</summary>
    public static TradingAccount New(TradingStore store, TradingRules rules, string name) =>
        new(store, new TradingSession(rules), null, name);

    /// <summary>Zapisana sesja: stan i czas z chwili ostatniego zapisu.</summary>
    public static TradingAccount Open(TradingStore store, StoredTradingSession stored, TradingRules rules)
    {
        var journal = store.Load(stored.Id);
        var session = TradingSession.Restore(rules with { InitialCapital = stored.InitialCapital }, journal, stored.Time, stored.MarketTime);
        return new TradingAccount(store, session, stored, stored.Name) { _saved = journal, _savedTime = stored.Time };
    }

    /// <summary>
    /// Zapisuje to, co zmieniło się od ostatniego razu. Sam czas konta – tylko gdy <paramref name="withTime"/>
    /// (nie ma potrzeby zapisywać go co ułamek sekundy).
    /// </summary>
    /// <returns>True, gdy coś zapisano.</returns>
    public bool Save(string symbol, bool withTime)
    {
        var (version, journal, time, marketTime) = Session.Capture(_savedVersion);
        if (Stored is null && journal is null or { Count: 0 })
        {
            return false;
        }

        if (journal is null && (!withTime || time == _savedTime))
        {
            return false;
        }

        if (Stored is null)
        {
            var rules = Session.Rules;
            Stored = _store.Create(Name, symbol, rules.Currency, rules.InitialCapital);
        }

        // Wspólny początek dziennika: wpisy są niezmienne, więc wystarczy porównać je od końca.
        var keep = journal is null ? _saved.Count : Math.Min(_saved.Count, journal.Count);
        while (journal is not null && keep > 0 && !ReferenceEquals(_saved[keep - 1], journal[keep - 1]))
        {
            keep--;
        }

        _store.Save(Stored, keep, journal, time, marketTime);
        _saved = journal ?? _saved;
        _savedVersion = version;
        _savedTime = time;
        return true;
    }

    public void Rename(string name)
    {
        Name = name;
        if (Stored is { } stored)
        {
            _store.Rename(stored.Id, name);
            Stored = stored with { Name = name };
        }
    }
}
