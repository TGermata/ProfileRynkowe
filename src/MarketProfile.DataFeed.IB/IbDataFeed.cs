using System.Collections.Concurrent;
using System.Globalization;
using IBApi;
using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;
using Bar = MarketProfile.Core.Bar;

namespace MarketProfile.DataFeed.IB;

/// <summary>
/// Źródło danych z Interactive Brokers (przez TWS lub IB Gateway).
///
///  1. <see cref="ConnectAsync"/> – połączenie z TWS i wyszukanie kontraktu futures (ES/NQ, najbliższy miesiąc
///     albo miesiąc z ustawień).
///  2. <see cref="GetHistoryAsync"/> – świece 1-minutowe z przeszłości. Bez subskrypcji danych IB zwykle odmawia –
///     wtedy zwracamy pustą historię (profile budują się od bieżącej chwili), zamiast przerywać start.
///  3. <see cref="StartLiveAsync"/> – strumień transakcji:
///     - dane na żywo: tick-by-tick (każda transakcja osobno),
///     - dane opóźnione: zwykły strumień notowań (cena ostatniej transakcji + wielkość + czas).
///
/// Klasa korzysta z typów biblioteki TWS API – przed jej użyciem trzeba wywołać <see cref="IbApiLoader.Use"/>.
/// Aplikacja niczego nie kupuje ani nie sprzedaje – używane są wyłącznie zapytania o dane.
/// </summary>
public sealed class IbDataFeed : IMarketDataFeed, IConnectionLossAware, IBidAskSource, IMarketDataKindSource, IGapBarsSource,
    IContinuousFutureSource
{
    // Identyfikatory zapytań.
    private const int ContractRequestId = 1;
    private const int FirstLiveRequestId = 100;   // kolejne subskrypcje strumienia: 101, 102, ...

    // Jednorazowe zapytania (historia, świece D/W/M, ticki) – każde z nowym numerem z tego zakresu. Spóźniona odpowiedź
    // albo błąd po przekroczeniu czasu (np. 366) dotyczy starego numeru i nie trafia do następnego zapytania.
    private const int FirstOneShotRequestId = 500_000;
    private int _nextOneShotRequestId = FirstOneShotRequestId;
    private volatile int _historyRequestId = -1;
    private volatile int _ohlcRequestId = -1;
    private volatile int _ticksRequestId = -1;
    private const int BidAskRequestOffset = 1_000_000;   // notowania bid/ask tick-by-tick: numer strumienia + przesunięcie
    private const int FieldBid = 1, FieldAsk = 2, FieldDelayedBid = 66, FieldDelayedAsk = 67;

    // Numery pól notowań (TickType) używane przy danych opóźnionych i zwykłym strumieniu notowań.
    private const int FieldLast = 4, FieldLastSize = 5, FieldLastTimestamp = 45;
    private const int FieldDelayedLast = 68, FieldDelayedLastSize = 71, FieldDelayedLastTimestamp = 88;
    private const int FieldVolume = 8, FieldDelayedVolume = 74;   // narastający wolumen sesji

    /// <summary>Przyrosty narastającego wolumenu sesji – właściwe źródło wolumenu w zwykłym strumieniu notowań.</summary>
    private readonly CumulativeVolumeTracker _cumulativeVolume = new();

    /// <summary>Kody komunikatów informacyjnych TWS (nie są błędami), np. „połączenie z farmą danych OK”.</summary>
    private static readonly HashSet<int> InfoCodes = [2100, 2103, 2104, 2105, 2106, 2107, 2108, 2119, 2150, 2157, 2158, 10167];

    /// <summary>Kody braku uprawnień do danych (brak subskrypcji).</summary>
    private static readonly HashSet<int> NoSubscriptionCodes = [354, 10089, 10090, 10168, 10186, 10197];

    private readonly IbConnectionSettings _settings;
    private readonly Wrapper _wrapper;
    private readonly EReaderMonitorSignal _signal = new();
    private readonly EClientSocket _client;
    private Thread? _readerThread;
    private Instrument? _instrument;
    private Contract? _contract;          // kontrakt zwrócony przez TWS (nazwa, data wygaśnięcia)
    private ContractDetails? _details;    // szczegóły kontraktu (tick, strefa czasowa, godziny handlu)
    private Contract? _requestContract;   // ten sam kontrakt wskazany przez ConId – używany w zapytaniach o dane

    // Futures bez podanego miesiąca – kontrakt ciągły z rolowaniem: harmonogram kontraktów (także wygasłych)
    // i ich ConId; historia z danego czasu pochodzi z kontraktu aktywnego w tym czasie (ceny bez korekty).
    private IReadOnlyList<FuturesPeriod> _schedule = [];
    private readonly Dictionary<string, Contract> _periodContracts = new(StringComparer.Ordinal);
    private bool _liveStarted;
    private volatile bool _disconnecting;   // rozłączamy się sami – zamknięcie połączenia nie jest awarią

    // Oczekiwanie na odpowiedzi TWS.
    private TaskCompletionSource<int> _connected = NewTcs<int>();
    private TaskCompletionSource<bool> _contractsDone = NewTcs<bool>();
    private TaskCompletionSource<bool> _historyDone = NewTcs<bool>();
    private readonly ConcurrentQueue<ContractDetails> _contracts = new();
    private readonly ConcurrentQueue<Bar> _historyBars = new();
    private string? _historyError;

    // Sprawdzanie historii ticków (reqHistoricalTicks).
    private TaskCompletionSource<bool> _ticksDone = NewTcs<bool>();
    private readonly ConcurrentQueue<Tick> _historicalTicks = new();   // transakcje z bieżącego zapytania reqHistoricalTicks
    private string? _ticksError;
    private bool _ticksPacing;   // IB odrzucił zapytanie z powodu limitu zapytań (pacing violation)

    // Świece dzienne / tygodniowe / miesięczne (reqHistoricalData z barSize 1 day / 1 week / 1 month).
    private TaskCompletionSource<bool> _ohlcDone = NewTcs<bool>();
    private readonly ConcurrentQueue<Bar> _ohlcBars = new();
    private string? _ohlcError;
    private bool _ohlcPacing;

    // Ostatnie notowania bid/ask – do ustalenia strony transakcji (kupno / sprzedaż). Wszystkie wywołania zwrotne TWS
    // przychodzą z jednego wątku czytnika, więc pola nie wymagają blokady.
    private decimal? _bid;
    private decimal? _ask;
    private bool _bidAskUnavailable;

    // Składanie transakcji ze strumienia notowań (dane opóźnione).
    private decimal? _lastPrice;
    private DateTimeOffset? _lastTradeTime;
    private (decimal Price, long Volume)? _pendingTrade;   // transakcja czekająca na swój znacznik czasu

    // Strażnik strumienia danych.
    private int _liveRequestId = FirstLiveRequestId;
    private CancellationTokenSource? _watchdogCts;
    private volatile bool _hasData;
    private DateTimeOffset _subscribedAt;
    private DateTimeOffset _lastDataAt;
    private int _silentResubscribes;   // kolejne ponowienia bez danych (np. rynek zamknięty) – coraz rzadsze

    // Uzupełnianie luk po krótkiej przerwie w danych (TWS stracił kontakt z serwerami IB / farmą notowań, ponowna
    // subskrypcja strażnika): IB nie przysyła ponownie transakcji z przerwy – pobieramy je z historii ticków.
    private DateTimeOffset? _lastLiveTradeAt;   // czas ostatniej transakcji na żywo (tick-by-tick, wątek czytnika)
    private decimal _lastLiveTradePrice;

    // Ostatnia sekunda, do której dane są kompletne (transakcje na żywo albo uzupełnione z historii) – od niej liczy się
    // luka. Chronione blokadą _gapFillLock (czytane z wątku czytnika i strażnika).
    private DateTimeOffset? _coveredUntil;
    private readonly SemaphoreSlim _ticksGate = new(1, 1);   // jedno zapytanie reqHistoricalTicks naraz
    private readonly Lock _gapFillLock = new();
    private Task _gapFill = Task.CompletedTask;              // kolejne luki uzupełniane po kolei

    /// <summary>
    /// Przerwa między kolejnymi transakcjami na żywo, od której sprawdzamy w historii IB, czy w tym czasie nie było
    /// transakcji (przerwa w danych). Gdy rynek był po prostu spokojny – historia nic nie zwraca.
    /// </summary>
    public static readonly TimeSpan GapFillThreshold = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Najwięcej stron (po ok. 1000 transakcji) pobieranych przy uzupełnianiu jednej luki – przy obrotach ES w sesji
    /// kasowej to ok. pół godziny. Resztę dłuższej luki uzupełniają świece 1-min (<see cref="GapBarsReceived"/>).
    /// </summary>
    private const int MaxGapFillPages = 60;

    /// <summary>Najwięcej stron ticków dla końcówki luki (minuta, w której wróciły dane na żywo).</summary>
    private const int MaxGapTailPages = 5;

    // Sprawdzanie dostępu do danych, gdy notowania na żywo nie płyną (sonda: jedna strona historii ticków).
    /// <summary>Co ile sprawdzamy dostęp do danych, gdy go nie ma.</summary>
    public static readonly TimeSpan DataAccessProbeInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    private long _noAccessSinceTicks;            // od kiedy brak dostępu do danych (UTC ticks; 0 – dostęp jest)
    private DateTimeOffset _nextProbeAt;         // najbliższe sprawdzenie w trybie „brak dostępu”
    private volatile bool _probeNow;             // TWS zgłosił powrót łączności / farmy danych – sprawdzić od razu
    private volatile bool _ibLinkDown;           // TWS zgłosił 1100 (brak łączności z IBKR), jeszcze bez 1101/1102

    // Jedno zapytanie o świece 1-min naraz (historia przy starcie, doczytywanie starszej, uzupełnianie luki).
    private readonly SemaphoreSlim _historyGate = new(1, 1);

    public IbDataFeed(IbConnectionSettings settings)
    {
        _settings = settings;
        _wrapper = new Wrapper(this);
        _client = new EClientSocket(_wrapper, _signal);
    }

    public string Name => "Interactive Brokers";

    /// <summary>Wybrany kontrakt, np. „ESZ6” (po połączeniu).</summary>
    public string? ContractName => _contract?.LocalSymbol;

    /// <summary>Data wygaśnięcia wybranego kontraktu (RRRRMMDD).</summary>
    public string? ContractExpiry => _contract?.LastTradeDateOrContractMonth;

    /// <inheritdoc />
    public IReadOnlyList<FuturesPeriod> ContractSchedule => _schedule;

    /// <inheritdoc />
    public FuturesPeriod? CurrentPeriod => _schedule.FirstOrDefault(p => p.Contract.LocalSymbol == _contract?.LocalSymbol);

    public event EventHandler<Tick>? TickReceived;

    /// <inheritdoc />
    public event EventHandler<IReadOnlyList<Bar>>? GapBarsReceived;

    /// <summary>
    /// Ostrzeżenie o niezgodności ticka instrumentu w ustawieniach z tickiem kontraktu w IB (null = zgodne).
    /// Ustawiane w <see cref="ConnectAsync"/>.
    /// </summary>
    public string? TickSizeWarning { get; private set; }
    public event EventHandler<string>? StatusChanged;

    /// <summary>Zdarzenie przy każdym otrzymanym notowaniu (także bid/ask) – używane przez test połączenia.</summary>
    public event EventHandler<decimal>? QuoteReceived;

    /// <summary>TWS / IB Gateway zamknął połączenie (np. nocny restart) – wywoływane z wątku czytnika.</summary>
    public event EventHandler<string>? ConnectionLost;

    /// <summary>Nowe notowanie bid / ask (zwykły strumień notowań) – wywoływane z wątku czytnika.</summary>
    public event Action<decimal?, decimal?>? BidAskChanged;

    /// <summary>
    /// Rodzaj otrzymywanych notowań wg pól TWS: pola opóźnione (66–76) – true, zwykłe / tick-by-tick – false,
    /// null – jeszcze nic nie przyszło.
    /// </summary>
    public bool? IsDelayedData { get; private set; }

    // =====================================================================
    // Połączenie i kontrakt
    // =====================================================================

    public async Task ConnectAsync(Instrument instrument, CancellationToken cancellationToken = default)
    {
        _instrument = instrument;
        Status($"IB: łączenie z {_settings.Host}:{_settings.Port} (Client ID {_settings.ClientId})...");

        // 1. Połączenie gniazdem z TWS i wątek odczytu wiadomości. eConnect łączy się synchronicznie (przy niedostępnym
        //    adresie nawet ~20 s) – w tle, żeby nie zamrażać okna.
        await Task.Run(() => _client.eConnect(_settings.Host, _settings.Port, _settings.ClientId), cancellationToken).ConfigureAwait(false);
        if (!_client.IsConnected())
        {
            throw new InvalidOperationException(
                $"Brak połączenia z TWS na {_settings.Host}:{_settings.Port}. Sprawdź, czy TWS/IB Gateway jest uruchomiony " +
                "i czy API jest włączone (Configure → API → Settings → Enable ActiveX and Socket Clients).");
        }

        var reader = new EReader(_client, _signal);
        reader.Start();
        _readerThread = new Thread(() =>
        {
            // Biblioteka TWS API odczytuje liczby (np. "0.25") według ustawień regionalnych wątku.
            // Przy polskich ustawieniach (przecinek dziesiętny) kończy się to błędem – dlatego ten wątek
            // używa ustawień niezależnych od języka (kropka dziesiętna). Reszta aplikacji nie jest zmieniana.
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

            // Pętla odbioru: czekamy na sygnał o nowych wiadomościach i przekazujemy je do Wrapper.
            while (_client.IsConnected())
            {
                _signal.waitForSignal();
                try
                {
                    reader.processMsgs();
                }
                catch (Exception ex)
                {
                    // Błąd w bibliotece IB nie może zamknąć aplikacji – zgłaszamy go i pracujemy dalej.
                    Status($"IB błąd odczytu wiadomości: {ex.Message}");
                }
            }
        })
        { IsBackground = true, Name = "IB reader" };
        _readerThread.Start();

        // 2. TWS potwierdza gotowość wiadomością nextValidId.
        await WaitAsync(_connected.Task, TimeSpan.FromSeconds(10), "TWS nie potwierdził połączenia", cancellationToken);

        // 3. Wyszukanie kontraktu (futures / akcja / indeks).
        _contracts.Clear();
        _client.reqContractDetails(ContractRequestId, BuildQuery(instrument));
        await WaitAsync(_contractsDone.Task, TimeSpan.FromSeconds(15), "TWS nie zwrócił kontraktu", cancellationToken);

        var details = ChooseContract(instrument, _contracts.ToList())
            ?? throw new InvalidOperationException(
                $"Nie znaleziono w IB instrumentu {instrument.Symbol} ({instrument.BrokerSymbol}, {instrument.Exchange}). " +
                "Sprawdź dane instrumentu w Ustawieniach → Instrumenty (przycisk „Sprawdź w IB”).");
        _contract = details.Contract;
        _details = details;

        // Do zapytań o dane używamy kontraktu wskazanego tylko identyfikatorem (ConId) i giełdą.
        // Sprawdzone w praktyce: z pełnym obiektem kontraktu zwróconym przez TWS (wersja API 10.45)
        // strumień notowań nie przychodzi wcale, a z ConId + giełda – działa poprawnie.
        _requestContract = new Contract { ConId = _contract.ConId, Exchange = _contract.Exchange };
        BuildSchedule(instrument, _contracts.ToList());

        var expiry = instrument.Type == InstrumentType.Future ? $" (wygasa {_contract.LastTradeDateOrContractMonth}{RollText(instrument)})" : string.Empty;
        Status($"IB: połączono, kontrakt {ContractName}{expiry}, dane {_settings.DataTypeName}");

        // Kontrola wielkości ticka – inna niż w definicji instrumentu oznacza źle zaokrąglane ceny i wiersze TPO.
        TickSizeWarning = null;
        if (details.MinTick > 0 && ToDecimal(details.MinTick) != instrument.TickSize)
        {
            TickSizeWarning = $"tick {instrument.Symbol} w IB to {ToDecimal(details.MinTick).ToString(CultureInfo.InvariantCulture)}, " +
                              $"a w ustawieniach {instrument.TickSize.ToString(CultureInfo.InvariantCulture)} – wiersze TPO są źle wyliczane. " +
                              "Popraw w Ustawieniach → Instrumenty (dane w bazie zapisywane są bez zmian, tak jak od brokera).";
            Status($"IB: UWAGA – {TickSizeWarning}");
        }
    }

    /// <summary>
    /// Zapytanie o kontrakt zależne od rodzaju instrumentu:
    ///  - futures: symbol, giełda, waluta, klasa kontraktu i (opcjonalnie) miesiąc,
    ///  - akcja/ETF: symbol, giełda (zwykle SMART) i giełda główna,
    ///  - indeks: symbol i giełda indeksu.
    /// </summary>
    private static Contract BuildQuery(Instrument instrument)
    {
        var contract = new Contract
        {
            Symbol = instrument.BrokerSymbol,
            Exchange = instrument.Exchange,
            Currency = instrument.Currency,
        };

        switch (instrument.Type)
        {
            case InstrumentType.Stock:
                contract.SecType = "STK";
                if (!string.IsNullOrWhiteSpace(instrument.PrimaryExchange))
                {
                    contract.PrimaryExch = instrument.PrimaryExchange;
                }

                break;

            case InstrumentType.Index:
                contract.SecType = "IND";
                break;

            default:
                contract.SecType = "FUT";
                if (!string.IsNullOrWhiteSpace(instrument.TradingClass))
                {
                    contract.TradingClass = instrument.TradingClass;
                }

                if (!string.IsNullOrWhiteSpace(instrument.ContractMonth))
                {
                    contract.LastTradeDateOrContractMonth = instrument.ContractMonth.Trim();
                }
                else
                {
                    contract.IncludeExpired = true; // kontrakt ciągły – wygasłe kontrakty do historii sprzed rolowania
                }

                break;
        }

        return contract;
    }

    /// <summary>
    /// Wybór kontraktu z odpowiedzi TWS: dla futures bez miesiąca – kontrakt bieżący według rolowania
    /// (<see cref="FuturesRoll.Choose"/>: ES przechodzi na następny kontrakt 8 dni przed wygaśnięciem); z podanym miesiącem –
    /// niewygasły z tego miesiąca; dla akcji i indeksów – pierwszy znaleziony.
    /// </summary>
    private static ContractDetails? ChooseContract(Instrument instrument, IReadOnlyList<ContractDetails> details)
    {
        if (instrument.Type != InstrumentType.Future)
        {
            return details.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(instrument.ContractMonth))
        {
            var chosen = FuturesRoll.Choose(Futures(details), DateTimeOffset.UtcNow, instrument.RollDays);
            return chosen is null ? null : details.FirstOrDefault(d => d.Contract.LocalSymbol == chosen.LocalSymbol);
        }

        var today = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return details
            .Where(d => string.CompareOrdinal(d.Contract.LastTradeDateOrContractMonth ?? string.Empty, today) >= 0)
            .OrderBy(d => d.Contract.LastTradeDateOrContractMonth, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static IEnumerable<FuturesContract> Futures(IEnumerable<ContractDetails> details) => details
        .Select(d => (d.Contract.LocalSymbol, Expiry: FuturesRoll.ParseExpiry(d.Contract.LastTradeDateOrContractMonth)))
        .Where(c => c.Expiry is not null && !string.IsNullOrEmpty(c.LocalSymbol))
        .Select(c => new FuturesContract(c.LocalSymbol, c.Expiry!.Value));

    /// <summary>Harmonogram kontraktów (kontrakt ciągły) – pusty dla akcji, indeksów i futures z podanym miesiącem.</summary>
    private void BuildSchedule(Instrument instrument, IReadOnlyList<ContractDetails> details)
    {
        _periodContracts.Clear();
        _schedule = [];
        if (instrument.Type != InstrumentType.Future || !string.IsNullOrWhiteSpace(instrument.ContractMonth))
        {
            return;
        }

        foreach (var d in details.Where(d => !string.IsNullOrEmpty(d.Contract.LocalSymbol)))
        {
            // Kontrakt wygasły – zapytania o historię tylko z IncludeExpired.
            _periodContracts[d.Contract.LocalSymbol] = new Contract { ConId = d.Contract.ConId, Exchange = d.Contract.Exchange, IncludeExpired = true };
        }

        // Kontrakty po bieżącym (dalsze miesiące) nie są potrzebne – harmonogram kończy się na bieżącym (bez końca).
        var current = FuturesRoll.ParseExpiry(_contract?.LastTradeDateOrContractMonth);
        _schedule = FuturesRoll.Schedule(Futures(details).Where(c => current is null || c.Expiry <= current), instrument.RollDays);
        if (_contract?.LocalSymbol is { } local)
        {
            _periodContracts[local] = _requestContract!; // bieżący – jak dotąd (ConId + giełda)
        }
    }

    private string RollText(Instrument instrument) =>
        CurrentPeriod is { } p && instrument.RollDays > 0
            ? $", rolowanie {FuturesRoll.RollDate(p.Contract.Expiry, instrument.RollDays):dd.MM.yyyy}"
            : string.Empty;

    /// <summary>Kontrakt aktywny w chwili <paramref name="time"/> (kontrakt ciągły) – albo wybrany kontrakt.</summary>
    private Contract ContractAt(DateTimeOffset time)
    {
        var contract = _requestContract ?? throw new InvalidOperationException("Najpierw wywołaj ConnectAsync.");
        return FuturesRoll.PeriodAt(_schedule, time) is { } period &&
               _periodContracts.TryGetValue(period.Contract.LocalSymbol, out var periodContract)
            ? periodContract
            : contract;
    }

    // =====================================================================
    // Historia
    // =====================================================================

    /// <summary>Najdłuższy okres świec 1-minutowych w jednym zapytaniu (sprawdzone: 10 dni działa, miesiąc – nie).</summary>
    private const int MaxDaysPerHistoryRequest = 10;

    public Task<IReadOnlyList<Bar>> GetHistoryAsync(TimeSpan lookback, CancellationToken cancellationToken = default) =>
        LoadHistoryAsync(end: null, Math.Max(1, (int)Math.Ceiling(lookback.TotalDays)), cancellationToken);

    /// <summary>Starsza historia (doczytywana przy przesuwaniu wykresu w lewo) – partiami po 10 dni, kończąc na <paramref name="to"/>.</summary>
    public async Task<IReadOnlyList<Bar>> GetHistoryRangeAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var days = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays));
        var bars = await LoadHistoryAsync(to, days, cancellationToken).ConfigureAwait(false);
        return bars.Where(b => b.Time >= from && b.Time < to).ToList();
    }

    /// <summary>
    /// Pobiera <paramref name="totalDays"/> dni świec 1-minutowych kończących się w <paramref name="end"/> (null = teraz).
    /// </summary>
    private async Task<IReadOnlyList<Bar>> LoadHistoryAsync(DateTimeOffset? end, int totalDays, CancellationToken cancellationToken)
    {
        _ = _requestContract ?? throw new InvalidOperationException("Najpierw wywołaj ConnectAsync.");
        var collected = new SortedDictionary<DateTimeOffset, Bar>();
        var endTime = end ?? DateTimeOffset.UtcNow;

        // Dłuższą historię pobieramy partiami po maks. 10 dni, cofając się w czasie:
        // pierwsza partia kończy się w "end" (lub teraz), każda kolejna – na początku poprzedniej.
        var remaining = totalDays;
        var endText = end is { } e ? e.UtcDateTime.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture) : string.Empty;
        var part = 0;
        string? lastError = null;

        while (remaining > 0)
        {
            var days = Math.Min(remaining, MaxDaysPerHistoryRequest);
            part++;

            // Kontrakt ciągły: partia z kontraktu aktywnego w jej czasie i nie dalej niż do początku jego okresu
            // (wcześniejsze minuty – z poprzedniego kontraktu, w kolejnej partii; ceny bez korekty).
            var period = FuturesRoll.PeriodAt(_schedule, endTime.AddTicks(-1));
            var contract = ContractAt(endTime.AddTicks(-1));
            DateTimeOffset? boundary = period?.From is { } from && endTime - TimeSpan.FromDays(days) < from ? from : null;
            if (boundary is { } b)
            {
                days = Math.Max(1, (int)Math.Ceiling((endTime - b).TotalDays));
            }

            var contractText = period is null ? string.Empty : $", {period.Contract.LocalSymbol}";
            Status($"IB: pobieranie historii – część {part} ({days} dni, świece 1 min{contractText}, łącznie {totalDays} dni)...");

            var (chunk, error) = await RequestHistoryChunkAsync(contract, endText, days, cancellationToken);
            if (chunk is null)
            {
                lastError = error;
                break; // błąd lub brak uprawnień – zostajemy przy tym, co już pobrano
            }

            foreach (var bar in chunk.Where(bar => boundary is not { } limit || bar.Time >= limit))
            {
                collected[bar.Time] = bar;
            }

            remaining -= days;
            if (boundary is { } edge)
            {
                endTime = edge; // dalej – poprzedni kontrakt
            }
            else if (chunk.Count == 0)
            {
                break; // brak starszych danych
            }
            else
            {
                endTime = chunk.Min(bar => bar.Time);
            }

            endText = endTime.UtcDateTime.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture);
        }

        if (collected.Count == 0 && lastError is not null)
        {
            // Bez uprawnień IB może odmówić historii – nie przerywamy pracy.
            Status($"IB: brak danych historycznych ({lastError}) – profile budowane od bieżącej chwili");
            return [];
        }

        // Dane opóźnione: ticki na żywo przychodzą z czasem sprzed ~15 min, a historia sięga „teraz”.
        // Przycinamy najnowszą historię do „teraz − opóźnienie”, żeby ticki płynnie ją kontynuowały
        // (bez tego ostatnie 15 minut byłoby liczone dwa razy – w historii i ponownie z ticków).
        // Dane na żywo: ostatnia świeca od IB jest niedokończona (bieżąca minuta) – pomijamy ją, bo ticki z reszty tej
        // minuty byłyby odrzucone jako „już w historii” i minuta zostałaby z niepełnym wolumenem.
        var bars = collected.Values.AsEnumerable();
        if (end is null)
        {
            var limit = _settings.DataType == IbDataType.Live
                ? DateTimeOffset.UtcNow
                : DateTimeOffset.UtcNow.AddMinutes(-DelayedMinutes);
            bars = bars.Where(b => b.Time.AddMinutes(1) <= limit);
        }

        var result = bars.ToList();
        Status($"IB: pobrano {result.Count} świec historycznych");
        return result;
    }

    /// <summary>
    /// Jedno zapytanie o świece 1-minutowe z <paramref name="days"/> dni kończących się w <paramref name="end"/>
    /// (pusty tekst = teraz). Przy błędzie – Bars = null i opis błędu. Jedno takie zapytanie naraz (wspólne pola odpowiedzi).
    /// </summary>
    private async Task<(List<Bar>? Bars, string? Error)> RequestHistoryChunkAsync(Contract contract, string end, int days,
        CancellationToken cancellationToken)
    {
        await _historyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bars = await RequestHistoryChunkCoreAsync(contract, end, days, cancellationToken).ConfigureAwait(false);
            return (bars, _historyError);
        }
        finally
        {
            _historyGate.Release();
        }
    }

    private async Task<List<Bar>?> RequestHistoryChunkCoreAsync(Contract contract, string end, int days, CancellationToken cancellationToken)
    {
        _historyBars.Clear();
        _historyError = null;
        _historyDone = NewTcs<bool>();
        var requestId = _historyRequestId = NextOneShotRequestId();

        // formatDate = 2 → czas świecy jako liczba sekund od 1970 (UTC); useRTH = 0 → także sesja nocna.
        _client.reqHistoricalData(requestId, contract, end, $"{days} D", "1 min", "TRADES", 0, 2, false, null);

        try
        {
            await WaitAsync(_historyDone.Task, TimeSpan.FromSeconds(90), "TWS nie zwrócił historii", cancellationToken);
        }
        catch (TimeoutException)
        {
            _client.cancelHistoricalData(requestId);
            _historyError ??= "przekroczono czas oczekiwania";
        }
        catch (OperationCanceledException)
        {
            // Pobieranie przerwane (np. użytkownik zmniejszył liczbę profili) – odwołujemy zapytanie w TWS,
            // żeby kolejne zapytanie o historię nie zderzyło się z niedokończonym.
            _client.cancelHistoricalData(requestId);
            throw;
        }

        return _historyError is null ? [.. _historyBars] : null;
    }

    // =====================================================================
    // Świece dzienne, tygodniowe i miesięczne
    // =====================================================================

    /// <summary>
    /// Świece D/W/M za okres <paramref name="duration"/> wstecz od teraz (format IB, np. "5 Y", "10 D").
    /// Pełna doba (useRTH = 0), a dla indeksów (np. SPX – rynek szeroki) tylko sesja kasowa (useRTH = 1). Dla kontraktów terminowych – kontrakt ciągły (CONTFUT): wieloletnia historia
    /// sklejona z kolejnych serii; ceny starszych świec IB koryguje o różnice przy rolowaniu (nie leżą na ticku i różnią się
    /// od cen ówczesnego kontraktu). Najstarsze świece IB podaje niepełne (O=H=L=C, wolumen 0). Data świecy = data handlowa.
    /// <paramref name="cashOnly"/> = true – tylko sesja kasowa (useRTH = 1) także dla kontraktów terminowych.
    /// </summary>
    public async Task<OhlcPage> GetOhlcBarsAsync(BarInterval interval, string duration, CancellationToken cancellationToken = default,
        bool cashOnly = false)
    {
        var instrument = _instrument ?? throw new InvalidOperationException("Najpierw wywołaj ConnectAsync.");
        var contract = instrument.Type == InstrumentType.Future
            ? ContinuousFuture(instrument)
            : _requestContract ?? throw new InvalidOperationException("Najpierw wywołaj ConnectAsync.");
        var barSize = interval switch
        {
            BarInterval.Day => "1 day",
            BarInterval.Week => "1 week",
            _ => "1 month",
        };

        Status($"IB: pobieranie świec {interval.DisplayName().ToLowerInvariant()}ch{(cashOnly ? " (sesja kasowa)" : string.Empty)} ({duration})...");

        // Dla kontraktu ciągłego IB wymaga pustego końca zapytania (= teraz). formatDate = 1 → data "yyyyMMdd".
        // Indeksy: tylko sesja kasowa (useRTH = 1) – świece dzienne SPX bez notowań spoza 9:30–16:00.
        var useRth = cashOnly || instrument.Type == InstrumentType.Index ? 1 : 0;
        return await RequestOhlcAsync(contract, string.Empty, duration, barSize, useRth, formatDate: 1, cancellationToken);
    }

    /// <summary>
    /// Świece 30-minutowe tylko z sesji kasowej (useRTH = 1) za okres <paramref name="duration"/> kończący się w
    /// <paramref name="end"/> (null = teraz). IB podaje najwyżej ok. miesiąc świec 30 min w jednym zapytaniu.
    /// Czas świecy = rzeczywisty początek (UTC).
    /// </summary>
    public async Task<OhlcPage> GetIntradayBarsAsync(DateTimeOffset? end, string duration, CancellationToken cancellationToken = default)
    {
        var contract = ContractAt(end ?? DateTimeOffset.UtcNow);
        var endText = end is { } e ? e.UtcDateTime.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture) : string.Empty;
        Status($"IB: pobieranie świec 30 min ({duration}{(end is { } t ? $" do {t.ToLocalTime():yyyy-MM-dd HH:mm}" : string.Empty)})...");
        return await RequestOhlcAsync(contract, endText, duration, "30 mins", useRth: 1, formatDate: 2, cancellationToken);
    }

    /// <summary>Jedno zapytanie reqHistoricalData o świece (D/W/M albo wewnątrzdzienne) z oczekiwaniem na odpowiedź.</summary>
    private async Task<OhlcPage> RequestOhlcAsync(Contract contract, string end, string duration, string barSize, int useRth,
        int formatDate, CancellationToken cancellationToken)
    {
        _ohlcBars.Clear();
        _ohlcError = null;
        _ohlcPacing = false;
        _ohlcDone = NewTcs<bool>();
        var requestId = _ohlcRequestId = NextOneShotRequestId();
        _client.reqHistoricalData(requestId, contract, end, duration, barSize, "TRADES", useRth, formatDate, false, null);

        try
        {
            await WaitAsync(_ohlcDone.Task, TimeSpan.FromSeconds(90), "TWS nie zwrócił świec", cancellationToken);
        }
        catch (TimeoutException)
        {
            _client.cancelHistoricalData(requestId);
            _ohlcError ??= "przekroczono czas oczekiwania";
        }
        catch (OperationCanceledException)
        {
            _client.cancelHistoricalData(requestId);
            throw;
        }

        var bars = _ohlcError is null ? _ohlcBars.OrderBy(b => b.Time).ToList() : [];
        return new OhlcPage(bars, _ohlcError, _ohlcPacing);
    }

    /// <summary>Kontrakt ciągły (CONTFUT) instrumentu terminowego – tylko do danych historycznych.</summary>
    private static Contract ContinuousFuture(Instrument instrument)
    {
        var contract = new Contract
        {
            Symbol = instrument.BrokerSymbol,
            SecType = "CONTFUT",
            Exchange = instrument.Exchange,
            Currency = instrument.Currency,
        };

        if (!string.IsNullOrWhiteSpace(instrument.TradingClass))
        {
            contract.TradingClass = instrument.TradingClass;
        }

        return contract;
    }

    // =====================================================================
    // Strumień danych
    // =====================================================================

    public Task StartLiveAsync(CancellationToken cancellationToken = default)
    {
        if (_requestContract is null)
        {
            throw new InvalidOperationException("Najpierw wywołaj ConnectAsync.");
        }

        Subscribe();
        _liveStarted = true;
        Status($"IB: dane {_settings.DataTypeName} – {ContractName}");

        // Strażnik strumienia: TWS czasem przyjmuje subskrypcję, ale nie wysyła notowań
        // (zaobserwowane zwłaszcza tuż po zamknięciu innego połączenia API). Wtedy ponawiamy subskrypcję.
        _watchdogCts = new CancellationTokenSource();
        _ = Task.Run(() => WatchdogAsync(_watchdogCts.Token));
        return Task.CompletedTask;
    }

    /// <summary>Subskrypcja strumienia danych (każda kolejna z nowym numerem zapytania).</summary>
    private void Subscribe()
    {
        var contract = _requestContract!;
        _liveRequestId++;
        _subscribedAt = DateTimeOffset.UtcNow;
        _hasData = false;

        if (UseTickByTick)
        {
            // Każda transakcja osobno – wymaga subskrypcji danych na żywo.
            _client.reqTickByTickData(_liveRequestId, contract, "AllLast", 0, false);

            // Notowania bid/ask tick-by-tick – strona każdej transakcji (delta wolumenu). Bez wielkości ofert.
            _bid = _ask = null;
            _client.reqTickByTickData(_liveRequestId + BidAskRequestOffset, contract, "BidAsk", 0, true);
        }
        else
        {
            // Zwykły strumień notowań: dane na żywo (1, dla indeksów), opóźnione (3) lub opóźnione zamrożone (4).
            _client.reqMarketDataType(_settings.DataType switch
            {
                IbDataType.Live => 1,
                IbDataType.DelayedFrozen => 4,
                _ => 3,
            });
            _client.reqMktData(_liveRequestId, contract, string.Empty, false, false, null);
        }
    }

    /// <summary>
    /// Tick-by-tick (każda transakcja osobno) tylko dla danych na żywo i instrumentów z transakcjami –
    /// indeksy nie mają transakcji, więc zawsze korzystają ze zwykłego strumienia notowań.
    /// </summary>
    private bool UseTickByTick => _settings.DataType == IbDataType.Live && _instrument?.Type != InstrumentType.Index;

    /// <summary>Czy bieżący instrument to indeks (notowania bez transakcji i wolumenu).</summary>
    private bool IsIndex => _instrument?.Type == InstrumentType.Index;

    /// <summary>Anulowanie bieżącej subskrypcji strumienia danych.</summary>
    private void Unsubscribe()
    {
        if (UseTickByTick)
        {
            _client.cancelTickByTickData(_liveRequestId);
            _client.cancelTickByTickData(_liveRequestId + BidAskRequestOffset);
        }
        else
        {
            _client.cancelMktData(_liveRequestId);
        }
    }

    /// <summary>
    /// Co 5 s sprawdza, czy dane płyną. Brak pierwszego notowania przez 15 s od subskrypcji
    /// albo brak jakichkolwiek notowań przez 60 s → ponowna subskrypcja.
    /// Transakcje tick-by-tick: zanim ponowimy subskrypcję, sprawdzamy w historii IB, czy jest dostęp do danych
    /// (<see cref="ProbeDataAccessAsync"/>). Bez dostępu (np. TWS stracił łączność z IBKR) sprawdzamy co
    /// <see cref="DataAccessProbeInterval"/>, a po jego powrocie od razu uzupełniamy przerwę.
    /// </summary>
    private async Task WatchdogAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                if (!_client.IsConnected())
                {
                    return;
                }

                var now = DateTimeOffset.UtcNow;
                var silentFor = now - (_hasData ? _lastDataAt : _subscribedAt);

                // Kolejne ponowienia bez skutku (np. przerwa w handlu, weekend) – coraz rzadziej, maks. co 10 min,
                // żeby nie przekraczać limitów subskrypcji IB i nie zalewać paska stanu komunikatami.
                var baseLimit = _hasData ? 60 : 15;
                var limit = TimeSpan.FromSeconds(Math.Min(600, baseLimit << Math.Min(_silentResubscribes, 6)));

                if (CanProbeDataAccess)
                {
                    var noAccess = Interlocked.Read(ref _noAccessSinceTicks) > 0;
                    var due = _probeNow || (noAccess ? now >= _nextProbeAt : silentFor > limit);
                    if (due)
                    {
                        _probeNow = false;
                        await ProbeDataAccessAsync(silentFor, token).ConfigureAwait(false);
                        _nextProbeAt = DateTimeOffset.UtcNow + DataAccessProbeInterval;
                    }

                    continue;
                }

                if (silentFor > limit)
                {
                    Status($"IB: brak notowań od {silentFor.TotalSeconds:0} s – ponawiam subskrypcję danych");
                    _silentResubscribes++;
                    Unsubscribe();
                    Subscribe();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Zatrzymanie strumienia.
        }
    }

    /// <summary>Sonda dostępu do danych – tylko dla transakcji tick-by-tick, gdy już przyszła choć jedna.</summary>
    private bool CanProbeDataAccess
    {
        get
        {
            if (!UseTickByTick || !_liveStarted || _disconnecting)
            {
                return false;
            }

            lock (_gapFillLock)
            {
                return _coveredUntil is not null;
            }
        }
    }

    /// <summary>
    /// Sprawdza dostęp do danych: jedna strona historii transakcji od ostatniej kompletnej sekundy.
    ///  - błąd / brak odpowiedzi → brak dostępu (komunikat raz; subskrypcji nie ponawiamy – nic by nie dała),
    ///  - nowsze transakcje → dostęp jest, a strumień na żywo milczy: ponowna subskrypcja i uzupełnienie przerwy,
    ///  - pusto → dostęp jest, rynek spokojny / zamknięty: zwykłe ponowienie subskrypcji.
    /// </summary>
    private async Task ProbeDataAccessAsync(TimeSpan silentFor, CancellationToken token)
    {
        DateTimeOffset from;
        lock (_gapFillLock)
        {
            if (_coveredUntil is not { } covered)
            {
                return;
            }

            from = covered;
        }

        // Trwa uzupełnianie luki (zajęte zapytania o ticki) – dane i tak są właśnie pobierane; sprawdzimy później.
        if (!await _ticksGate.WaitAsync(0, token).ConfigureAwait(false))
        {
            return;
        }

        TickPage page;
        try
        {
            var ticks = await RequestTicksAsync(from.AddSeconds(1), end: null, token, ProbeTimeout).ConfigureAwait(false);
            page = new TickPage(ticks, _ticksError, _ticksPacing);
        }
        finally
        {
            _ticksGate.Release();
        }

        if (_disconnecting || token.IsCancellationRequested)
        {
            return;
        }

        var log = $"IB#{_settings.ClientId} {_instrument?.Symbol}".TrimEnd();
        var sinceTicks = Interlocked.Read(ref _noAccessSinceTicks);
        var since = sinceTicks > 0 ? new DateTimeOffset(sinceTicks, TimeSpan.Zero) : (DateTimeOffset?)null;

        if (page.Ticks.Any(t => t.Time > from))
        {
            // Historia IB ma nowe transakcje, a na żywo nic nie przyszło – ponowna subskrypcja i uzupełnienie przerwy
            // do bieżącej sekundy (dalej – transakcje na żywo). Jeśli w międzyczasie przyszedł tick na żywo,
            // przerwę uzupełnia już OnTickByTick.
            var firstAfter = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            bool fill;
            decimal lastPrice;
            lock (_gapFillLock)
            {
                fill = _coveredUntil == from;
                lastPrice = _lastLiveTradePrice;
                if (fill)
                {
                    _coveredUntil = firstAfter.AddSeconds(-1);
                }
            }

            Interlocked.Exchange(ref _noAccessSinceTicks, 0);
            Status(since is { } s
                ? $"IB: dostęp do danych przywrócony (brak od {LocalTime(s)}) – ponawiam subskrypcję i uzupełniam dane od {LocalTime(from)}"
                : $"IB: brak notowań na żywo od {silentFor.TotalSeconds:0} s, a historia IB ma nowe transakcje – ponawiam subskrypcję " +
                  $"i uzupełniam dane od {LocalTime(from)}");
            Unsubscribe();
            Subscribe();
            if (fill)
            {
                QueueGapFill(from, lastPrice, firstAfter);
            }

            return;
        }

        // Błąd albo TWS wciąż zgłasza brak łączności z IBKR (1100) – wtedy pusta odpowiedź też nie oznacza dostępu.
        if ((page.Error is not null && !page.PacingViolation) || _ibLinkDown)
        {
            if (since is null)
            {
                Interlocked.Exchange(ref _noAccessSinceTicks, DateTimeOffset.UtcNow.UtcTicks);
                Status($"IB: brak dostępu do danych – ostatnie dane {LocalTime(from)} ({page.Error ?? "TWS bez łączności z IBKR"}); " +
                       $"sprawdzam co {DataAccessProbeInterval.TotalSeconds:0} s");
            }
            else
            {
                AppLog.Info(log, $"sprawdzenie dostępu do danych: nadal brak (od {LocalTime(since.Value)}; {page.Error ?? "TWS bez łączności z IBKR"})");
            }

            return;
        }

        // Dostęp do danych jest, tylko nie było transakcji (rynek spokojny / zamknięty) – zwykłe ponowienie subskrypcji.
        if (since is { } restored)
        {
            Interlocked.Exchange(ref _noAccessSinceTicks, 0);
            Status($"IB: dostęp do danych przywrócony (brak od {LocalTime(restored)}) – ponawiam subskrypcję danych");
        }
        else
        {
            Status($"IB: brak notowań od {silentFor.TotalSeconds:0} s (dostęp do danych jest) – ponawiam subskrypcję danych");
            _silentResubscribes++;
        }

        Unsubscribe();
        Subscribe();
    }

    public Task DisconnectAsync()
    {
        _disconnecting = true;
        _watchdogCts?.Cancel();

        if (_client.IsConnected())
        {
            if (_liveStarted)
            {
                Unsubscribe();
            }

            _client.eDisconnect();
            _signal.issueSignal(); // budzimy wątek odczytu, żeby zakończył pętlę
        }

        _liveStarted = false;
        Status("IB: rozłączono");
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    /// <summary>
    /// Wyszukanie instrumentu w IB (przycisk „Sprawdź w IB” w ustawieniach): łączy się, znajduje kontrakt
    /// i zwraca jego dane – nazwę, giełdę, walutę, tick, strefę czasową i propozycję godzin sesji. Potem rozłącza.
    /// </summary>
    public static async Task<IbInstrumentInfo> LookupAsync(IbConnectionSettings settings, Instrument instrument)
    {
        await using var feed = new IbDataFeed(settings);
        await feed.ConnectAsync(instrument);

        var details = feed._details!;
        var contract = details.Contract;
        return new IbInstrumentInfo(
            LongName: details.LongName ?? string.Empty,
            LocalSymbol: contract.LocalSymbol ?? instrument.Symbol,
            Exchange: contract.Exchange ?? instrument.Exchange,
            PrimaryExchange: contract.PrimaryExch ?? string.Empty,
            Currency: contract.Currency ?? instrument.Currency,
            TradingClass: contract.TradingClass ?? string.Empty,
            Expiry: contract.LastTradeDateOrContractMonth ?? string.Empty,
            MinTick: details.MinTick > 0 ? ToDecimal(details.MinTick) : instrument.TickSize,
            TimeZoneId: IbTradingHours.ToIanaTimeZone(details.TimeZoneId),
            Sessions: IbTradingHours.Suggest(details.LiquidHours, details.TradingHours));
    }
    /// <summary>
    /// Test połączenia: łączy się, wyszukuje kontrakt, czeka na pierwsze notowanie w wybranym rodzaju danych
    /// i rozłącza. Zwraca opis wyniku dla użytkownika.
    /// </summary>
    public static async Task<string> TestConnectionAsync(IbConnectionSettings settings, Instrument instrument, TimeSpan timeout)
    {
        await using var feed = new IbDataFeed(settings);
        var messages = new ConcurrentQueue<string>();
        feed.StatusChanged += (_, m) => messages.Enqueue(m);

        await feed.ConnectAsync(instrument);

        var quote = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        feed.QuoteReceived += (_, price) => quote.TrySetResult(price);
        await feed.StartLiveAsync();

        var result = $"Połączono z TWS. Kontrakt {feed.ContractName} (wygasa {feed.ContractExpiry}). ";
        var finished = await Task.WhenAny(quote.Task, Task.Delay(timeout));
        if (finished == quote.Task)
        {
            return result + $"Dane {settings.DataTypeName}: OK – notowanie {quote.Task.Result.ToString("0.00", CultureInfo.InvariantCulture)}.";
        }

        var lastError = messages.LastOrDefault(m => m.Contains("błąd", StringComparison.OrdinalIgnoreCase)
                                                 || m.Contains("subskrypc", StringComparison.OrdinalIgnoreCase));
        return result + $"Dane {settings.DataTypeName}: brak notowań w ciągu {timeout.TotalSeconds:0} s." +
               (lastError is null ? " (Rynek może być zamknięty.)" : $" {lastError}");
    }

    /// <summary>Odległości (dni wstecz) sprawdzane przez <see cref="ProbeTickHistoryAsync"/>.</summary>
    private static readonly int[] TickProbeDays = [1, 2, 5, 10, 20, 30, 60, 90, 120, 150, 180, 200, 270, 365];

    /// <summary>
    /// Sprawdza, jak daleko wstecz IB udostępnia ticki (transakcje) instrumentu: dla kolejnych odległości
    /// (1, 2, 5 … 365 dni) prosi o maks. 1000 transakcji kończących się w tym momencie. Jeśli moment wypada
    /// poza sesją (noc, weekend), próbuje jeszcze 1 i 2 dni wcześniej. Kończy po dwóch kolejnych odległościach
    /// bez danych. Próbka sprzed ~1 dnia służy do oszacowania gęstości ticków.
    /// Między zapytaniami robi przerwy (limity IB: 60 zapytań historycznych na 10 minut).
    /// </summary>
    /// <param name="progress">Opcjonalny postęp, np. „sprawdzam 60 dni wstecz…”.</param>
    public static async Task<IbTickProbeResult> ProbeTickHistoryAsync(IbConnectionSettings settings, Instrument instrument,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        await using var feed = new IbDataFeed(settings);
        await feed.ConnectAsync(instrument, cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        int? maxDays = null, firstWithout = null;
        DateTimeOffset? oldest = null;
        IbTickDensity? density = null;
        string? lastError = null;
        var misses = 0;

        foreach (var days in TickProbeDays)
        {
            progress?.Report($"Sprawdzam ticki {days} dni wstecz...");
            List<long>? ticks = null; // czasy transakcji (sekundy od 1970)

            // Moment poza sesją (noc, weekend, święto) – próbujemy jeszcze 1 i 2 dni wcześniej.
            for (var extra = 0; extra <= 2 && ticks is not { Count: > 0 }; extra++)
            {
                ticks = (await feed.RequestTicksAsync(start: null, end: now.AddDays(-(days + extra)), cancellationToken).ConfigureAwait(false))
                    .Select(t => t.Time.ToUnixTimeSeconds()).ToList();
                lastError = feed._ticksError ?? lastError;
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            }

            if (ticks is { Count: > 0 })
            {
                misses = 0;
                maxDays = days;
                firstWithout = null; // liczy się pierwsza odległość bez danych PO ostatniej z danymi
                var first = DateTimeOffset.FromUnixTimeSeconds(ticks.Min());
                oldest = oldest is null || first < oldest ? first : oldest;
                density ??= new IbTickDensity(ticks.Count, TimeSpan.FromSeconds(ticks.Max() - ticks.Min()));
            }
            else
            {
                firstWithout ??= days;
                if (++misses >= 2)
                {
                    break; // dwie kolejne odległości bez danych – dalej też nie będzie
                }
            }
        }

        return new IbTickProbeResult(feed.ContractName ?? instrument.Symbol, maxDays, oldest,
            firstWithout, lastError, density);
    }

    /// <summary>
    /// Jedna strona historycznych transakcji (do pobierania ticków w tle): maks. ok. 1000 transakcji od
    /// <paramref name="start"/> w przód. IB uzupełnia ostatnią sekundę do końca, więc następną stronę
    /// można zaczynać od sekundy po ostatniej transakcji. Strona nie przekracza końca sesji.
    /// </summary>
    public Task<TickPage> GetTicksPageAsync(DateTimeOffset start, CancellationToken cancellationToken = default) =>
        RequestTicksPageAsync(start, end: null, cancellationToken);

    /// <summary><see cref="RequestTicksAsync"/> z wynikiem i błędem – jedno zapytanie naraz (wspólne pola odpowiedzi).</summary>
    private async Task<TickPage> RequestTicksPageAsync(DateTimeOffset? start, DateTimeOffset? end, CancellationToken cancellationToken)
    {
        await _ticksGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ticks = await RequestTicksAsync(start, end, cancellationToken).ConfigureAwait(false);
            return new TickPage(ticks, _ticksError, _ticksPacing);
        }
        finally
        {
            _ticksGate.Release();
        }
    }

    /// <summary>
    /// Jedno zapytanie reqHistoricalTicks (TRADES) o maks. 1000 transakcji: od <paramref name="start"/> w przód
    /// albo kończących się w <paramref name="end"/> (podaje się dokładnie jedno z nich). Pusta lista = brak danych lub błąd.
    /// </summary>
    private async Task<List<Tick>> RequestTicksAsync(DateTimeOffset? start, DateTimeOffset? end, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var contract = ContractAt(start ?? end ?? DateTimeOffset.UtcNow);
        _historicalTicks.Clear();
        _ticksError = null;
        _ticksPacing = false;
        _ticksDone = NewTcs<bool>();
        var requestId = _ticksRequestId = NextOneShotRequestId();

        static string Text(DateTimeOffset? t) =>
            t is { } v ? v.UtcDateTime.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture) : string.Empty; // format z myślnikiem = UTC

        _client.reqHistoricalTicks(requestId, contract, Text(start), Text(end), IbTickDensity.TicksPerRequest,
            "TRADES", 0, true, null);

        try
        {
            await WaitAsync(_ticksDone.Task, timeout ?? TimeSpan.FromSeconds(60), "TWS nie zwrócił ticków", cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _ticksError ??= "przekroczono czas oczekiwania na ticki";
        }

        return [.. _historicalTicks.OrderBy(t => t.Time)];
    }

    // =====================================================================
    // Obsługa wiadomości z TWS (wywoływane z wątku odczytu)
    // =====================================================================

    private void OnNextValidId() => _connected.TrySetResult(0);

    private void OnError(int id, int code, string message)
    {
        // Kody 2100–2199 to ostrzeżenia TWS (np. 2188 „dane do bieżącej sekundy wymagają subskrypcji” –
        // mimo tego ostrzeżenia TWS i tak wysyła dane historyczne). Nie przerywamy niczego, tylko informujemy.
        if (InfoCodes.Contains(code) || code is >= 2100 and < 2200)
        {
            // Kod w dzienniku: np. 2103/2105/2157 – zerwane połączenie z farmą notowań / historii / definicji,
            // 2104/2106/2158 – działa. „Działa” zapisujemy tylko po wcześniejszym zerwaniu (przy każdym połączeniu TWS
            // wysyła listę wszystkich farm – to nie zdarzenie).
            if (ShouldLogFarmStatus(code, message))
            {
                AppLog.Status($"IB#{_settings.ClientId} {_instrument?.Symbol}".TrimEnd(), $"IB kod {code}: {message}");

                // Farma danych wróciła po zerwaniu – od razu sprawdzamy dostęp do danych (i uzupełniamy przerwę).
                if (code is 2104 or 2106)
                {
                    _probeNow = true;
                }
            }

            StatusChanged?.Invoke(this, $"IB: {message}");
            return;
        }

        var text = $"IB błąd {code}: {message}";

        if (id >= FirstOneShotRequestId && id < BidAskRequestOffset)
        {
            if (id == _ticksRequestId)
            {
                _ticksPacing = message.Contains("pacing", StringComparison.OrdinalIgnoreCase);
                _ticksError = _ticksPacing ? $"limit zapytań IB ({code}): {message}"
                    : NoSubscriptionCodes.Contains(code) || code == 162 ? $"brak uprawnień lub danych ({code}): {message}" : text;
                _ticksDone.TrySetResult(false);
            }
            else if (id == _ohlcRequestId)
            {
                _ohlcPacing = message.Contains("pacing", StringComparison.OrdinalIgnoreCase);
                _ohlcError = _ohlcPacing ? $"limit zapytań IB ({code}): {message}"
                    : NoSubscriptionCodes.Contains(code) || code == 162 ? $"brak uprawnień lub danych ({code}): {message}" : text;
                _ohlcDone.TrySetResult(false);
            }
            else if (id == _historyRequestId)
            {
                _historyError = NoSubscriptionCodes.Contains(code) || code == 162 ? $"brak uprawnień: {message}" : text;
                _historyDone.TrySetResult(false);
            }

            // Inny numer – błąd zapytania, na które już nie czekamy (np. po przekroczeniu czasu); pomijamy.
            return;
        }

        switch (id)
        {
            case ContractRequestId:
                _contractsDone.TrySetException(new InvalidOperationException(code == 200
                    ? $"Nie znaleziono kontraktu ({message}). Sprawdź symbol i miesiąc kontraktu w ustawieniach."
                    : text));
                return;

            case >= BidAskRequestOffset:
                // Notowania bid/ask niedostępne (np. limit subskrypcji tick-by-tick) – transakcje płyną dalej,
                // stronę szacuje reguła ticka.
                if (!_bidAskUnavailable)
                {
                    _bidAskUnavailable = true;
                    Status($"IB: uwaga – notowania bid/ask niedostępne ({code}: {message}); kupno/sprzedaż w delcie wolumenu " +
                           "szacowane regułą ticka.");
                }

                return;

            case >= FirstLiveRequestId when NoSubscriptionCodes.Contains(code):
                Status($"IB: brak subskrypcji danych {_settings.DataTypeName} ({code}). " +
                       "Zmień w Ustawieniach → Dane i broker → Źródło i połączenie rodzaj danych na „Opóźnione”.");
                return;
        }

        // Błędy połączenia (np. 502 – brak TWS, 326 – Client ID zajęty) przerywają oczekiwanie na połączenie.
        if (code is 502 or 504 or 326 or 507)
        {
            var reason = code == 326
                ? $"Client ID {_settings.ClientId} jest już używany przez inne połączenie – zmień Client ID w ustawieniach."
                : text;
            _connected.TrySetException(new InvalidOperationException(reason));
        }

        // 1101: TWS odzyskał połączenie z serwerami IB, ale subskrypcje danych przepadły – zamawiamy je ponownie.
        // (1100 – utrata połączenia TWS z IB, 1102 – odzyskane z zachowaniem danych: tylko komunikat.)
        // 1100: od teraz brak dostępu do danych – sprawdzamy go co minutę (strażnik), a nie ponawiamy subskrypcji na ślepo.
        if (code == 1100)
        {
            _ibLinkDown = true;
            if (Interlocked.CompareExchange(ref _noAccessSinceTicks, DateTimeOffset.UtcNow.UtcTicks, 0) == 0)
            {
                _nextProbeAt = DateTimeOffset.UtcNow + DataAccessProbeInterval;
                if (CanProbeDataAccess)
                {
                    Status($"IB: brak dostępu do danych – TWS stracił łączność z serwerami IBKR; " +
                           $"sprawdzam co {DataAccessProbeInterval.TotalSeconds:0} s");
                }
            }
        }
        else if (code is 1101 or 1102)
        {
            _ibLinkDown = false;
            _probeNow = true;
        }

        if (code == 1101 && _liveStarted && !_disconnecting)
        {
            Status($"{text} – ponawiam subskrypcję danych");
            Unsubscribe();
            Subscribe();
            return;
        }

        Status(text);
    }

    private int NextOneShotRequestId() => Interlocked.Increment(ref _nextOneShotRequestId);

    /// <summary>Gniazdo TWS zostało zamknięte; jeśli nie przez nas – zgłaszamy utratę połączenia.</summary>
    private void OnConnectionClosed()
    {
        if (_disconnecting)
        {
            return; // rozłączamy się sami – „rozłączono” zgłasza DisconnectAsync
        }

        Status("IB: połączenie z TWS zostało zamknięte");
        _watchdogCts?.Cancel();
        ConnectionLost?.Invoke(this, "Połączenie z TWS / IB Gateway zostało zerwane (np. restart TWS)");
    }

    private void OnHistoricalBar(int reqId, IBApi.Bar bar)
    {
        if (!IbBarTime.TryParse(bar.Time, out var time))
        {
            return;
        }

        if (reqId == _ohlcRequestId)
        {
            _ohlcBars.Enqueue(new Bar(time, Price(bar.Open), Price(bar.High), Price(bar.Low), Price(bar.Close), Math.Max(0, (long)bar.Volume)));
        }
        else if (reqId == _historyRequestId)
        {
            _historyBars.Enqueue(new Bar(time, Price(bar.Open), Price(bar.High), Price(bar.Low), Price(bar.Close), Math.Max(0, (long)bar.Volume))); // indeksy: wolumen -1 → 0
        }
    }

    /// <summary>Transakcja tick-by-tick (dane na żywo).</summary>
    private void OnTickByTick(long time, double price, decimal size)
    {
        var p = Price(price);
        var at = DateTimeOffset.FromUnixTimeSeconds(time);
        MarkDataReceived();

        // Długa przerwa od ostatnich kompletnych danych – mogła to być przerwa w danych: transakcje z niej z historii IB.
        DateTimeOffset? gapFrom = null;
        decimal gapPrice;
        lock (_gapFillLock)
        {
            gapPrice = _lastLiveTradePrice;
            if (_coveredUntil is { } covered && at - covered > GapFillThreshold && !_disconnecting)
            {
                gapFrom = covered;
            }

            if (_coveredUntil is null || at > _coveredUntil)
            {
                _coveredUntil = at;
            }

            if (_lastLiveTradeAt is null || at >= _lastLiveTradeAt)
            {
                _lastLiveTradeAt = at;
                _lastLiveTradePrice = p;
            }
        }

        if (gapFrom is { } from)
        {
            QueueGapFill(from, gapPrice, at);
        }

        // Transakcje na żywo znów płyną – koniec przerwy w dostępie do danych.
        var since = Interlocked.Exchange(ref _noAccessSinceTicks, 0);
        if (since > 0)
        {
            Status($"IB: dostęp do danych przywrócony – notowania znów płyną (brak danych od {LocalTime(new DateTimeOffset(since, TimeSpan.Zero))})");
        }

        QuoteReceived?.Invoke(this, p);
        TickReceived?.Invoke(this, new Tick(at, p, Math.Max(1, (long)size), TradeSideClassifier.FromQuote(p, _bid, _ask)));
    }

    /// <summary>Dopisuje lukę (od ostatniej kompletnej sekundy przed przerwą do pierwszej transakcji po niej) do kolejki uzupełniania.</summary>
    private void QueueGapFill(DateTimeOffset lastBefore, decimal lastPrice, DateTimeOffset firstAfter)
    {
        AppLog.Info($"IB#{_settings.ClientId} {_instrument?.Symbol}".TrimEnd(),
            $"przerwa w transakcjach {(firstAfter - lastBefore).TotalSeconds:0} s ({LocalTime(lastBefore)}–" +
            $"{LocalTime(firstAfter)}) – sprawdzam w historii IB, czy brakuje transakcji");
        lock (_gapFillLock)
        {
            _gapFill = _gapFill.ContinueWith(_ => FillGapAsync(lastBefore, lastPrice, firstAfter), TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>
    /// Pobiera z historii IB transakcje z luki i przekazuje je dalej (<see cref="TickReceived"/>) – profil, wolumen
    /// i zapis w bazie uzupełniają się jak przy zwykłych tickach. Bez sekund brzegowych: transakcje z sekundy ostatniego
    /// ticka przed przerwą i pierwszego po niej już przyszły na żywo. Strona transakcji – reguła ticka od ceny sprzed luki.
    /// Długa luka (więcej transakcji niż <see cref="MaxGapFillPages"/> stron): ticki do pełnej minuty, środek luki – świece
    /// 1-min (<see cref="GapBarsReceived"/>, bez strony transakcji), minuta powrotu danych – znów ticki (<see cref="GapFillPlan"/>).
    /// </summary>
    private async Task FillGapAsync(DateTimeOffset lastBefore, decimal lastPrice, DateTimeOffset firstAfter)
    {
        try
        {
            var (ticks, complete, error) = await FetchGapTicksAsync(lastBefore.AddSeconds(1), lastBefore, firstAfter, MaxGapFillPages)
                .ConfigureAwait(false);
            if (_disconnecting)
            {
                return;
            }

            // Wszystkie transakcje z luki pobrane (albo nikt nie przyjmuje świec – np. wskaźniki szerokiego rynku).
            if (complete || GapBarsReceived is null)
            {
                if (ticks.Count == 0)
                {
                    if (error is not null)
                    {
                        Status($"IB: uwaga – nie udało się uzupełnić przerwy w danych {LocalTime(lastBefore)}–{LocalTime(firstAfter)} ({error})");
                    }

                    return; // rynek był spokojny – w przerwie nie było transakcji
                }

                EmitTicks(ticks, NewRule(lastPrice));
                Status(complete
                    ? $"IB: uzupełniono przerwę w danych {LocalTime(lastBefore)}–{LocalTime(firstAfter)} – {ticks.Count} transakcji z historii IB"
                    : $"IB: uwaga – przerwa w danych {LocalTime(lastBefore)}–{LocalTime(firstAfter)} uzupełniona tylko do " +
                      $"{LocalTime(ticks[^1].Time)} ({ticks.Count} transakcji{(error is null ? string.Empty : $"; {error}")})");
                return;
            }

            // Długa luka: ticki do pełnej minuty + świece 1-min + ticki z minuty powrotu danych.
            var plan = GapFillPlan.ForIncompleteTicks(lastBefore, firstAfter, ticks.Count > 0 ? ticks[^1].Time : null);
            ticks = ticks.Where(t => t.Time < plan.TicksBefore).ToList();

            IReadOnlyList<Bar> bars = [];
            string? barsError = null;
            if (plan.HasBars)
            {
                (bars, barsError) = await FetchGapBarsAsync(plan.BarsFrom, plan.BarsTo).ConfigureAwait(false);
            }

            var (tail, tailComplete, tailError) = await FetchGapTicksAsync(plan.TailFrom, lastBefore, firstAfter, MaxGapTailPages)
                .ConfigureAwait(false);
            if (_disconnecting)
            {
                return;
            }

            var rule = NewRule(lastPrice);
            EmitTicks(ticks, rule);
            if (bars.Count > 0)
            {
                GapBarsReceived?.Invoke(this, bars);
                rule.Observe(bars[^1].Close);
            }

            EmitTicks(tail, rule);

            var parts = new List<string>();
            if (ticks.Count > 0)
            {
                parts.Add($"transakcje {LocalTime(lastBefore)}–{LocalTime(plan.TicksBefore < firstAfter ? plan.TicksBefore : firstAfter)} ({ticks.Count})");
            }

            if (plan.HasBars)
            {
                parts.Add(barsError is null
                    ? $"świece 1-min {LocalMinute(plan.BarsFrom)}–{LocalMinute(plan.BarsTo)} ({bars.Count})"
                    : $"BRAK świec {LocalMinute(plan.BarsFrom)}–{LocalMinute(plan.BarsTo)} ({barsError})");
            }

            if (tail.Count > 0 || !tailComplete)
            {
                parts.Add($"transakcje {LocalTime(plan.TailFrom)}–{LocalTime(firstAfter)} ({tail.Count}" +
                          (tailComplete ? ")" : $", niepełne{(tailError is null ? string.Empty : $": {tailError}")})"));
            }

            var ok = barsError is null && tailComplete;
            Status((ok ? "IB: uzupełniono przerwę w danych " : "IB: uwaga – przerwa w danych uzupełniona częściowo ") +
                   $"{LocalTime(lastBefore)}–{LocalTime(firstAfter)}: {string.Join(", ", parts)}");
        }
        catch (Exception ex)
        {
            Status($"IB: uwaga – błąd uzupełniania przerwy w danych: {ex.Message}");
        }
    }

    private static TickRule NewRule(decimal lastPrice)
    {
        var rule = new TickRule();
        rule.Observe(lastPrice);
        return rule;
    }

    /// <summary>Przekazuje transakcje z historii dalej, ze stroną szacowaną regułą ticka.</summary>
    private void EmitTicks(List<Tick> ticks, TickRule rule)
    {
        foreach (var tick in ticks)
        {
            TickReceived?.Invoke(this, tick with { Side = rule.Classify(tick) });
        }
    }

    /// <summary>
    /// Transakcje z luki (lastBefore, firstAfter) od <paramref name="start"/>, najwyżej <paramref name="maxPages"/> stron.
    /// Complete – pobrano wszystkie do końca luki.
    /// </summary>
    private async Task<(List<Tick> Ticks, bool Complete, string? Error)> FetchGapTicksAsync(DateTimeOffset start,
        DateTimeOffset lastBefore, DateTimeOffset firstAfter, int maxPages)
    {
        var collected = new List<Tick>();
        for (var page = 0; page < maxPages && !_disconnecting; page++)
        {
            if (start >= firstAfter)
            {
                return (collected, true, null);
            }

            var result = await RequestTicksPageAsync(start, end: null, CancellationToken.None).ConfigureAwait(false);
            if (result.Error is not null && result.Ticks.Count == 0)
            {
                return (collected, false, result.Error);
            }

            var from = start;
            collected.AddRange(result.Ticks.Where(t => t.Time >= from && t.Time > lastBefore && t.Time < firstAfter));
            if (result.Ticks.Count == 0 || result.Ticks[^1].Time >= firstAfter)
            {
                return (collected, true, null);
            }

            start = result.Ticks[^1].Time.AddSeconds(1); // IB podaje ostatnią sekundę strony w całości
        }

        return (collected, start >= firstAfter, null);
    }

    /// <summary>Świece 1-min z [from, to) – jedno zapytanie kończące się w <paramref name="to"/>.</summary>
    private async Task<(IReadOnlyList<Bar> Bars, string? Error)> FetchGapBarsAsync(DateTimeOffset from, DateTimeOffset to)
    {
        var contract = ContractAt(to.AddTicks(-1));
        var days = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays));
        var endText = to.UtcDateTime.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture);
        var (bars, error) = await RequestHistoryChunkAsync(contract, endText, days, CancellationToken.None).ConfigureAwait(false);
        return bars is null
            ? ([], error ?? "błąd zapytania o świece")
            : (bars.Where(b => b.Time >= from && b.Time < to).OrderBy(b => b.Time).ToList(), null);
    }

    private static string LocalTime(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string LocalMinute(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Notowanie bid/ask tick-by-tick.</summary>
    private void OnTickByTickBidAsk(double bid, double ask)
    {
        _bid = bid > 0 ? Price(bid) : null;
        _ask = ask > 0 ? Price(ask) : null;
    }

    /// <summary>Notowanie ceny ze zwykłego strumienia (dane opóźnione).</summary>
    private void OnTickPrice(int field, double price)
    {
        if (price <= 0)
        {
            return; // TWS wysyła -1, gdy brak wartości
        }

        // Pola 66–76 to notowania opóźnione (brak subskrypcji danych na żywo); bid / ask / ostatnia – na żywo.
        if (field is >= 66 and <= 76)
        {
            IsDelayedData = true;
        }
        else if (field is FieldBid or FieldAsk or FieldLast)
        {
            IsDelayedData = false;
        }

        // Bid / ask ze zwykłego strumienia (także opóźnione) – strona transakcji składanych z notowań.
        if (field is FieldBid or FieldDelayedBid)
        {
            _bid = Price(price);
            BidAskChanged?.Invoke(_bid, _ask);
        }
        else if (field is FieldAsk or FieldDelayedAsk)
        {
            _ask = Price(price);
            BidAskChanged?.Invoke(_bid, _ask);
        }

        MarkDataReceived();
        QuoteReceived?.Invoke(this, Price(price));

        if (field is FieldLast or FieldDelayedLast)
        {
            _lastPrice = Price(price);

            // Indeks nie ma transakcji ani wielkości – każdą nową wartość indeksu traktujemy jak "transakcję"
            // z zerowym wolumenem (litery TPO budują się normalnie, profil wolumenowy pozostaje pusty).
            if (IsIndex)
            {
                TickReceived?.Invoke(this, new Tick(EstimatedTradeTime(), _lastPrice.Value, 0));
            }
        }
    }

    /// <summary>
    /// Wielkość ostatniej transakcji. TWS wysyła kolejno: cenę (pole 68), wielkość (71) i dopiero potem
    /// znacznik czasu tej transakcji (88). Dlatego transakcję zapamiętujemy i wysyłamy dopiero po otrzymaniu
    /// jej znacznika czasu (patrz <see cref="OnTickString"/>).
    /// </summary>
    private void OnTickSize(int field, decimal size)
    {
        // Indeksy nie mają transakcji: IB wysyła dla nich "wielkość" i znacznik czasu ostatniego wyliczenia
        // (np. wczorajszego zamknięcia) – nie traktujemy tego jak transakcji (indeks obsługuje OnTickPrice).
        if (IsIndex)
        {
            return;
        }

        // Narastający wolumen sesji (pole 8 / 74) – kompletne źródło wolumenu. Jego przyrost przypisujemy do ostatniej
        // ceny jako "transakcję z wolumenem" (sprawdzone w praktyce: ~2 aktualizacje/s, setki kontraktów na minutę,
        // podczas gdy pole "wielkość ostatniej transakcji" daje tylko pojedyncze próbki).
        if (field is FieldVolume or FieldDelayedVolume)
        {
            var delta = _cumulativeVolume.Update(size);
            if (delta > 0 && _lastPrice is { } lastPrice)
            {
                TickReceived?.Invoke(this, new Tick(_lastTradeTime ?? EstimatedTradeTime(), lastPrice, delta,
                    TradeSideClassifier.FromQuote(lastPrice, _bid, _ask)));
            }

            return;
        }

        if (field is not (FieldLastSize or FieldDelayedLastSize) || _lastPrice is not { } price || size <= 0)
        {
            return;
        }

        // Poprzednia transakcja nie dostała znacznika czasu – wysyłamy ją z czasem szacowanym.
        // Gdy dostępny jest narastający wolumen sesji, transakcja niesie tylko cenę (wolumen 0) – bez podwójnego liczenia.
        FlushPendingTrade(_lastTradeTime ?? EstimatedTradeTime());
        _pendingTrade = (price, _cumulativeVolume.HasData ? 0 : Math.Max(1, (long)size));
    }

    /// <summary>Znacznik czasu ostatniej transakcji (sekundy od 1970) – zamyka oczekującą transakcję.</summary>
    private void OnTickString(int field, string value)
    {
        if (field is FieldLastTimestamp or FieldDelayedLastTimestamp &&
            long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            _lastTradeTime = DateTimeOffset.FromUnixTimeSeconds(seconds);
            FlushPendingTrade(_lastTradeTime.Value);
        }
    }

    /// <summary>Wysyła oczekującą transakcję (jeśli jest) z podanym czasem.</summary>
    private void FlushPendingTrade(DateTimeOffset time)
    {
        if (_pendingTrade is { } trade)
        {
            _pendingTrade = null;
            TickReceived?.Invoke(this, new Tick(time, trade.Price, trade.Volume, TradeSideClassifier.FromQuote(trade.Price, _bid, _ask)));
        }
    }

    /// <summary>Czas transakcji, gdy TWS nie podał znacznika: czas odbioru (dla danych opóźnionych − 15 min).</summary>
    private DateTimeOffset EstimatedTradeTime() =>
        DateTimeOffset.UtcNow.AddMinutes(_settings.DataType == IbDataType.Live ? 0 : -DelayedMinutes);

    /// <summary>Opóźnienie danych opóźnionych IB (minuty).</summary>
    private const int DelayedMinutes = 15;

    // =====================================================================
    // Pomocnicze
    // =====================================================================

    /// <summary>Notuje, że dane płyną (dla strażnika strumienia).</summary>
    private void MarkDataReceived()
    {
        _lastDataAt = DateTimeOffset.UtcNow;
        _hasData = true;
        _silentResubscribes = 0;
    }

    /// <summary>
    /// Zamiana liczby z TWS (double) na dokładną liczbę dziesiętną przez najkrótszy zapis tekstowy –
    /// bez tego 0.1 zamienia się w 0.1000000000000000055 (niedokładność liczb zmiennoprzecinkowych).
    /// </summary>
    private static decimal ToDecimal(double value) =>
        decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// Cena z TWS (double) dokładnie tak, jak podał ją broker – bez zaokrąglania do ticka z ustawień
    /// (zaokrąglanie do wierszy TPO odbywa się dopiero przy budowaniu profilu; w bazie zostają ceny brokera).
    /// </summary>
    private static decimal Price(double value) => ToDecimal(value);

    private static TaskCompletionSource<T> NewTcs<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitAsync(Task task, TimeSpan timeout, string message, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"{message} (przekroczono {timeout.TotalSeconds:0} s).");
        }
    }

    // Farmy danych IB z zerwanym połączeniem (wątek czytnika) – do zapisania w dzienniku ich powrotu.
    private readonly HashSet<string> _brokenFarms = [];

    /// <summary>Czy zapisać komunikat o farmie danych: zerwanie – zawsze, „działa” – tylko po wcześniejszym zerwaniu.</summary>
    private bool ShouldLogFarmStatus(int code, string message)
    {
        var farm = message[(message.LastIndexOf(':') + 1)..].Trim();
        switch (code)
        {
            case 2103 or 2105 or 2157:
                _brokenFarms.Add(farm);
                return true;
            case 2104 or 2106 or 2158:
                return _brokenFarms.Remove(farm);
            default:
                return true;
        }
    }

    private void Status(string message)
    {
        // Każdy komunikat połączenia (także dodatkowych: pobieranie w tle, szeroki rynek) – do dziennika, z Client ID.
        AppLog.Status($"IB#{_settings.ClientId} {_instrument?.Symbol}".TrimEnd(), message);
        StatusChanged?.Invoke(this, message);
    }

    /// <summary>
    /// Odbiorca wiadomości z TWS. TWS API wymaga obiektu z metodami-zwrotkami (EWrapper);
    /// DefaultEWrapper ma puste implementacje – nadpisujemy tylko te, których potrzebujemy.
    /// </summary>
    private sealed class Wrapper(IbDataFeed owner) : DefaultEWrapper
    {
        public override void nextValidId(int orderId) => owner.OnNextValidId();

        public override void error(int id, long errorTime, int errorCode, string errorMsg, string advancedOrderRejectJson) =>
            owner.OnError(id, errorCode, errorMsg);

        public override void error(string str) => owner.Status($"IB: {str}");

        public override void error(Exception e) => owner.Status($"IB błąd: {e.Message}");

        public override void connectionClosed() => owner.OnConnectionClosed();

        public override void contractDetails(int reqId, ContractDetails contractDetails) => owner._contracts.Enqueue(contractDetails);

        public override void contractDetailsEnd(int reqId) => owner._contractsDone.TrySetResult(true);

        public override void historicalData(int reqId, IBApi.Bar bar) => owner.OnHistoricalBar(reqId, bar);

        public override void historicalDataEnd(int reqId, string start, string end)
        {
            if (reqId == owner._ohlcRequestId)
            {
                owner._ohlcDone.TrySetResult(true);
            }
            else if (reqId == owner._historyRequestId)
            {
                owner._historyDone.TrySetResult(true);
            }
        }

        public override void historicalTicksLast(int reqId, HistoricalTickLast[] ticks, bool done)
        {
            if (reqId != owner._ticksRequestId)
            {
                return; // spóźniona odpowiedź na wcześniejsze zapytanie
            }

            foreach (var tick in ticks)
            {
                owner._historicalTicks.Enqueue(new Tick(DateTimeOffset.FromUnixTimeSeconds(tick.Time),
                    Price(tick.Price), Math.Max(1, (long)tick.Size)));
            }

            if (done)
            {
                owner._ticksDone.TrySetResult(true);
            }
        }

        public override void tickByTickAllLast(int reqId, int tickType, long time, double price, decimal size,
            TickAttribLast tickAttribLast, string exchange, string specialConditions) => owner.OnTickByTick(time, price, size);

        public override void tickByTickBidAsk(int reqId, long time, double bidPrice, double askPrice, decimal bidSize,
            decimal askSize, TickAttribBidAsk tickAttribBidAsk) => owner.OnTickByTickBidAsk(bidPrice, askPrice);

        public override void tickPrice(int tickerId, int field, double price, TickAttrib attribs) => owner.OnTickPrice(field, price);

        public override void tickSize(int tickerId, int field, decimal size) => owner.OnTickSize(field, size);

        public override void tickString(int tickerId, int field, string value) => owner.OnTickString(field, value);
    }
}
