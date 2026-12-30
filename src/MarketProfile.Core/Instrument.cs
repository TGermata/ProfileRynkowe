using System.Globalization;
using System.Text.Json.Serialization;

namespace MarketProfile.Core;

/// <summary>Rodzaj instrumentu (wpływa na sposób wyszukiwania kontraktu u brokera).</summary>
public enum InstrumentType
{
    /// <summary>Kontrakt terminowy (futures) – wybierany najbliższy niewygasły albo podany miesiąc.</summary>
    Future,

    /// <summary>Akcja lub ETF.</summary>
    Stock,

    /// <summary>Indeks (tylko notowania – bez wolumenu).</summary>
    Index,
}

/// <summary>
/// Opis instrumentu finansowego, dla którego budujemy profil: dane do wyszukania go u brokera,
/// wielkość ticka oraz własne godziny sesji dziennej/nocnej i strefa czasowa.
/// Lista instrumentów jest zapisywana w ustawieniach – użytkownik może ją zmieniać i rozszerzać.
/// </summary>
public sealed record Instrument
{
    /// <summary>
    /// Symbol w aplikacji – unikalny klucz instrumentu (np. "ES", "FDAX", "AAPL"). Pod tym symbolem
    /// zapisywane są dane w bazie oraz linie i rozbicia profili.
    /// </summary>
    public required string Symbol { get; init; }

    /// <summary>Opis wyświetlany na liście, np. "E-mini S&amp;P 500".</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Rodzaj instrumentu.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<InstrumentType>))]
    public InstrumentType Type { get; init; } = InstrumentType.Future;

    /// <summary>Symbol u brokera, jeśli inny niż <see cref="Symbol"/> (np. FDAX → "DAX", 6E → "EUR"). Puste = taki sam.</summary>
    public string IbSymbol { get; init; } = string.Empty;

    /// <summary>Klasa kontraktu u brokera (np. "FDAX", "6E") – rozróżnia kontrakty o tym samym symbolu. Puste = dowolna.</summary>
    public string TradingClass { get; init; } = string.Empty;

    /// <summary>Giełda (dla akcji zwykle "SMART" – najlepsza dostępna).</summary>
    public required string Exchange { get; init; }

    /// <summary>Giełda główna akcji (np. "NASDAQ", "ARCA") – pomaga jednoznacznie wskazać akcję.</summary>
    public string PrimaryExchange { get; init; } = string.Empty;

    /// <summary>Waluta instrumentu.</summary>
    public string Currency { get; init; } = "USD";

    /// <summary>Minimalna zmiana ceny (tick), np. 0.25 dla ES.</summary>
    public required decimal TickSize { get; init; }

    /// <summary>Wysokość wiersza TPO w tickach dla tego instrumentu (0 = wartość wspólna z ustawień TPO).</summary>
    public int TicksPerRow { get; init; }

    /// <summary>Strefa czasowa godzin sesji (identyfikator IANA, np. "America/New_York", "Europe/Berlin").</summary>
    public string TimeZoneId { get; init; } = "America/New_York";

    /// <summary>Początek i koniec sesji dziennej (w strefie <see cref="TimeZoneId"/>).</summary>
    public TimeOnly DayStart { get; init; } = new(9, 30);
    public TimeOnly DayEnd { get; init; } = new(16, 0);

    /// <summary>Czy instrument ma sesję nocną (indeksy i wiele akcji jej nie mają).</summary>
    public bool HasNightSession { get; init; } = true;

    /// <summary>Początek i koniec sesji nocnej (może przechodzić przez północ).</summary>
    public TimeOnly NightStart { get; init; } = new(18, 0);
    public TimeOnly NightEnd { get; init; } = new(9, 30);

    /// <summary>Miesiąc kontraktu futures RRRRMM (puste = kontrakt ciągły: bieżący według rolowania).</summary>
    public string ContractMonth { get; init; } = string.Empty;

    /// <summary>
    /// Futures: ile dni przed wygaśnięciem przechodzimy na następny kontrakt (rolowanie). Null = wartość domyślna
    /// symbolu (<see cref="DefaultRollDays"/>: ES / NQ / YM / RTY – 8 dni, reguła CME), 0 = kontrakt do dnia wygaśnięcia.
    /// </summary>
    public int? RollDaysBeforeExpiry { get; init; }

    /// <summary>Dni rolowania w użyciu: ustawione przy instrumencie albo domyślne dla symbolu.</summary>
    public int RollDays => RollDaysBeforeExpiry ?? DefaultRollDays(Symbol);

    /// <summary>Domyślne rolowanie: kontrakty indeksowe CME/CBOT (ES, NQ, YM, RTY i mikro) – 8 dni przed wygaśnięciem.</summary>
    public static int DefaultRollDays(string symbol) =>
        symbol.ToUpperInvariant() is "ES" or "NQ" or "YM" or "RTY" or "MES" or "MNQ" or "MYM" or "M2K" ? 8 : 0;

    /// <summary>
    /// Kod produktu na stronie CME (np. 133 = ES) – do pobierania ceny rozliczeniowej (SETTLE).
    /// 0 = nie pobieramy (cenę można wpisać ręcznie).
    /// </summary>
    public int CmeProductId { get; init; }

    /// <summary>
    /// Słaby szczyt / dół (WEAK_HIGH / WEAK_LOW): co najmniej 2 słupki (okresy TPO) kończą się na skrajnym poziomie
    /// profilu albo bliżej niż tyle wierszy TPO od niego.
    /// </summary>
    public int WeakExtremeRows { get; init; } = 2;

    /// <summary>Słaby profil (WEAK_PROFILE): szczyty (albo doły) dwóch kolejnych sesji kasowych różnią się mniej niż o tyle wierszy TPO.</summary>
    public int WeakProfileRows { get; init; } = 2;

    /// <summary>Słaby poziom przestaje obowiązywać, gdy późniejsza cena sesji kasowej przejdzie za niego o co najmniej tyle wierszy TPO.</summary>
    public int WeakCrossRows { get; init; } = 2;

    /// <summary>
    /// Krok równych poziomów na wykresie (w punktach ceny): linie na jego wielokrotnościach, co dziesiąta wyróżniona –
    /// 100 daje 7600, 7700… i główne 7000, 8000.
    /// </summary>
    public decimal RoundLevelStep { get; init; } = 100m;

    // --- Handel na wirtualnym koncie ---

    /// <summary>
    /// Ile waluty wart jest 1 punkt ceny na 1 kontrakcie (ES: 50). Null = wartość domyślna symbolu
    /// (<see cref="DefaultPointValue"/>).
    /// </summary>
    public decimal? PointValue { get; init; }

    /// <summary>Prowizja za kontrakt (akcję) i stronę transakcji, w walucie instrumentu.</summary>
    public decimal Commission { get; init; }

    /// <summary>Poślizg zleceń rynkowych i stop w tickach.</summary>
    public int SlippageTicks { get; init; } = 1;

    /// <summary>Wartość punktu w użyciu; null = nieznana (nieznany kontrakt futures) – handel wymaga wpisania jej w ustawieniach.</summary>
    [JsonIgnore]
    public decimal? EffectivePointValue => PointValue ?? (Type == InstrumentType.Future ? DefaultPointValue(Symbol) : 1m);

    /// <summary>Wartość punktu popularnych kontraktów futures; null = nieznana.</summary>
    public static decimal? DefaultPointValue(string symbol) => symbol.ToUpperInvariant() switch
    {
        "ES" or "RTY" => 50m,
        "NQ" => 20m,
        "YM" or "MES" or "M2K" => 5m,
        "MNQ" => 2m,
        "MYM" => 0.5m,
        "CL" => 1_000m,
        "GC" => 100m,
        "6E" => 125_000m,
        "FDAX" => 25m,
        "FESX" => 10m,
        _ => null,
    };

    /// <summary>
    /// Data handlowa danej chwili: sesja nocna zaczynająca się po zamknięciu dnia należy do następnego dnia,
    /// a weekend – do poniedziałku.
    /// </summary>
    public DateOnly TradingDateOf(DateTimeOffset time)
    {
        var local = TimeZoneInfo.ConvertTime(time, TimeZone).DateTime;
        var date = DateOnly.FromDateTime(local);
        if (HasNightSession && NightStart >= DayEnd && TimeOnly.FromDateTime(local) >= NightStart)
        {
            date = date.AddDays(1);
        }

        return date.DayOfWeek switch
        {
            DayOfWeek.Saturday => date.AddDays(2),
            DayOfWeek.Sunday => date.AddDays(1),
            _ => date,
        };
    }

    /// <summary>
    /// Czy po połączeniu z brokerem pobierać w tle historię tego instrumentu do lokalnej bazy
    /// (do późniejszych symulacji) – także wtedy, gdy nie jest on pokazany na wykresie.
    /// </summary>
    public bool DownloadData { get; init; }

    /// <summary>Przybliżona cena – używana tylko przez symulator (generator), żeby ceny wyglądały realistycznie.</summary>
    public decimal ReferencePrice { get; init; } = 100m;

    /// <summary>Symbol używany w zapytaniach do brokera.</summary>
    [JsonIgnore]
    public string BrokerSymbol => string.IsNullOrWhiteSpace(IbSymbol) ? Symbol : IbSymbol;

    /// <summary>Nazwa na liście instrumentów, np. "CL – Ropa WTI".</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Description) ? Symbol : $"{Symbol} – {Description}";

    /// <summary>Strefa czasowa godzin sesji (gdy identyfikator jest nieznany – Nowy Jork).</summary>
    [JsonIgnore]
    public TimeZoneInfo TimeZone => TryFindTimeZone(TimeZoneId) ?? TryFindTimeZone("America/New_York")!;

    /// <summary>Sesje instrumentu: nocna (jeśli jest) i dzienna – dla każdej rysowany jest osobny profil.</summary>
    [JsonIgnore]
    public IReadOnlyList<SessionDefinition> Sessions => HasNightSession
        ?
        [
            new SessionDefinition { Name = SessionNames.Night, Start = NightStart, End = NightEnd },
            new SessionDefinition { Name = SessionNames.Day, Start = DayStart, End = DayEnd },
        ]
        : [new SessionDefinition { Name = SessionNames.Day, Start = DayStart, End = DayEnd }];

    /// <summary>Liczba miejsc po przecinku wynikająca z wielkości ticka (najmniej 2), np. 0.00005 → 5.</summary>
    [JsonIgnore]
    public int PriceDecimals => PriceFormat.DecimalsFor(TickSize);

    public override string ToString() => DisplayName;

    /// <summary>Znajduje strefę czasową po identyfikatorze (IANA lub Windows); null, gdy nieznana.</summary>
    public static TimeZoneInfo? TryFindTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
        }
        catch (Exception)
        {
            return null;
        }
    }

    // =====================================================================
    // Wbudowana lista popularnych instrumentów
    // =====================================================================

    private const string NewYork = "America/New_York";
    private const string Berlin = "Europe/Berlin";

    /// <summary>Kontrakt E-mini S&amp;P 500.</summary>
    public static Instrument ES { get; } = new()
    {
        Symbol = "ES", CmeProductId = 133, Description = "E-mini S&P 500", Exchange = "CME", TickSize = 0.25m, TicksPerRow = 4, ReferencePrice = 6000m,
        DownloadData = true,
    };

    /// <summary>Kontrakt E-mini Nasdaq 100.</summary>
    public static Instrument NQ { get; } = new()
    {
        Symbol = "NQ", CmeProductId = 146, Description = "E-mini Nasdaq 100", Exchange = "CME", TickSize = 0.25m, TicksPerRow = 8, ReferencePrice = 21000m,
        DownloadData = true,
    };

    /// <summary>
    /// Gotowa lista popularnych instrumentów (futures, akcje/ETF, indeksy). Godziny sesji to typowe godziny
    /// handlu głównego; przycisk „Sprawdź w IB” w ustawieniach potrafi je uzupełnić danymi brokera.
    /// </summary>
    public static IReadOnlyList<Instrument> BuiltIn { get; } =
    [
        // --- Futures (USA) ---
        ES,
        NQ,
        new() { Symbol = "YM", CmeProductId = 318, Description = "E-mini Dow Jones", Exchange = "CBOT", TickSize = 1m, TicksPerRow = 5, ReferencePrice = 44000m },
        new() { Symbol = "RTY", CmeProductId = 8314, Description = "E-mini Russell 2000", Exchange = "CME", TickSize = 0.1m, TicksPerRow = 5, ReferencePrice = 2300m },
        new()
        {
            Symbol = "CL", CmeProductId = 425, Description = "Ropa WTI", Exchange = "NYMEX", TickSize = 0.01m, TicksPerRow = 5, ReferencePrice = 70m,
            DayStart = new(9, 0), DayEnd = new(14, 30), NightStart = new(18, 0), NightEnd = new(9, 0),
        },
        new()
        {
            Symbol = "GC", CmeProductId = 437, Description = "Złoto", Exchange = "COMEX", TickSize = 0.1m, TicksPerRow = 10, ReferencePrice = 2600m,
            DayStart = new(8, 20), DayEnd = new(13, 30), NightStart = new(18, 0), NightEnd = new(8, 20),
        },
        new()
        {
            Symbol = "6E", CmeProductId = 58, Description = "Euro FX", IbSymbol = "EUR", TradingClass = "6E", Exchange = "CME",
            TickSize = 0.00005m, TicksPerRow = 5, ReferencePrice = 1.08m,
            DayStart = new(8, 20), DayEnd = new(15, 0), NightStart = new(18, 0), NightEnd = new(8, 20),
        },

        // --- Futures (Europa, czas Frankfurtu) ---
        new()
        {
            Symbol = "FDAX", Description = "DAX futures", IbSymbol = "DAX", TradingClass = "FDAX", Exchange = "EUREX", Currency = "EUR",
            TickSize = 1m, TicksPerRow = 5, ReferencePrice = 24000m, TimeZoneId = Berlin,
            DayStart = new(9, 0), DayEnd = new(17, 30), NightStart = new(17, 30), NightEnd = new(9, 0),
        },
        new()
        {
            Symbol = "FESX", Description = "Euro Stoxx 50 futures", IbSymbol = "ESTX50", TradingClass = "FESX", Exchange = "EUREX", Currency = "EUR",
            TickSize = 1m, TicksPerRow = 2, ReferencePrice = 5300m, TimeZoneId = Berlin,
            DayStart = new(9, 0), DayEnd = new(17, 30), NightStart = new(17, 30), NightEnd = new(9, 0),
        },

        // --- Akcje i ETF (sesja nocna = handel po zamknięciu i przed otwarciem) ---
        new()
        {
            Symbol = "SPY", Description = "SPDR S&P 500 ETF", Type = InstrumentType.Stock, Exchange = "SMART", PrimaryExchange = "ARCA",
            TickSize = 0.01m, TicksPerRow = 10, ReferencePrice = 600m, NightStart = new(16, 0), NightEnd = new(9, 30),
        },
        new()
        {
            Symbol = "QQQ", Description = "Invesco QQQ (Nasdaq 100 ETF)", Type = InstrumentType.Stock, Exchange = "SMART", PrimaryExchange = "NASDAQ",
            TickSize = 0.01m, TicksPerRow = 10, ReferencePrice = 520m, NightStart = new(16, 0), NightEnd = new(9, 30),
        },
        new()
        {
            Symbol = "AAPL", Description = "Apple", Type = InstrumentType.Stock, Exchange = "SMART", PrimaryExchange = "NASDAQ",
            TickSize = 0.01m, TicksPerRow = 5, ReferencePrice = 230m, NightStart = new(16, 0), NightEnd = new(9, 30),
        },

        // --- Indeksy (tylko sesja główna) ---
        new()
        {
            Symbol = "SPX", Description = "S&P 500 (indeks)", Type = InstrumentType.Index, Exchange = "CBOE",
            TickSize = 0.01m, TicksPerRow = 50, ReferencePrice = 6000m, HasNightSession = false,
        },
        new()
        {
            Symbol = "NDX", Description = "Nasdaq 100 (indeks)", Type = InstrumentType.Index, Exchange = "NASDAQ",
            TickSize = 0.01m, TicksPerRow = 100, ReferencePrice = 21000m, HasNightSession = false,
        },
        new()
        {
            Symbol = "DAX", Description = "DAX (indeks)", Type = InstrumentType.Index, Exchange = "EUREX", Currency = "EUR",
            TickSize = 0.01m, TicksPerRow = 200, ReferencePrice = 24000m, TimeZoneId = Berlin,
            DayStart = new(9, 0), DayEnd = new(17, 30), HasNightSession = false,
        },
    ];

    /// <summary>Wszystkie wbudowane instrumenty (dla zgodności z wcześniejszym kodem).</summary>
    public static IReadOnlyList<Instrument> All => BuiltIn;

    /// <summary>Kod produktu CME wbudowanego instrumentu o tym symbolu (0 = nieznany).</summary>
    public static int DefaultCmeProductId(string symbol) =>
        BuiltIn.FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.CmeProductId ?? 0;

    /// <summary>Symbol domyślnego instrumentu „rynku szerokiego” (indeks S&amp;P 500).</summary>
    public const string DefaultBroadMarketSymbol = "SPX";

    /// <summary>
    /// Instrument o podanym symbolu: z listy użytkownika, a gdy go tam nie ma – z listy wbudowanej
    /// (np. SPX działa jako rynek szeroki także po usunięciu go z listy instrumentów). Null = nieznany symbol.
    /// </summary>
    public static Instrument? Find(IEnumerable<Instrument> instruments, string symbol) =>
        instruments.FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
        ?? BuiltIn.FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

    private static Instrument CboeIndex(string symbol, string description, decimal referencePrice) => new()
    {
        Symbol = symbol, Description = description, Type = InstrumentType.Index, Exchange = "CBOE",
        TickSize = 0.01m, TicksPerRow = 10, ReferencePrice = referencePrice, HasNightSession = false,
    };

    /// <summary>
    /// Indeksy pobierane zawsze w tle do osobnych tabel analitycznych (<c>spx_bars</c>, <c>vix_bars</c>…) – dane
    /// do analizy rynku poza aplikacją. Nie są na liście instrumentów użytkownika.
    /// </summary>
    public static IReadOnlyList<AnalysisIndex> AnalysisIndices { get; } =
    [
        new(BuiltIn.First(i => i.Symbol == DefaultBroadMarketSymbol), Intraday: true),
        new(CboeIndex("VIX", "CBOE Volatility Index", 18m), Intraday: true),
        new(CboeIndex("VVIX", "CBOE VVIX Index", 95m), Intraday: true),
        new(CboeIndex("VIX9D", "CBOE S&P 500 9-Day Volatility Index", 17m), Intraday: false),
        new(CboeIndex("VIX3M", "CBOE S&P 500 3-Month Volatility Index", 20m), Intraday: false),
        new(CboeIndex("VIX6M", "CBOE S&P 500 6-Month Volatility Index", 22m), Intraday: false),
        new(CboeIndex("SKEW", "CBOE SKEW Index", 140m), Intraday: true),
    ];
}

/// <summary>
/// Indeks do analizy rynku: świece dzienne, a przy <paramref name="Intraday"/> także 30 min (sesja kasowa),
/// kopiowane do tabeli <see cref="TableName"/>.
/// </summary>
public sealed record AnalysisIndex(Instrument Instrument, bool Intraday)
{
    /// <summary>Nazwa tabeli w bazie, np. vix9d_bars.</summary>
    public string TableName => Instrument.Symbol.ToLowerInvariant() + "_bars";
}

/// <summary>Formatowanie cen z liczbą miejsc po przecinku dopasowaną do wielkości ticka.</summary>
public static class PriceFormat
{
    /// <summary>Liczba miejsc po przecinku ticka (najmniej 2), np. 0.25 → 2, 0.00005 → 5.</summary>
    public static int DecimalsFor(decimal tickSize)
    {
        var normalized = tickSize / 1.000000000000000000000000000000000m; // usuwa końcowe zera (0.250 → 0.25)
        var decimals = (decimal.GetBits(normalized)[3] >> 16) & 0xFF;      // skala liczby = miejsca po przecinku
        return Math.Max(2, decimals);
    }

    /// <summary>Wzorzec formatu dla danej wielkości ticka, np. "0.00" albo "0.00000".</summary>
    public static string PatternFor(decimal tickSize) => "0." + new string('0', DecimalsFor(tickSize));

    /// <summary>Cena jako tekst z kropką dziesiętną i liczbą miejsc wynikającą z ticka.</summary>
    public static string Format(decimal price, decimal tickSize) =>
        price.ToString(PatternFor(tickSize), CultureInfo.InvariantCulture);
}
