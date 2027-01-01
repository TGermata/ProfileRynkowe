using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarketProfile.Core;
using MarketProfile.DataFeed.IB;

namespace MarketProfile.App.Settings;

/// <summary>
/// Ustawienia aplikacji zapisywane do pliku settings.json (w %AppData%\MarketProfile).
/// Godziny przechowujemy jako tekst "HH:mm", żeby plik był czytelny i łatwy do ręcznej edycji.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Symbol wybranego instrumentu (klucz z listy <see cref="Instruments"/>).</summary>
    public string InstrumentSymbol { get; init; } = "ES";

    /// <summary>
    /// Lista instrumentów do wyboru – każdy z własnymi godzinami sesji, strefą czasową i wielkością ticka.
    /// Przy pierwszym uruchomieniu wypełniana gotową listą popularnych instrumentów (patrz <see cref="WithInstrumentsInitialized"/>).
    /// </summary>
    public List<Instrument> Instruments { get; init; } = [];

    // --- Przestarzałe: wspólne godziny sesji z wcześniejszych wersji (czas Nowego Jorku).
    //     Czytane tylko ze starego pliku – jednorazowo przenoszone do ES i NQ, potem czyszczone i już nie zapisywane
    //     (godziny sesji są przy instrumencie). ---
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DaySessionStart { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DaySessionEnd { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NightSessionStart { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NightSessionEnd { get; init; }

    /// <summary>Wysokość wiersza TPO w tickach.</summary>
    public int TicksPerRow { get; init; } = 4;

    /// <summary>Długość okresu TPO w minutach.</summary>
    public int TpoMinutes { get; init; } = 30;

    /// <summary>Procent TPO w obszarze wartości (Value Area).</summary>
    public int ValueAreaPercent { get; init; } = 70;

    /// <summary>Liczba pierwszych okresów TPO tworzących Initial Balance (standardowo 2 = pierwsza godzina przy 30 min).</summary>
    public int InitialBalancePeriods { get; init; } = 2;

    /// <summary>Reguła wyboru POC, gdy dwa wiersze mają tyle samo TPO i są równo oddalone od środka profilu.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PocTieBreak>))]
    public PocTieBreak PocTieBreak { get; init; } = PocTieBreak.MoreTpoSide;

    /// <summary>Ile dni historii pobierać przy starcie.</summary>
    public int HistoryDays { get; init; } = 3;

    /// <summary>Przyspieszenie czasu w symulatorze (60 = 1 s rzeczywista to 1 minuta).</summary>
    public double SimulatorSpeed { get; init; } = 60;

    /// <summary>
    /// Ostatnio ustawiony początek symulacji – "yyyy-MM-dd HH:mm", czas Nowego Jorku
    /// (pusty = zostanie zaproponowany na podstawie danych w bazie).
    /// </summary>
    public string SimStart { get; init; } = string.Empty;

    /// <summary>Ostatnio ustawiona prędkość symulacji (60 = 1 s to 1 minuta danych).</summary>
    public double SimSpeed { get; init; } = 60;

    /// <summary>
    /// Czas końca symulacji – "yyyy-MM-dd HH:mm" w strefie instrumentu. Pusty = odtwarzanie bez ograniczeń
    /// (do końca danych w bazie). Po dojściu do tego momentu symulacja się wstrzymuje.
    /// </summary>
    public string SimEnd { get; init; } = string.Empty;

    /// <summary>
    /// Dokładny moment (format ISO 8601 „o”), w którym symulację wstrzymano przy przejściu do trybu „Na żywo” –
    /// po powrocie do symulacji wykres wraca do tego miejsca (w pauzie). Pusty = brak zapamiętanego punktu.
    /// </summary>
    public string SimResumeAt { get; init; } = string.Empty;

    /// <summary>Instrument, którego dotyczy <see cref="SimResumeAt"/>.</summary>
    public string SimResumeSymbol { get; init; } = string.Empty;

    /// <summary>
    /// Czy <see cref="SimResumeAt"/> to wczytana symulacja (true – powrót wczytuje ją od tego momentu, w pauzie),
    /// czy tylko podgląd na wybraną chwilę (false – powrót pokazuje podgląd).
    /// </summary>
    public bool SimResumeLoaded { get; init; } = true;

    /// <summary>Program zamknięto w trybie symulacji – przy następnym uruchomieniu startuje w symulacji od <see cref="SimResumeAt"/>.</summary>
    public bool StartInSimulation { get; init; }

    /// <summary>Moment z <see cref="SimResumeAt"/>, jeśli jest zapisany poprawnie.</summary>
    public DateTimeOffset? ParseSimResumeAt() =>
        DateTimeOffset.TryParseExact(SimResumeAt, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;

    // --- Interactive Brokers ---

    /// <summary>Źródło danych w trybie „Na żywo”: generator losowych cen albo Interactive Brokers.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LiveSourceKind>))]
    public LiveSourceKind LiveSource { get; init; } = LiveSourceKind.Generator;

    /// <summary>
    /// Ścieżka do biblioteki klienta TWS API: plik CSharpAPI.dll albo folder, w którym go szukamy
    /// (puste = wyszukiwanie automatyczne, np. folder „TWS API” obok aplikacji).
    /// </summary>
    public string IbApiPath { get; init; } = string.Empty;

    /// <summary>Adres komputera z TWS / IB Gateway.</summary>
    public string IbHost { get; init; } = "127.0.0.1";

    /// <summary>Port API TWS (7497 – konto demo, 7496 – rzeczywiste, 4002/4001 – IB Gateway).</summary>
    public int IbPort { get; init; } = 7497;

    /// <summary>Identyfikator klienta API.</summary>
    public int IbClientId { get; init; } = 1;

    /// <summary>
    /// Przestarzałe: wspólny miesiąc kontraktu – czytany tylko ze starego pliku, przenoszony do ES i NQ (teraz jest
    /// przy instrumencie), potem czyszczony i już nie zapisywany.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IbContractMonth { get; init; }

    /// <summary>Rodzaj danych z IB: na żywo (wymaga subskrypcji) / opóźnione / opóźnione zamrożone.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<IbDataType>))]
    public IbDataType IbDataType { get; init; } = IbDataType.Delayed;

    /// <summary>
    /// IBKR Web API: przejmij sesję brokerską, gdy ten sam użytkownik jest zalogowany gdzie indziej (np. w TWS – zostanie rozłączony).
    /// Klucze OAuth NIE są w ustawieniach – są zaszyfrowane w osobnym pliku (IbWebCredentialStore).
    /// </summary>
    public bool IbWebApiCompete { get; init; }

    /// <summary>Czy źródłem danych jest Interactive Brokers (przez TWS API albo Web API).</summary>
    [JsonIgnore]
    public bool UsesInteractiveBrokers => LiveSource is LiveSourceKind.InteractiveBrokers or LiveSourceKind.InteractiveBrokersWebApi;

    /// <summary>Parametry połączenia z IB w postaci używanej przez źródło danych.</summary>
    public IbConnectionSettings ToIbSettings() => new()
    {
        Host = IbHost,
        Port = IbPort,
        ClientId = IbClientId,
        DataType = IbDataType,
        UseWebApi = LiveSource == LiveSourceKind.InteractiveBrokersWebApi,
        WebApiCompete = IbWebApiCompete,
    };

    /// <summary>Czy zapisywać dane od brokera (ticki i świece) w lokalnej bazie do późniejszych symulacji.</summary>
    public bool RecordToDatabase { get; init; } = true;

    /// <summary>Domyślny folder dziennika zdarzeń i błędów: %AppData%\MarketProfile\logs.</summary>
    public static string DefaultLogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarketProfile", "logs");

    /// <summary>Folder dziennika zdarzeń i błędów (pliki app-RRRR-MM-DD.log); pusty – <see cref="DefaultLogDirectory"/>.</summary>
    public string LogDirectory { get; init; } = DefaultLogDirectory;

    /// <summary>Folder dziennika do użycia (pusty w ustawieniach = domyślny).</summary>
    [JsonIgnore]
    public string EffectiveLogDirectory => string.IsNullOrWhiteSpace(LogDirectory) ? DefaultLogDirectory : LogDirectory.Trim();

    /// <summary>
    /// Ile dni historii (świece 1-min) trzymać w bazie dla instrumentów z zaznaczonym „Pobieraj dane”.
    /// Brakujące dni są pobierane w tle po połączeniu z brokerem.
    /// </summary>
    public int BackgroundHistoryDays { get; init; } = 20;

    /// <summary>
    /// Ile ostatnich dni kompletnych ticków (każda transakcja) pobierać w tle dla instrumentów z „Pobieraj dane”
    /// – symulacja odtwarza wtedy rynek dokładnie tak, jak wyglądał. 0 = tylko świece 1-min.
    /// Pobieranie ticków jest powolne (limity zapytań IB: ok. 40 min na dzień handlowy ES).
    /// </summary>
    public int BackgroundTickDays { get; init; } = 5;

    /// <summary>
    /// Ile dni ticków trzymać w bazie (wszystkich instrumentów; 0 = bez limitu). Starsze ticki są usuwane przy starcie
    /// i po zmianie ustawienia – minuty bez zapisanej świecy dostają świecę z tych ticków, więc profile się nie zmieniają.
    /// Nie mniej niż <see cref="BackgroundTickDays"/> (inaczej pobieranie w tle ściągałoby usunięte ticki od nowa).
    /// </summary>
    public int TickRetentionDays { get; init; }

    /// <summary>Czy pokazywać na wykresie wskaźnik tempa budowania TPO (ze wskazówką).</summary>
    public bool TempoGauge { get; init; } = true;

    /// <summary>Położenie wskaźnika tempa na wykresie.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TempoGaugePosition>))]
    public TempoGaugePosition TempoGaugePosition { get; init; } = TempoGaugePosition.UnderTimer;

    /// <summary>Czy pokazywać linię z tempem (wartość, stan, ostatnie zatrzymanie) w pasku na dole okna.</summary>
    public bool TempoInStatusBar { get; init; } = true;

    /// <summary>
    /// Czy pokazywać w polu informacji postęp pobierania w tle (doba, procent, komplet dni ticków).
    /// Domyślnie nie – pole informacji pokazuje tylko problemy (błąd pobierania – zawsze).
    /// </summary>
    public bool ShowDownloadProgress { get; init; }

    /// <summary>Rozmiar kontrolek pasków (narzędzia i symulacja): małe / normalne / duże.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ControlSize>))]
    public ControlSize ControlSize { get; init; } = ControlSize.Normal;

    /// <summary>Kursor z liniami ceny i czasu na wykresie TPO (panel narzędzi, klawisz C).</summary>
    public bool ShowCrosshair { get; init; }

    /// <summary>Linijka – pomiar punktów i ceny między dwoma punktami wykresu TPO (panel narzędzi, klawisz R).</summary>
    public bool ShowRuler { get; init; }

    /// <summary>Położenie panelu narzędzi na wykresie TPO (od lewego górnego rogu wykresu).</summary>
    public double ToolPanelLeft { get; init; } = 12;

    /// <summary>Położenie panelu narzędzi na wykresie TPO – odległość od góry wykresu.</summary>
    public double ToolPanelTop { get; init; } = 48;

    /// <summary>Czy panel narzędzi jest zwinięty (widać tylko jego nagłówek).</summary>
    public bool ToolPanelCollapsed { get; init; }

    /// <summary>Opisy analizy na profilach dziennych (menu „Wyświetlanie” nad wykresem TPO).</summary>
    public ChartNotesStyle Notes { get; init; } = new();

    /// <summary>Alarmy dźwiękowe poziomów cenowych (menu „Wyświetlanie”).</summary>
    public PriceAlertsSettings PriceAlerts { get; init; } = new();

    /// <summary>Handel na wirtualnym koncie w symulatorze.</summary>
    public TradingSettings Trading { get; init; } = new();

    /// <summary>Położenie menu „Wyświetlanie” na wykresie TPO.</summary>
    public double DisplayPanelLeft { get; init; } = 12;

    /// <summary>Położenie menu „Wyświetlanie” – odległość od góry wykresu.</summary>
    public double DisplayPanelTop { get; init; } = 96;

    /// <summary>Czy menu „Wyświetlanie” jest zwinięte (domyślnie tak – nie zasłania wykresu).</summary>
    public bool DisplayPanelCollapsed { get; init; } = true;

    /// <summary>Wybrana zakładka menu „Wyświetlanie” (0 Profil, 1 Opisy, 2 Poziomy, 3 Alarmy, 4 Kalendarz).</summary>
    public int DisplayPanelTab { get; init; }

    /// <summary>Tabela „Parametry profili”: pokazuj tylko profile sesji dziennych (najważniejsze w analizie).</summary>
    public bool ProfileStatsDayOnly { get; init; } = true;

    /// <summary>Symulacja: karta „Otwarcie” przy nowym profilu (inwentarz, położenie otwarcia, GAP…).</summary>
    public bool ShowOpeningCard { get; init; } = true;

    /// <summary>
    /// Karta „Otwarcie”: inwentarz jest istotny (strzałka kierunku korekty), gdy |Open − SETTLE poprz. dnia| wynosi co najmniej
    /// tyle procent zakresu (High − Low) poprzedniego dnia; mniejszy odstęp – bez znaczenia.
    /// </summary>
    public int InventorySignificantPercent { get; init; } = 15;

    /// <summary>Położenie karty „Otwarcie” na wykresie TPO.</summary>
    public double OpeningPanelLeft { get; init; } = 12;

    /// <summary>Położenie karty „Otwarcie” – odległość od góry wykresu.</summary>
    public double OpeningPanelTop { get; init; } = 150;

    /// <summary>Czy kody produktów CME (do pobierania SETTLE) zostały już uzupełnione w zapisanej liście instrumentów.</summary>
    public bool CmeDefaultsApplied { get; init; }

    /// <summary>Czy poprzedni (bledszy) domyślny wygląd równych poziomów został już zamieniony na obecny.</summary>
    public bool RoundLevelDefaultsApplied { get; init; }

    /// <summary>Czy opisy poziomów W/M i zapisanych linii WEAK_… zostały już jednorazowo przestawione na lewo.</summary>
    public bool LevelLabelsLeftApplied { get; init; }

    /// <summary>Skala pasków dla <see cref="ControlSize"/>.</summary>
    [JsonIgnore]
    public double ControlScale => ControlSize switch
    {
        ControlSize.Small => 0.85,
        ControlSize.Large => 1.2,
        _ => 1.0,
    };

    /// <summary>
    /// Czy wykonano jednorazowe zaznaczenie „Pobieraj dane” dla ES i NQ w ustawieniach zapisanych przez
    /// wcześniejsze wersje (wtedy tej opcji nie było).
    /// </summary>
    public bool DownloadDefaultsApplied { get; init; }

    /// <summary>Instrumenty, których historia jest pobierana w tle.</summary>
    [JsonIgnore]
    public IReadOnlyList<Instrument> DownloadInstruments => Instruments.Where(i => i.DownloadData).ToList();

    /// <summary>
    /// Czy zmiana ustawień wymaga ponownego uruchomienia pobierania w tle
    /// (inne instrumenty, liczba dni albo parametry połączenia z brokerem).
    /// </summary>
    public bool RequiresDownloadRestart(AppSettings other) =>
        NeedsCashSeries != other.NeedsCashSeries ||
        BackgroundHistoryDays != other.BackgroundHistoryDays || BackgroundTickDays != other.BackgroundTickDays ||
        RecordToDatabase != other.RecordToDatabase ||
        LiveSource != other.LiveSource || IbApiPath != other.IbApiPath || IbHost != other.IbHost ||
        IbPort != other.IbPort || IbClientId != other.IbClientId || IbDataType != other.IbDataType ||
        IbWebApiCompete != other.IbWebApiCompete ||
        !DownloadInstruments.SequenceEqual(other.DownloadInstruments) ||
        !Equals(BroadMarketInstrument, other.BroadMarketInstrument);

    /// <summary>
    /// Czy pobierać z IB serie świec D/W/M „tylko sesja kasowa” (kontrakty terminowe): potrzebne wykresowi D/W/M
    /// w trybie „Kasowa” albo średnim na wykresie TPO liczonym z sesji kasowej.
    /// </summary>
    [JsonIgnore]
    public bool NeedsCashSeries => CandleChart.CashSessionOnly || (TpoAverages.Enabled && !TpoAverages.IncludeNightSession) ||
                                   PeriodLevels.Enabled;

    /// <summary>Ile dni danych testowych generować do bazy.</summary>
    public int TestDataDays { get; init; } = 5;

    /// <summary>
    /// Ile ostatnich profili ma się mieścić na ekranie (szerokość liter jest dopasowywana automatycznie).
    /// Aplikacja pobiera też tyle historii, ile potrzeba na tę liczbę profili.
    /// </summary>
    public int ProfilesOnScreen { get; init; } = 6;

    /// <summary>Nazwy sesji, których profile są ukryte (np. "Nocna").</summary>
    public List<string> HiddenSessions { get; init; } = [];

    /// <summary>Dla których profili rysować profil wolumenowy.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<VolumeProfileMode>))]
    public VolumeProfileMode VolumeProfile { get; init; } = VolumeProfileMode.Current;

    /// <summary>Rodzaj profilu wolumenowego: tradycyjny (wolumen całkowity) albo różnicowy (delta kupno − sprzedaż).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<VolumeDisplayKind>))]
    public VolumeDisplayKind VolumeDisplay { get; init; } = VolumeDisplayKind.Total;

    /// <summary>Wygląd profilu wolumenowego (odległość, długość, kierunek, kolory).</summary>
    public VolumeProfileStyle VolumeStyle { get; init; } = new();

    /// <summary>Profil wolumenowy aktualnie budowanego słupka TPO (bieżącego okresu).</summary>
    public PeriodVolumeStyle PeriodVolume { get; init; } = new();

    /// <summary>Liczby wolumenu przy słupkach profili wolumenowych.</summary>
    public VolumeLabelStyle VolumeLabels { get; init; } = new();

    /// <summary>Schemat kolorów profili sesji dziennej.</summary>
    public SessionColorScheme DayColors { get; init; } = SessionColorScheme.DefaultDay;

    /// <summary>Schemat kolorów profili sesji nocnej.</summary>
    public SessionColorScheme NightColors { get; init; } = SessionColorScheme.DefaultNight;

    /// <summary>Czy pokazywać na profilach pasek Initial Balance.</summary>
    public bool ShowInitialBalance { get; init; } = true;

    /// <summary>Czy pokazywać na profilach POC (ramka wiersza, wyróżnione litery, wartość w nagłówku).</summary>
    public bool ShowPoc { get; init; } = true;

    /// <summary>Dzień tygodnia w nagłówku profilu (np. „Dzienna pt 13.11”).</summary>
    public bool ShowWeekday { get; init; } = true;

    /// <summary>Liczba TPO (liter) w nagłówku profilu (np. „TPO 43”).</summary>
    public bool ShowTpoCount { get; init; } = true;

    /// <summary>Strzałki początku (otwarcia) i końca (zamknięcia) rysowania profilu.</summary>
    public ProfileArrowsStyle Arrows { get; init; } = new();

    /// <summary>Kreska połowy zakończonego okresu TPO w trybie Split (włączenie, kolor, grubość).</summary>
    public SplitMidlineStyle SplitMidline { get; init; } = new();

    /// <summary>Linia HalfBack – połowa wysokości profilu (włączenie, styl linii, kolor, grubość, krycie).</summary>
    public HalfBackStyle HalfBack { get; init; } = new();

    /// <summary>Równe poziomy (wielokrotności kroku instrumentu, np. 100) na wykresie TPO.</summary>
    public RoundLevelsStyle RoundLevels { get; init; } = new();

    /// <summary>Pasek oczekiwanego ruchu dziennego VIX/16 na wykresie TPO (włączenie, wygląd, położenie).</summary>
    public VixRangeStyle VixRange { get; init; } = new();

    /// <summary>Linie cen profilu (HIGH / LOW / POC) dodawane z menu podręcznego profilu (kolor, grubość).</summary>
    public ProfileLevelLinesStyle ProfileLevelLines { get; init; } = new();

    /// <summary>Kolor nowych linii poziomów profilu danej sesji.</summary>
    public string ProfileLineColor(string sessionName) => SessionNames.IsDay(sessionName)
        ? ProfileLevelLines.Color
        : ProfileLevelLines.NightColor ?? NightColors.LetterColor;

    /// <summary>Słabe poziomy (WEAK_HIGH / WEAK_LOW / WEAK_PROFILE) – przełączniki z menu „Wyświetlanie”.</summary>
    public WeakLevelsSettings WeakLevels { get; init; } = new();

    /// <summary>Podświetlenie tła profilu wybranego w tabeli „Parametry profili” (kolor, krycie).</summary>
    public ProfileHighlightStyle SelectedProfileHighlight { get; init; } = new();

    /// <summary>Zegar bieżącego okresu TPO na wykresie (położenie, czcionka, kolor).</summary>
    public PeriodTimerStyle PeriodTimer { get; init; } = new();

    /// <summary>Wykres D/W/M: rodzaj prezentacji, kolory, wolumen i średnie kroczące.</summary>
    public CandleChartStyle CandleChart { get; init; } = new();

    /// <summary>Średnie dzienne (wartości „na dziś”) jako linie na wykresie TPO.</summary>
    public TpoAveragesStyle TpoAverages { get; init; } = new();

    /// <summary>Poziomy HIGH / LOW poprzedniego tygodnia i miesiąca (sesja kasowa) jako linie na wykresie TPO.</summary>
    public PeriodLevelsSettings PeriodLevels { get; init; } = new();

    /// <summary>Kalendarz wydarzeń rynku USA: źródła (FRED, ICS), synchronizacja, pas na wykresie TPO, alarm.</summary>
    public CalendarSettings Calendar { get; init; } = new();

    /// <summary>Zakładka „Fundamenty”: kontakt dla SEC EDGAR i obserwowane spółki.</summary>
    public FundamentalsSettings Fundamentals { get; init; } = new();

    /// <summary>Zakładka „Szeroki rynek”: dzienny wykres rynku szerokiego (SPX) – kolory świec i średnie kroczące.</summary>
    public BroadMarketChartStyle BroadMarketChart { get; init; } = new();

    /// <summary>
    /// Symbol „rynku szerokiego” (domyślnie SPX) – na wykresie D/W/M można przełączyć się z instrumentu na ten
    /// instrument; jego świece D/W/M są pobierane w tle i zapisywane w bazie (do analiz).
    /// </summary>
    public string BroadMarketSymbol { get; init; } = Instrument.DefaultBroadMarketSymbol;

    /// <summary>Czy pokazywać na dole zakładki „Szeroki rynek” pasek 11 sektorów S&amp;P 500 (waga i zmiana od otwarcia sesji kasowej).</summary>
    public bool ShowSectorStrip { get; init; } = true;

    /// <summary>
    /// Wagi sektorów w S&amp;P 500 (%) – wpisywane w Ustawieniach → Szeroki rynek wg comiesięcznych danych S&amp;P
    /// (spglobal.com); kolejność kafelków na pasku wynika z wag.
    /// </summary>
    public IReadOnlyList<SectorWeight> SectorWeights { get; init; } = SectorPerformance.DefaultWeights;

    /// <summary>Data zestawienia S&amp;P, z którego pochodzą wagi (po <see cref="SectorPerformance.WeightsMaxAgeDays"/> dniach – ostrzeżenie).</summary>
    public DateOnly SectorWeightsDate { get; init; } = SectorPerformance.DefaultWeightsDate;

    /// <summary>Instrument rynku szerokiego (z listy, a gdy go tam nie ma – z listy wbudowanej); null = nieznany symbol.</summary>
    [JsonIgnore]
    public Instrument? BroadMarketInstrument => Instrument.Find(Instruments, BroadMarketSymbol);

    /// <summary>
    /// Czy zmiana ustawień wymaga przebudowania profili od nowa (np. inna wysokość wiersza albo godziny sesji).
    /// Zmiany samego wyglądu (kolory, profil wolumenowy) nie wymagają restartu pobierania danych.
    /// </summary>
    public bool RequiresRebuild(AppSettings other) =>
        InstrumentSymbol != other.InstrumentSymbol ||
        // Zmieniono definicję wybranego instrumentu (sesje, tick...); „Pobieraj dane” i koszty handlu nie przebudowują profili.
        !Equals(ForProfiles(Instrument), ForProfiles(other.Instrument)) ||
        TicksPerRow != other.TicksPerRow || TpoMinutes != other.TpoMinutes ||
        InitialBalancePeriods != other.InitialBalancePeriods || PocTieBreak != other.PocTieBreak ||
        ValueAreaPercent != other.ValueAreaPercent || HistoryDays != other.HistoryDays ||
        SimulatorSpeed != other.SimulatorSpeed || RecordToDatabase != other.RecordToDatabase ||
        LiveSource != other.LiveSource || IbApiPath != other.IbApiPath || IbHost != other.IbHost ||
        IbPort != other.IbPort || IbClientId != other.IbClientId || IbDataType != other.IbDataType ||
        IbWebApiCompete != other.IbWebApiCompete;

    private static Instrument ForProfiles(Instrument i) =>
        i with { DownloadData = false, PointValue = null, Commission = 0, SlippageTicks = 0 };

    /// <summary>
    /// Ile dni historii trzeba wczytać, żeby było co najmniej <see cref="ProfilesOnScreen"/> profili:
    /// liczba dni handlowych (profile ÷ widoczne sesje na dzień) przeliczona na dni kalendarzowe
    /// z zapasem na weekendy. Nigdy mniej niż ustawienie „Historia (dni)”.
    /// </summary>
    public int RequiredHistoryDays()
    {
        var sessionsPerDay = Math.Max(1, Instrument.Sessions.Count(s => !HiddenSessions.Contains(s.Name)));
        var tradingDays = (int)Math.Ceiling(ProfilesOnScreen / (double)sessionsPerDay);
        var calendarDays = (int)Math.Ceiling(tradingDays * 7 / 5.0) + 1;
        return Math.Max(HistoryDays, calendarDays);
    }

    /// <summary>Strefa czasowa wybranego instrumentu – w niej podawane są godziny sesji i czas symulacji.</summary>
    [JsonIgnore]
    public TimeZoneInfo ExchangeTimeZone => Instrument.TimeZone;

    /// <summary>
    /// Zamienia tekst "yyyy-MM-dd HH:mm" (czas Nowego Jorku) na dokładny moment w czasie.
    /// </summary>
    public bool TryParseExchangeTime(string text, out DateTimeOffset time)
    {
        time = default;
        if (!DateTime.TryParseExact(text?.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return false;
        }

        var zone = ExchangeTimeZone;
        time = new DateTimeOffset(local, zone.GetUtcOffset(local));
        return true;
    }

    /// <summary>Wybrany instrument (z listy <see cref="Instruments"/>; gdy go nie ma – pierwszy z listy albo ES).</summary>
    [JsonIgnore]
    public Instrument Instrument =>
        Instruments.FirstOrDefault(i => i.Symbol == InstrumentSymbol) ?? Instruments.FirstOrDefault() ?? Instrument.ES;

    /// <summary>
    /// Uzupełnia pustą listę instrumentów gotową listą popularnych. Jednorazowo przenosi do ES i NQ
    /// dotychczasowe wspólne godziny sesji i miesiąc kontraktu, żeby wcześniejsze profile się nie zmieniły.
    /// </summary>
    public AppSettings WithInstrumentsInitialized()
    {
        if (Instruments.Count > 0)
        {
            return WithDownloadDefaults().WithCmeDefaults().WithRoundLevelDefaults().WithoutLegacySessionFields();
        }

        TimeOnly Parse(string? text, TimeOnly fallback) =>
            TimeOnly.TryParseExact(text?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : fallback;

        var instruments = Instrument.BuiltIn
            .Select(i => i.Symbol is "ES" or "NQ"
                ? i with
                {
                    DayStart = Parse(DaySessionStart, i.DayStart),
                    DayEnd = Parse(DaySessionEnd, i.DayEnd),
                    NightStart = Parse(NightSessionStart, i.NightStart),
                    NightEnd = Parse(NightSessionEnd, i.NightEnd),
                    ContractMonth = IbContractMonth ?? string.Empty,
                    TicksPerRow = 0, // ES/NQ korzystały dotąd ze wspólnej wysokości wiersza – zostaje bez zmian
                }
                : i)
            .ToList();

        return (this with { Instruments = instruments, DownloadDefaultsApplied = true, CmeDefaultsApplied = true, RoundLevelDefaultsApplied = true })
            .WithoutLegacySessionFields();
    }

    /// <summary>
    /// Czyści przestarzałe wspólne godziny sesji i miesiąc kontraktu – są już przeniesione do instrumentów, a puste
    /// nie trafiają do pliku (nie dublują ustawień instrumentów).
    /// </summary>
    private AppSettings WithoutLegacySessionFields() => this with
    {
        DaySessionStart = null,
        DaySessionEnd = null,
        NightSessionStart = null,
        NightSessionEnd = null,
        IbContractMonth = null,
    };

    /// <summary>Jednorazowo zamienia poprzedni domyślny wygląd równych poziomów na obecny; wygląd zmieniony ręcznie zostaje.</summary>
    private AppSettings WithRoundLevelDefaults()
    {
        if (RoundLevelDefaultsApplied)
        {
            return this;
        }

        var oldMinor = new RoundLevelLineStyle { Thickness = 1, Opacity = 45 };
        var oldMajor = RoundLevelsStyle.DefaultMajor with { Thickness = 3, Opacity = 85 };
        return this with
        {
            RoundLevels = RoundLevels with
            {
                Minor = RoundLevels.Minor == oldMinor ? new RoundLevelLineStyle() : RoundLevels.Minor,
                Major = RoundLevels.Major == oldMajor ? RoundLevelsStyle.DefaultMajor : RoundLevels.Major,
            },
            RoundLevelDefaultsApplied = true,
        };
    }

    /// <summary>Jednorazowo uzupełnia kody produktów CME wbudowanych instrumentów w liście z wcześniejszej wersji.</summary>
    private AppSettings WithCmeDefaults()
    {
        if (CmeDefaultsApplied)
        {
            return this;
        }

        var instruments = Instruments
            .Select(i => i.CmeProductId == 0 && i.Type == InstrumentType.Future
                ? i with { CmeProductId = Instrument.DefaultCmeProductId(i.Symbol) }
                : i)
            .ToList();
        return this with { Instruments = instruments, CmeDefaultsApplied = true };
    }

    /// <summary>
    /// Jednorazowo zaznacza „Pobieraj dane” dla ES i NQ w liście instrumentów zapisanej przez wcześniejszą wersję.
    /// </summary>
    private AppSettings WithDownloadDefaults()
    {
        if (DownloadDefaultsApplied)
        {
            return this;
        }

        var instruments = Instruments
            .Select(i => i.Symbol is "ES" or "NQ" ? i with { DownloadData = true } : i)
            .ToList();
        return this with { Instruments = instruments, DownloadDefaultsApplied = true };
    }

    /// <summary>
    /// Zamienia ustawienia aplikacji na ustawienia modelu profilu (warstwa Core nie zna pliku ustawień).
    /// </summary>
    public ProfileSettings ToProfileSettings() => new()
    {
        TickSize = Instrument.TickSize,
        TicksPerRow = Instrument.TicksPerRow > 0 ? Instrument.TicksPerRow : TicksPerRow,
        TimeZone = Instrument.TimeZone,
        TpoPeriod = TimeSpan.FromMinutes(TpoMinutes),
        ValueAreaPercent = ValueAreaPercent / 100m,
        InitialBalancePeriods = InitialBalancePeriods,
        PocTieBreak = PocTieBreak,
        Sessions = Instrument.Sessions, // godziny sesji (i strefa czasowa) są osobne dla każdego instrumentu
    };

    /// <summary>Zamienia tekst "HH:mm" na godzinę.</summary>
    public static TimeOnly ParseTime(string text) =>
        TimeOnly.ParseExact(text.Trim(), "HH:mm", CultureInfo.InvariantCulture);

    // --- Układ okien (praca na kilku monitorach) ---

    /// <summary>Położenie i rozmiar okna głównego przy ostatnim zamknięciu (null = domyślne – zmaksymalizowane).</summary>
    public WindowLayout? MainWindowLayout { get; init; }

    /// <summary>Zakładki przeniesione do osobnych okien – wracają na swoje miejsca przy kolejnym uruchomieniu.</summary>
    public List<WindowLayout> DetachedTabs { get; init; } = [];

    /// <summary>Zakładka wybrana w oknie głównym przy ostatnim zamknięciu (Tag zakładki, np. „volatility”; null – Profil TPO).</summary>
    public string? SelectedTabKey { get; init; }
}

/// <summary>
/// Położenie okna na pulpicie (współrzędne WPF, mogą wskazywać dowolny monitor) i jego stan.
/// </summary>
/// <param name="Key">Zakładka w osobnym oknie: "tpo", "candles" albo "volume" (dla okna głównego – "main").</param>
public sealed record WindowLayout(string Key, double Left, double Top, double Width, double Height, bool Maximized);

/// <summary>Rozmiar kontrolek pasków okna głównego.</summary>
public enum ControlSize
{
    Small,
    Normal,
    Large,
}

/// <summary>Tryb wyświetlania profilu wolumenowego.</summary>
public enum VolumeProfileMode
{
    /// <summary>Profil wolumenowy wyłączony.</summary>
    None,

    /// <summary>Tylko dla bieżącego (tworzonego na żywo) profilu.</summary>
    Current,

    /// <summary>Dla wszystkich profili.</summary>
    All,
}

/// <summary>Rodzaj profilu wolumenowego.</summary>
public enum VolumeDisplayKind
{
    /// <summary>Tradycyjny – wolumen całkowity w wierszu.</summary>
    Total,

    /// <summary>Różnicowy – delta: wolumen kupna − wolumen sprzedaży w wierszu.</summary>
    Delta,
}

/// <summary>Skala długości słupków profilu wolumenowego.</summary>
public enum VolumeScaleMode
{
    /// <summary>Liniowa – długość proporcjonalna do wolumenu.</summary>
    Linear,

    /// <summary>Pierwiastkowa – łagodnie spłaszcza duże wolumeny.</summary>
    SquareRoot,

    /// <summary>Logarytmiczna – mocno spłaszcza duże wolumeny, małe są lepiej widoczne.</summary>
    Logarithmic,
}

/// <summary>
/// Wygląd profilu wolumenowego.
/// </summary>
public sealed record VolumeProfileStyle
{
    /// <summary>Odległość (w pikselach) między literami TPO a profilem wolumenowym.</summary>
    public int Gap { get; init; } = 6;

    /// <summary>Długość najdłuższego słupka (w pikselach) – słupek wiersza z największym wolumenem.</summary>
    public int Width { get; init; } = 70;

    /// <summary>
    /// Profil odwrócony: słupki rosną od prawej krawędzi w stronę liter TPO
    /// (zamiast od liter w prawo).
    /// </summary>
    public bool Mirrored { get; init; }

    /// <summary>Kolor słupków wolumenu (#RRGGBB).</summary>
    public string BarColor { get; init; } = "#5A6E8C";

    /// <summary>Kolor słupka VPOC – wiersza z największym wolumenem (#RRGGBB).</summary>
    public string VpocColor { get; init; } = "#FF9E40";

    /// <summary>Profil różnicowy: kolor przewagi kupna (delta dodatnia).</summary>
    public string DeltaBuyColor { get; init; } = "#26A69A";

    /// <summary>Profil różnicowy: kolor przewagi sprzedaży (delta ujemna).</summary>
    public string DeltaSellColor { get; init; } = "#EF5350";

    /// <summary>Krycie słupków w procentach (100 = pełny kolor, mniej = przezroczyste).</summary>
    public int Opacity { get; init; } = 60;

    /// <summary>Skala długości słupków (liniowa, pierwiastkowa, logarytmiczna).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<VolumeScaleMode>))]
    public VolumeScaleMode Scale { get; init; } = VolumeScaleMode.Linear;

    /// <summary>
    /// Limit w procentach największego wolumenu: wolumen powyżej limitu jest rysowany jako słupek
    /// o pełnej długości (obcięty). 100 = bez limitu. Np. 60 – słupki skalowane do 60% maksimum,
    /// dzięki czemu kilka bardzo dużych wolumenów nie "spłaszcza" reszty profilu.
    /// </summary>
    public int CapPercent { get; init; } = 100;
}

/// <summary>
/// Profil wolumenowy aktualnie budowanego słupka TPO (bieżącego okresu, np. 30 min).
/// Rysowany przy ostatnim widocznym profilu: w trybie Split tuż obok kolumny bieżącego słupka,
/// w trybie zwykłym – między literami TPO a profilem wolumenowym całej sesji.
/// </summary>
public sealed record PeriodVolumeStyle
{
    /// <summary>Czy rysować profil wolumenowy bieżącego słupka.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Odstęp (px) od liter TPO (strzałki zamknięcia) do profilu wolumenowego bieżącego słupka.</summary>
    public int GapFromTpo { get; init; } = 6;

    /// <summary>Odstęp (px) między profilem bieżącego słupka a profilem wolumenowym całej sesji.</summary>
    public int GapToSessionVolume { get; init; } = 10;

    /// <summary>Długość najdłuższego słupka (px).</summary>
    public int Width { get; init; } = 40;

    /// <summary>Kolor słupków (#RRGGBB).</summary>
    public string BarColor { get; init; } = "#4FC3F7";

    /// <summary>Krycie słupków (%).</summary>
    public int Opacity { get; init; } = 60;

    /// <summary>Skala długości słupków (względem poprzednich słupków albo własnego maksimum).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PeriodVolumeScaleMode>))]
    public PeriodVolumeScaleMode ScaleMode { get; init; } = PeriodVolumeScaleMode.Reference;

    /// <summary>Z ilu ostatnich zakończonych słupków tej samej sesji liczyć skalę odniesienia (mediana).</summary>
    public int ReferencePeriods { get; init; } = 10;
}

/// <summary>Skala profilu wolumenowego bieżącego słupka TPO.</summary>
public enum PeriodVolumeScaleMode
{
    /// <summary>
    /// Względem poprzednich słupków: pełna długość = typowy (mediana) największy wolumen wiersza z ostatnich
    /// zakończonych słupków tej samej sesji – na początku okresu słupki są krótkie i rosną z wolumenem.
    /// </summary>
    Reference,

    /// <summary>Własne maksimum: najdłuższy słupek zawsze ma pełną długość (nawet przy kilku kontraktach).</summary>
    OwnMaximum,
}

/// <summary>Gdzie rysować liczbę wolumenu względem słupka.</summary>
public enum VolumeLabelPosition
{
    /// <summary>Na słupku (od strony jego początku).</summary>
    OnBar,

    /// <summary>Na prawo od słupka.</summary>
    Right,

    /// <summary>Na lewo od słupka.</summary>
    Left,
}

/// <summary>
/// Liczby wolumenu przy słupkach profilu wolumenowego – aktualnie zliczony wolumen wiersza.
/// </summary>
public sealed record VolumeLabelStyle
{
    /// <summary>Czy pokazywać liczby przy profilu wolumenowym sesji.</summary>
    public bool ShowOnSessionVolume { get; init; } = true;

    /// <summary>Czy pokazywać liczby przy profilu wolumenowym bieżącego słupka TPO.</summary>
    public bool ShowOnPeriodVolume { get; init; } = true;

    /// <summary>Położenie liczby względem słupka.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<VolumeLabelPosition>))]
    public VolumeLabelPosition Position { get; init; } = VolumeLabelPosition.OnBar;

    /// <summary>Kolor tekstu (#RRGGBB).</summary>
    public string Color { get; init; } = "#E6E6E6";

    /// <summary>Krycie tekstu (%).</summary>
    public int Opacity { get; init; } = 85;

    /// <summary>Wielkość czcionki (pt).</summary>
    public int FontSize { get; init; } = 9;

    /// <summary>Grubość czcionki.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<FontWeightKind>))]
    public FontWeightKind FontWeight { get; init; } = FontWeightKind.Normal;
}

/// <summary>
/// Kreska połowy okresu w trybie Split: dla każdego zakończonego słupka (okresu TPO) rysowana jest
/// pozioma kreska na wysokości połowy jego zakresu, o szerokości jednej kolumny TPO.
/// </summary>
public sealed record SplitMidlineStyle
{
    /// <summary>Czy rysować kreskę.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Kolor kreski (#RRGGBB).</summary>
    public string Color { get; init; } = "#FFFFFF";

    /// <summary>Grubość kreski w pikselach.</summary>
    public int Thickness { get; init; } = 2;

    /// <summary>Krycie kreski w procentach (100 = pełny kolor, mniej = bardziej przezroczysta).</summary>
    public int Opacity { get; init; } = 70;
}

/// <summary>
/// Równe poziomy – linie na wielokrotnościach kroku instrumentu (<see cref="Instrument.RoundLevelStep"/>), pod literami;
/// co dziesiąta (główna) ma własny, mocniejszy wygląd.
/// </summary>
public sealed record RoundLevelsStyle
{
    /// <summary>Czy pokazywać równe poziomy (menu „Wyświetlanie”).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Wygląd zwykłych poziomów (np. 7700).</summary>
    public RoundLevelLineStyle Minor { get; init; } = new();

    /// <summary>Wygląd głównych poziomów (np. 8000).</summary>
    public RoundLevelLineStyle Major { get; init; } = DefaultMajor;

    /// <summary>Czy pisać cenę przy linii.</summary>
    public bool ShowPrice { get; init; } = true;

    /// <summary>Strona wykresu, po której stoi cena.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LabelPosition>))]
    public LabelPosition PricePosition { get; init; } = LabelPosition.Right;

    /// <summary>Domyślny wygląd głównych poziomów.</summary>
    public static RoundLevelLineStyle DefaultMajor { get; } =
        new() { Style = LineStyle.Solid, Color = "#FF80AB", Thickness = 4, Opacity = 100 };
}

/// <summary>Linia równego poziomu: styl, kolor, grubość i krycie.</summary>
public sealed record RoundLevelLineStyle
{
    /// <summary>Styl linii (ciągła, kreskowana, kropkowana).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LineStyle>))]
    public LineStyle Style { get; init; } = LineStyle.Dashed;

    /// <summary>Kolor linii i ceny (#RRGGBB).</summary>
    public string Color { get; init; } = "#F48FB1";

    /// <summary>Grubość linii w pikselach.</summary>
    public int Thickness { get; init; } = 2;

    /// <summary>Krycie w procentach (100 = pełny kolor).</summary>
    public int Opacity { get; init; } = 70;
}

/// <summary>
/// HalfBack – pozioma linia na połowie wysokości profilu (środek między najwyższym a najniższym wierszem),
/// rysowana przez całą szerokość liter TPO.
/// </summary>
public sealed record HalfBackStyle
{
    /// <summary>Czy rysować linię HalfBack.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Styl linii (ciągła, kreskowana, kropkowana).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LineStyle>))]
    public LineStyle Style { get; init; } = LineStyle.Dashed;

    /// <summary>Kolor linii (#RRGGBB).</summary>
    public string Color { get; init; } = "#E0E0E0";

    /// <summary>Grubość linii w pikselach.</summary>
    public int Thickness { get; init; } = 1;

    /// <summary>Krycie linii w procentach (100 = pełny kolor, mniej = bardziej przezroczysta).</summary>
    public int Opacity { get; init; } = 70;
}

/// <summary>
/// Pasek oczekiwanego ruchu dziennego na wykresie TPO: wysokość = cena × VIX/16 / 100 (1σ ruchu dziennego),
/// przesuwany myszą jak linijka; VIX na żywo z IB (bez notowań – ostatnia wartość z bazy).
/// </summary>
public sealed record VixRangeStyle
{
    /// <summary>Czy pokazywać pasek (i pobierać VIX na żywo).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Kolor paska (#RRGGBB).</summary>
    public string Color { get; init; } = "#4FC3F7";

    /// <summary>Szerokość paska w pikselach.</summary>
    public int Width { get; init; } = 14;

    /// <summary>Krycie wypełnienia paska w procentach (krawędzie i opis – pełny kolor).</summary>
    public int Opacity { get; init; } = 25;

    /// <summary>Odległość paska od prawej krawędzi obszaru wykresu (px) – ustawiana przeciągnięciem.</summary>
    public double OffsetX { get; init; } = 140;

    /// <summary>Cena dolnego końca paska dla symbolu instrumentu – ustawiana przeciągnięciem.</summary>
    public Dictionary<string, decimal> Prices { get; init; } = [];
}

/// <summary>
/// Linie cen profilu (HIGH / LOW / POC) dodawane z menu podręcznego profilu na wykresie TPO – styl nowych linii.
/// </summary>
public sealed record ProfileLevelLinesStyle
{
    /// <summary>Kolor linii (#RRGGBB).</summary>
    public string Color { get; init; } = "#FF5252";

    /// <summary>Kolor linii profilu sesji nocnej (#RRGGBB); null – taki jak litery profilu nocnego.</summary>
    public string? NightColor { get; init; }

    /// <summary>Grubość linii w pikselach.</summary>
    public int Thickness { get; init; } = 2;

    /// <summary>Krycie linii poziomów profilu w procentach (100 = pełny kolor).</summary>
    public int Opacity { get; init; } = 70;

    /// <summary>Krycie linii poziomów zapamiętanych w bazie (słabe poziomy) – rysowanych z opisem na tle.</summary>
    public int StoredOpacity { get; init; } = 100;

    /// <summary>
    /// Usuwanie poziomów przeciętych przez nowszy profil: o ile wierszy TPO profil musi wyjść za poziom z obu stron
    /// (0 = wystarczy jeden tick).
    /// </summary>
    public int CrossMarginRows { get; init; } = 1;
}

/// <summary>Słabe poziomy cenowe – tryb pracy (progi są w ustawieniach każdego instrumentu).</summary>
public sealed record WeakLevelsSettings
{
    /// <summary>
    /// Automatyczne wykrywanie: po zakończeniu sesji kasowej jej słabe poziomy trafiają do bazy i na wykres.
    /// Wyłączone (domyślnie) – tylko ręcznie: menu profilu albo „Analiza wstecz”.
    /// </summary>
    public bool AutoDetect { get; init; }

    /// <summary>Gdy poziom zostanie przecięty (unieważniony), jego linia znika z wykresu.</summary>
    public bool AutoRemoveLines { get; init; }
}

/// <summary>Podświetlenie tła profilu wybranego w tabeli „Parametry profili”.</summary>
public sealed record ProfileHighlightStyle
{
    /// <summary>Kolor tła (#RRGGBB).</summary>
    public string Color { get; init; } = "#FFD54F";

    /// <summary>Krycie tła w procentach (100 = pełny kolor, mniej = bardziej przezroczyste).</summary>
    public int Opacity { get; init; } = 15;
}

/// <summary>Źródło danych w trybie „Na żywo”.</summary>
public enum LiveSourceKind
{
    /// <summary>Generator losowych cen (do testów).</summary>
    Generator,

    /// <summary>Interactive Brokers (przez TWS / IB Gateway).</summary>
    InteractiveBrokers,

    /// <summary>Interactive Brokers przez IBKR Web API (api.ibkr.com, klucze OAuth) – bez TWS.</summary>
    InteractiveBrokersWebApi,
}

/// <summary>Które poziomy sesji nocnej (ONH / ONL / ON POC) rysować na profilach dziennych.</summary>
public enum OvernightLevelsMode
{
    /// <summary>Tylko na ostatnim profilu dziennym.</summary>
    LastDay,

    /// <summary>Na wszystkich profilach dziennych.</summary>
    AllDays,

    /// <summary>Wcale.</summary>
    None,
}

/// <summary>Handel na wirtualnym koncie: panel, ostatnio użyte wartości, rachunek i limity ryzyka.</summary>
public sealed record TradingSettings
{
    // --- Panel ---
    public bool ShowPanel { get; init; } = true;
    public double PanelLeft { get; init; } = 640;
    public double PanelTop { get; init; } = 40;
    public bool PanelCollapsed { get; init; }

    /// <summary>Wyniki oraz SL / TP w walucie (false = w punktach).</summary>
    public bool InCurrency { get; init; }

    // --- Ostatnio użyte zlecenie. Odległości w tickach – pasują do każdego instrumentu. ---
    public int Quantity { get; init; } = 1;
    public bool SizeFromRisk { get; init; }
    public decimal Risk { get; init; } = 500m;
    public bool StopLossEnabled { get; init; } = true;
    public int StopLossTicks { get; init; } = 32;
    public bool TakeProfitEnabled { get; init; } = true;
    public int TakeProfitTicks { get; init; } = 64;

    /// <summary>Liczba TP nowego zlecenia (1–3); ostatni zamyka resztę pozycji.</summary>
    public int TakeProfitCount { get; init; } = 1;
    public int TakeProfit2Ticks { get; init; } = 128;
    public int TakeProfit3Ticks { get; init; } = 192;

    /// <summary>Część pozycji (w %) zamykana na pierwszym i drugim TP.</summary>
    public int TakeProfitShare { get; init; } = 50;
    public int TakeProfit2Share { get; init; } = 25;

    // --- Rachunek ---
    public decimal InitialCapital { get; init; } = 50_000m;

    /// <summary>Limit realizowany już przy dotknięciu poziomu (false = dopiero po jego przejściu).</summary>
    public bool FillLimitOnTouch { get; init; }

    /// <summary>
    /// Odtwarzanie wstrzymuje się po realizacji zlecenia (przełącznik na panelu). Nowa nazwa pola – dawne „PauseOnFill”
    /// było domyślnie włączone i zostało w zapisanych ustawieniach.
    /// </summary>
    public bool PauseAfterFill { get; init; }

    /// <summary>Bez strzałek i linii zamkniętych transakcji na wykresie (przełącznik na panelu); konto i dziennik bez zmian.</summary>
    public bool HideHistory { get; init; }

    /// <summary>Dźwięk realizacji zlecenia.</summary>
    public bool Sounds { get; init; } = true;

    // --- Limity ryzyka (null = bez limitu) ---
    public int? MaxPosition { get; init; }
    public decimal? MaxDailyLoss { get; init; }
    public int? MaxTradesPerDay { get; init; }
    public bool RequireStopLoss { get; init; }
}

/// <summary>Globalne przełączniki alarmów dźwiękowych poziomów cenowych.</summary>
public sealed record PriceAlertsSettings
{
    /// <summary>Czy alarmy dźwiękowe są włączone.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Czy alarmy działają także w symulacji (odtwarzaniu historii).</summary>
    public bool InSimulation { get; init; } = true;

    /// <summary>Po ilu minutach dźwięk w pętli (poziom z opcją pętli) kończy się sam, jeśli nie kliknięto dzwonka.</summary>
    public int LoopMinutes { get; init; } = 5;
}

/// <summary>Opisy analizy na profilach dziennych – włączane osobno w menu „Wyświetlanie”.</summary>
public sealed record ChartNotesStyle
{
    /// <summary>Znacznik HB – halfback (połowa zakresu profilu).</summary>
    public bool ShowHalfback { get; init; } = true;

    /// <summary>Znacznik S – SETTLE (wpis ręczny, a gdy go brak – Close sesji).</summary>
    public bool ShowSettle { get; init; } = true;

    /// <summary>Znacznik PULLBACK LOW / HIGH dnia trendowego.</summary>
    public bool ShowPullback { get; init; } = true;

    /// <summary>Tabela pod profilem (wartość albo trend, otwarcie, luka i inwentarz względem poprzedniego dnia).</summary>
    public bool ShowNoteText { get; init; } = true;

    /// <summary>Poziomy sesji nocnej ONH / ONL / ON POC.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<OvernightLevelsMode>))]
    public OvernightLevelsMode OvernightLevels { get; init; } = OvernightLevelsMode.LastDay;
}

/// <summary>
/// Strzałki przy profilu: otwarcia (początek rysowania – pierwsza cena profilu, po lewej stronie)
/// i zamknięcia (koniec rysowania – ostatnia cena, po prawej stronie). Obie są skierowane w stronę profilu.
/// </summary>
public sealed record ProfileArrowsStyle
{
    /// <summary>Czy pokazywać strzałkę otwarcia (początku rysowania profilu).</summary>
    public bool ShowOpen { get; init; } = true;

    /// <summary>Czy pokazywać strzałkę zamknięcia (końca rysowania profilu).</summary>
    public bool ShowClose { get; init; } = true;

    /// <summary>Kolor strzałki otwarcia (#RRGGBB).</summary>
    public string OpenColor { get; init; } = "#40C4FF";

    /// <summary>Kolor strzałki zamknięcia (#RRGGBB).</summary>
    public string CloseColor { get; init; } = "#FF9E40";

    /// <summary>Grubość linii strzałki w pikselach.</summary>
    public int Thickness { get; init; } = 2;

    /// <summary>Wielkość grotu strzałki w pikselach.</summary>
    public int HeadSize { get; init; } = 7;

    /// <summary>Całkowita długość strzałki w pikselach.</summary>
    public int Length { get; init; } = 14;
}

/// <summary>Położenie zegara bieżącego okresu TPO na wykresie.</summary>
public enum TimerPosition
{
    /// <summary>Lewy górny róg wykresu.</summary>
    TopLeft,

    /// <summary>Góra, na środku wykresu.</summary>
    TopCenter,

    /// <summary>Prawy górny róg wykresu (obok osi cen).</summary>
    TopRight,
}

/// <summary>Rodzaj prezentacji świec na wykresie D/W/M.</summary>
public enum CandleChartType
{
    /// <summary>Świece japońskie (korpus od otwarcia do zamknięcia, knoty do maksimum i minimum).</summary>
    Candles,

    /// <summary>Słupki OHLC (pionowa kreska maksimum–minimum, otwarcie w lewo, zamknięcie w prawo).</summary>
    OhlcBars,
}

/// <summary>Wygląd wykresu D/W/M.</summary>
public sealed record CandleChartStyle
{
    /// <summary>Świece japońskie albo słupki OHLC.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<CandleChartType>))]
    public CandleChartType Type { get; init; } = CandleChartType.Candles;

    /// <summary>Kolor świecy wzrostowej (zamknięcie ≥ otwarcie), #RRGGBB.</summary>
    public string UpColor { get; init; } = "#30C070";

    /// <summary>Kolor świecy spadkowej, #RRGGBB.</summary>
    public string DownColor { get; init; } = "#E05050";

    /// <summary>Czy pokazywać wolumen w dolnej części wykresu.</summary>
    public bool ShowVolume { get; init; } = true;

    /// <summary>Krycie słupków wolumenu w procentach.</summary>
    public int VolumeOpacity { get; init; } = 45;

    /// <summary>
    /// Co ile minut odświeżać świece D/W/M z IB (instrument i rynek szeroki) przy połączeniu z brokerem.
    /// Ostatnia świeca instrumentu i tak zmienia się na żywo z bieżącymi profilami TPO.
    /// </summary>
    public int IbRefreshMinutes { get; init; } = 5;

    /// <summary>Wolne miejsce za najnowszą świecą w % szerokości wykresu (przeciąganie znacznika na wykresie).</summary>
    public int RightMarginPercent { get; init; } = 10;

    /// <summary>
    /// Świece D/W/M kontraktów terminowych tylko z sesji kasowej (przełącznik „Doba / Kasowa” na pasku wykresu).
    /// Wtedy z IB pobierana jest dodatkowo osobna seria świec z samej sesji kasowej. Indeksy (np. SPX) zawsze mają tylko sesję kasową.
    /// </summary>
    public bool CashSessionOnly { get; init; }

    /// <summary>Średnie kroczące rysowane na wykresie (w kolejności z listy).</summary>
    public List<MovingAverageStyle> MovingAverages { get; init; } =
    [
        new() { Period = 20, Color = "#F0C030", Thickness = 1 },
        new() { Period = 50, Color = "#4FA3F7", Thickness = 2 },
        new() { Period = 200, Color = "#E040FB", Thickness = 2, Enabled = false },
    ];
}

/// <summary>
/// Wygląd dziennego wykresu rynku szerokiego (zakładka „Szeroki rynek”): kolory świec i średnie kroczące SMA/EMA.
/// Świece są tylko z sesji kasowej (rynek szeroki to indeks – patrz <see cref="AppSettings.BroadMarketSymbol"/>).
/// </summary>
public sealed record BroadMarketChartStyle
{
    /// <summary>Kolor świecy wzrostowej (zamknięcie ≥ otwarcie), #RRGGBB.</summary>
    public string UpColor { get; init; } = "#30C070";

    /// <summary>Kolor świecy spadkowej, #RRGGBB.</summary>
    public string DownColor { get; init; } = "#E05050";

    /// <summary>Średnie kroczące rysowane na wykresie (w kolejności z listy).</summary>
    public List<BroadMovingAverageStyle> MovingAverages { get; init; } = DefaultMovingAverages();

    /// <summary>Wolne miejsce za najnowszą świecą w % szerokości wykresu (przeciąganie znacznika na wykresie).</summary>
    public int RightMarginPercent { get; init; } = 10;

    /// <summary>„Oddech rynku”: oprócz liczby – wskaźnik graficzny (pasek zielony / czerwony z gradientem).</summary>
    public bool ShowBreathGauge { get; init; } = true;

    /// <summary>Domyślne średnie: EMA 8 (jasnoniebieska, kropkowana) i EMA 21 (biała, ciągła).</summary>
    public static List<BroadMovingAverageStyle> DefaultMovingAverages() =>
    [
        new() { Kind = MovingAverageKind.Ema, Period = 8, Color = "#7FD4FF", Thickness = 1, LineStyle = LineStyle.Dotted },
        new() { Kind = MovingAverageKind.Ema, Period = 21, Color = "#FFFFFF", Thickness = 1, LineStyle = LineStyle.Solid },
    ];
}

/// <summary>Średnia krocząca (SMA albo EMA) cen zamknięcia na wykresie „Szeroki rynek”.</summary>
public sealed record BroadMovingAverageStyle
{
    /// <summary>Czy rysować tę średnią.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Rodzaj średniej: wykładnicza (EMA) albo prosta (SMA).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<MovingAverageKind>))]
    public MovingAverageKind Kind { get; init; } = MovingAverageKind.Ema;

    /// <summary>Liczba świec średniej.</summary>
    public int Period { get; init; } = 8;

    /// <summary>Kolor linii, #RRGGBB.</summary>
    public string Color { get; init; } = "#FFFFFF";

    /// <summary>Grubość linii w pikselach.</summary>
    public int Thickness { get; init; } = 1;

    /// <summary>Styl linii: ciągła, kreskowana albo kropkowana.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LineStyle>))]
    public LineStyle LineStyle { get; init; } = LineStyle.Solid;
}

/// <summary>Prosta średnia krocząca (SMA) cen zamknięcia na wykresie D/W/M.</summary>
public sealed record MovingAverageStyle
{
    /// <summary>Czy rysować tę średnią.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Liczba świec średniej (np. 20 = średnia z 20 ostatnich zamknięć).</summary>
    public int Period { get; init; } = 20;

    /// <summary>Kolor linii, #RRGGBB.</summary>
    public string Color { get; init; } = "#F0C030";

    /// <summary>Grubość linii w pikselach.</summary>
    public int Thickness { get; init; } = 1;

    /// <summary>Czy rysować poziom tej średniej (z wykresu dziennego, wartość „na dziś”) na wykresie profili TPO.</summary>
    public bool ShowOnTpo { get; init; } = true;

    /// <summary>Opis linii na wykresie TPO; pusty = automatyczny (np. „SMA20 D”).</summary>
    public string TpoLabel { get; init; } = string.Empty;

    /// <summary>Styl linii na wykresie TPO.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LineStyle>))]
    public LineStyle TpoLineStyle { get; init; } = LineStyle.Dashed;

    /// <summary>Grubość linii na wykresie TPO (px).</summary>
    public int TpoThickness { get; init; } = 1;

    /// <summary>Na wykresie TPO: linia albo wąski pasek (strefa wokół średniej).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TpoAverageShape>))]
    public TpoAverageShape TpoShape { get; init; } = TpoAverageShape.Line;

    /// <summary>Szerokość (wysokość) paska na wykresie TPO w pikselach.</summary>
    public int TpoBandHeight { get; init; } = 6;

    /// <summary>Krycie paska na wykresie TPO w procentach.</summary>
    public int TpoBandOpacity { get; init; } = 30;

    /// <summary>Czy linia / pasek na wykresie TPO ma migać, gdy cena zbliży się do średniej.</summary>
    public bool TpoBlink { get; init; } = true;

    /// <summary>Kolor na wykresie TPO (#RRGGBB); pusty = kolor średniej z wykresu dziennego.</summary>
    public string TpoColor { get; init; } = string.Empty;

    /// <summary>Kolor na wykresie TPO (własny albo z wykresu dziennego).</summary>
    public string EffectiveTpoColor => string.IsNullOrWhiteSpace(TpoColor) ? Color : TpoColor;

    /// <summary>Opis linii na wykresie TPO (własny albo automatyczny).</summary>
    public string EffectiveTpoLabel => string.IsNullOrWhiteSpace(TpoLabel) ? DefaultTpoLabel(Period) : TpoLabel.Trim();

    /// <summary>Automatyczny opis średniej dziennej, np. „SMA20 D”.</summary>
    public static string DefaultTpoLabel(int period) => $"SMA{period} D";
}

/// <summary>Sposób rysowania średniej na wykresie TPO.</summary>
public enum TpoAverageShape
{
    /// <summary>Linia (styl i grubość z ustawień).</summary>
    Line,

    /// <summary>Wąski półprzezroczysty pasek wyśrodkowany na średniej (szerokość w px i krycie z ustawień).</summary>
    Band,
}

/// <summary>
/// Poziomy średnich kroczących z wykresu dziennego (wartości „na dziś”) rysowane jako linie poziome na wykresie TPO –
/// widać, że cena zbliża się do znaczącej średniej. Które średnie, styl i opis – przy średnich wykresu D/W/M.
/// </summary>
public sealed record TpoAveragesStyle
{
    /// <summary>Czy rysować średnie na wykresie TPO.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Z jakich świec dziennych liczyć średnie: false (domyślnie) – tylko z sesji kasowej (osobna seria w bazie,
    /// jak „Kasowa” na wykresie D/W/M), true – z całej doby, z sesją nocną. Dotyczy kontraktów terminowych
    /// (indeksy mają tylko sesję kasową, akcje – jedną serię).
    /// </summary>
    public bool IncludeNightSession { get; init; }

    /// <summary>Po której stronie wykresu opis linii.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LabelPosition>))]
    public LabelPosition LabelPosition { get; init; } = LabelPosition.Left;

    /// <summary>Czy dopisywać do opisu wartość średniej (np. „SMA20 D 6712.40”).</summary>
    public bool ShowValueInLabel { get; init; } = true;

    /// <summary>Czy pokazywać cenę średniej na osi cen (w kolorze średniej).</summary>
    public bool ShowAxisLabel { get; init; } = true;

    /// <summary>Krycie linii i opisu (%).</summary>
    public int Opacity { get; init; } = 85;

    /// <summary>Wielkość czcionki opisu (pt).</summary>
    public int FontSize { get; init; } = 11;

    /// <summary>Czy linie / paski średnich migają, gdy cena zbliży się do nich (włącznik główny; każda średnia – własny).</summary>
    public bool BlinkEnabled { get; init; } = true;

    /// <summary>Od jakiej odległości ceny od średniej (w tickach) linia zaczyna migać.</summary>
    public int BlinkDistanceTicks { get; init; } = 8;

    /// <summary>Tempo migania – czas jednej fazy (widoczna / wygaszona) w milisekundach.</summary>
    public int BlinkIntervalMs { get; init; } = 500;
}

/// <summary>
/// Poziomy HIGH / LOW poprzedniego tygodnia i miesiąca (M_LAST_HIGH, M_LAST_LOW, W_LAST_HIGH, W_LAST_LOW) ze świec
/// sesji kasowej, rysowane na wykresie TPO jak średnie dzienne. Czcionka, wartość w opisie, cena na osi i miganie –
/// wspólne ze średnimi (<see cref="TpoAveragesStyle"/>).
/// </summary>
public sealed record PeriodLevelsSettings
{
    /// <summary>Czy rysować poziomy na wykresie TPO (wszystkie naraz).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Krycie linii i opisów wszystkich poziomów (%) – jak krycie średnich.</summary>
    public int Opacity { get; init; } = 85;

    /// <summary>Strona wykresu, po której stoją opisy (osobna od strony opisów średnich).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LabelPosition>))]
    public LabelPosition LabelPosition { get; init; } = LabelPosition.Left;

    /// <summary>Styl każdego poziomu (brakujące rodzaje – styl domyślny, patrz <see cref="For"/>).</summary>
    public IReadOnlyList<PeriodLevelStyle> Levels { get; init; } = [.. Core.PeriodLevels.All.Select(PeriodLevelStyle.Default)];

    /// <summary>Styl poziomu danego rodzaju (z ustawień albo domyślny).</summary>
    public PeriodLevelStyle For(PeriodLevelKind kind) =>
        Levels.FirstOrDefault(l => l.Kind == kind) ?? PeriodLevelStyle.Default(kind);

    /// <summary>Wszystkie poziomy w stałej kolejności (M HIGH, M HB, M LOW, W HIGH, W HB, W LOW).</summary>
    [JsonIgnore]
    public IReadOnlyList<PeriodLevelStyle> Ordered => [.. Core.PeriodLevels.All.Select(For)];
}

/// <summary>Wygląd jednego poziomu poprzedniego okresu na wykresie TPO (pola jak przy średniej na TPO).</summary>
public sealed record PeriodLevelStyle
{
    /// <summary>Kolor domyślny poziomów miesięcznych (fiolet – inny niż żółte SMA i czerwone linie profilu).</summary>
    public const string DefaultMonthColor = "#B388FF";

    /// <summary>Kolor domyślny poziomów tygodniowych (zieleń – nieużywana na wykresie TPO).</summary>
    public const string DefaultWeekColor = "#81C784";

    /// <summary>Który poziom.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PeriodLevelKind>))]
    public PeriodLevelKind Kind { get; init; }

    /// <summary>Czy rysować ten poziom.</summary>
    public bool ShowOnTpo { get; init; } = true;

    /// <summary>Opis linii; pusty = domyślny (np. „M_LAST_HIGH”).</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Kolor (#RRGGBB).</summary>
    public string Color { get; init; } = DefaultWeekColor;

    /// <summary>Styl linii.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LineStyle>))]
    public LineStyle LineStyle { get; init; } = LineStyle.Solid;

    /// <summary>Grubość linii w pikselach (ułamki dozwolone – domyślnie cieńsza od średnich).</summary>
    public double Thickness { get; init; } = 0.75;

    /// <summary>Linia albo wąski pasek.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TpoAverageShape>))]
    public TpoAverageShape Shape { get; init; } = TpoAverageShape.Line;

    /// <summary>Szerokość (wysokość) paska w pikselach.</summary>
    public int BandHeight { get; init; } = 6;

    /// <summary>Krycie paska w procentach.</summary>
    public int BandOpacity { get; init; } = 30;

    /// <summary>Czy miga, gdy cena zbliży się do poziomu.</summary>
    public bool Blink { get; init; } = true;

    /// <summary>Opis linii (własny albo domyślny).</summary>
    [JsonIgnore]
    public string EffectiveLabel => string.IsNullOrWhiteSpace(Label) ? Kind.DefaultName() : Label.Trim();

    /// <summary>
    /// Styl domyślny poziomu: miesiąc – fiolet 1 px, tydzień – zieleń 0.75 px; HIGH / LOW linia ciągła,
    /// halfback (HB) – kreskowana.
    /// </summary>
    public static PeriodLevelStyle Default(PeriodLevelKind kind)
    {
        var month = kind.Interval() == BarInterval.Month;
        return new PeriodLevelStyle
        {
            Kind = kind,
            Color = month ? DefaultMonthColor : DefaultWeekColor,
            Thickness = month ? 1.0 : 0.75,
            LineStyle = kind.IsHalfback() ? LineStyle.Dashed : LineStyle.Solid,
        };
    }
}

/// <summary>Zakładka „Fundamenty” – dane spółek z USA z SEC EDGAR (darmowe), ceny z IB.</summary>
public sealed record FundamentalsSettings
{
    /// <summary>
    /// Nagłówek User-Agent wymagany przez SEC: nazwa i adres e-mail użytkownika (np. „Jan Kowalski jan@example.com”);
    /// pusty = bez pobierania z SEC.
    /// </summary>
    public string SecUserAgent { get; init; } = string.Empty;

    /// <summary>Obserwowane spółki (tickery jak w IB, np. „AAPL”, „BRK B”).</summary>
    public IReadOnlyList<string> Tickers { get; init; } = ["AAPL", "MSFT", "NVDA"];

    /// <summary>Ticker wybrany ostatnio w zakładce.</summary>
    public string? SelectedTicker { get; init; }

    /// <summary>Daty wyników obserwowanych spółek z SEC (8-K 2.02) w kalendarzu aplikacji (źródło „SEC (wyniki)”).</summary>
    public bool EarningsToCalendar { get; init; } = true;

    /// <summary>Ile miesięcy wstecz pobierać transakcje insiderów (formularze 4).</summary>
    public int InsiderMonths { get; init; } = 12;

    /// <summary>Prawy panel zakładki: wykres ceny spółki (z insiderami i datami wyników) zamiast wykresu wyników kwartalnych.</summary>
    public bool PriceChart { get; init; }

    /// <summary>Wykres ceny spółki – świece tygodniowe (inaczej dzienne).</summary>
    public bool PriceChartWeekly { get; init; }

    /// <summary>Seria wykresu z prawej w „Spółkach”: „ratio:ROE”, „quarter:NetMargin”; pusta – przychody i zysk netto.</summary>
    public string ChartSeries { get; init; } = string.Empty;

    /// <summary>Wskaźnik wykresu słupkowego „Branża” (nazwa <c>IndustryMetric</c>).</summary>
    public string IndustryChartMetric { get; init; } = "NetMargin";

    /// <summary>Podzakładka „Branża”: udział wysokości tabeli wskaźników (reszta – lista spółek z branży).</summary>
    public double IndustrySplit { get; init; } = 0.6;

    /// <summary>Transakcje insiderów na wykresach ceny (zakładka „Fundamenty” i wykres D/W/M akcji).</summary>
    public bool InsidersOnChart { get; init; } = true;

    /// <summary>Główna podzakładka zakładki: 0 – „Spółki” (tabela i szczegóły), 1 – „Wykresy” (siatka wykresów wskaźników).</summary>
    public int MainTab { get; init; }
}

/// <summary>
/// Kalendarz wydarzeń: źródła i synchronizacja (etap 1), wygląd pasa na wykresie TPO i alarm przed wydarzeniem.
/// </summary>
public sealed record CalendarSettings
{
    /// <summary>Klucz FRED API (darmowy: fred.stlouisfed.org → My Account → API Keys); pusty = bez danych makro z FRED.</summary>
    public string FredApiKey { get; init; } = string.Empty;

    /// <summary>Publikacje FRED pobierane do kalendarza (daty z FRED, godziny z tej listy).</summary>
    public IReadOnlyList<FredReleaseSetting> FredReleases { get; init; } = FredReleaseSetting.Defaults;

    /// <summary>Kalendarze ICS (Google, Outlook, Apple – adres iCal albo plik) importowane do kalendarza aplikacji.</summary>
    public IReadOnlyList<IcsSourceSetting> IcsSources { get; init; } = [];

    /// <summary>Wydarzenia z reguł: święta, sesje skrócone, wygasania, rolowanie ES, ISM, FOMC (tabela).</summary>
    public bool IncludeRules { get; init; } = true;

    /// <summary>Wyniki spółek z IB (Wall Street Horizon – wymaga subskrypcji; tylko TWS API).</summary>
    public bool IncludeEarnings { get; init; } = true;

    /// <summary>Spółki, których wyniki pobierać (symbole IB, np. „BRK B”).</summary>
    public IReadOnlyList<string> EarningsSymbols { get; init; } =
        ["AAPL", "MSFT", "NVDA", "AMZN", "GOOGL", "META", "AVGO", "TSLA", "BRK B", "JPM"];

    /// <summary>Waga wyników spółek (1–3).</summary>
    public int EarningsImportance { get; init; } = 2;

    /// <summary>Co ile godzin synchronizować źródła.</summary>
    public int SyncHours { get; init; } = 12;

    /// <summary>Ile dni w przód pobierać.</summary>
    public int DaysAhead { get; init; } = 90;

    /// <summary>Ile dni wstecz pobierać (wydarzenia przeszłe – do symulacji).</summary>
    public int DaysBack { get; init; } = 730;

    // --- Pas na wykresie TPO ---

    /// <summary>Czy pokazywać wydarzenia na wykresie TPO.</summary>
    public bool ShowOnChart { get; init; } = true;

    /// <summary>Czy pokazywać wydarzenia na wykresach świecowych (D/W/M i SPX 30 min) – przycisk „⚑ Wydarzenia” na ich paskach.</summary>
    public bool ShowOnCandleChart { get; init; } = true;

    /// <summary>Filtr wydarzeń na wykresie TPO.</summary>
    public ChartEventFilter TpoFilter { get; init; } = new();

    /// <summary>Filtr wydarzeń na wykresie świecowym D/W/M.</summary>
    public ChartEventFilter CandleFilter { get; init; } = new();

    /// <summary>Filtr wydarzeń na wykresie SPX 30 min (rynek szeroki).</summary>
    public ChartEventFilter BroadFilter { get; init; } = new();

    /// <summary>Kolor pasa (#RRGGBB).</summary>
    public string BandColor { get; init; } = "#FF9800";

    /// <summary>Kolor wydarzeń szczególnie ważnych (★★★★) na wykresach i w kalendarzu (#RRGGBB).</summary>
    public string SpecialColor { get; init; } = "#FF4081";

    /// <summary>Krycie pasa zbliżającego się wydarzenia (%).</summary>
    public int BandOpacity { get; init; } = 25;

    /// <summary>Krycie pasa wydarzenia, które już minęło (%).</summary>
    public int PastBandOpacity { get; init; } = 10;

    /// <summary>Szerokość pasa w pikselach.</summary>
    public int BandWidth { get; init; } = 44;

    /// <summary>Od ilu minut przed wydarzeniem pokazywać pas.</summary>
    public int ShowMinutesBefore { get; init; } = 120;

    /// <summary>Ile minut po wydarzeniu pas jeszcze jest „bieżący” (potem – jako przeszły).</summary>
    public int ShowMinutesAfter { get; init; } = 15;

    /// <summary>Najmniejsza waga wydarzenia (1–3) pokazywanego na wykresie i w karcie „Otwarcie”.</summary>
    public int ChartMinImportance { get; init; } = 2;

    /// <summary>Czy pokazywać (bledziej) wydarzenia, które już minęły – w ich profilach.</summary>
    public bool ShowPast { get; init; } = true;

    // --- Alarm ---

    /// <summary>Alarm (dźwięk + komunikat) przed wydarzeniem.</summary>
    public bool AlarmEnabled { get; init; } = true;

    /// <summary>Ile minut przed wydarzeniem alarm (starsze ustawienia – gdy <see cref="AlarmLeadMinutes"/> jest pusta).</summary>
    public int AlarmMinutesBefore { get; init; } = 5;

    /// <summary>Czasy ostrzeżeń dźwiękowych w minutach przed wydarzeniem, np. 15 i 5 (0 = w chwili wydarzenia).</summary>
    public IReadOnlyList<int> AlarmLeadMinutes { get; init; } = [15, 5];

    /// <summary>Czasy ostrzeżeń do użycia (lista albo – w starszych ustawieniach – pojedyncza wartość).</summary>
    [JsonIgnore]
    public IReadOnlyList<int> EffectiveLeadMinutes => AlarmLeadMinutes.Count > 0 ? AlarmLeadMinutes : [AlarmMinutesBefore];

    // --- Miganie pasa zbliżającego się wydarzenia ---

    /// <summary>Czy pas wydarzenia na wykresie TPO miga, gdy wydarzenie się zbliża.</summary>
    public bool BlinkEnabled { get; init; } = true;

    /// <summary>Od ilu minut przed wydarzeniem pas miga (do chwili wydarzenia).</summary>
    public int BlinkMinutesBefore { get; init; } = 10;

    /// <summary>Tempo migania – czas jednej fazy w milisekundach.</summary>
    public int BlinkIntervalMs { get; init; } = 500;

    /// <summary>Podczas migania odtwarzaj wybrany dźwięk w kółko (wyciszenie – menu podręczne wykresu).</summary>
    public bool LoopSoundWhileBlinking { get; init; }

    /// <summary>Co ile sekund powtarzać dźwięk podczas migania.</summary>
    public int LoopIntervalSeconds { get; init; } = 3;

    /// <summary>Najmniejsza waga wydarzenia z sygnalizacją (miganie pasa i dźwięk).</summary>
    public int AlarmMinImportance { get; init; } = 2;

    /// <summary>Dźwięk alarmu: nazwa dźwięku systemowego albo ścieżka .wav / .mp3.</summary>
    public string AlarmSound { get; init; } = "Narastający 1.wav";

    /// <summary>Alarm także w symulacji (wg czasu symulacji).</summary>
    public bool AlarmInSimulation { get; init; } = true;
}

/// <summary>Publikacja FRED w kalendarzu: identyfikator wydania (release_id), godzina publikacji (ET), waga.</summary>
public sealed record FredReleaseSetting
{
    public string Name { get; init; } = string.Empty;
    public int ReleaseId { get; init; }

    /// <summary>Godzina publikacji w ET, "HH:mm".</summary>
    public string TimeEt { get; init; } = "08:30";

    public int Importance { get; init; } = 2;
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Domyślne publikacje (identyfikatory sprawdzone w FRED 2.12.2026). Posiedzenia FOMC – z tabeli w aplikacji
    /// (w FRED „FOMC Press Release” to publikacja codzienna, nie terminy posiedzeń).
    /// </summary>
    public static IReadOnlyList<FredReleaseSetting> Defaults { get; } =
    [
        new() { Name = "CPI – inflacja konsumencka", ReleaseId = 10, TimeEt = "08:30", Importance = 3 },
        new() { Name = "NFP – raport z rynku pracy", ReleaseId = 50, TimeEt = "08:30", Importance = 3 },
        new() { Name = "PCE – dochody i wydatki", ReleaseId = 54, TimeEt = "08:30", Importance = 3 },
        new() { Name = "Sprzedaż detaliczna", ReleaseId = 9, TimeEt = "08:30", Importance = 3 },
        new() { Name = "PPI – inflacja producencka", ReleaseId = 46, TimeEt = "08:30", Importance = 2 },
        new() { Name = "PKB", ReleaseId = 53, TimeEt = "08:30", Importance = 2 },
        new() { Name = "JOLTS – wolne miejsca pracy", ReleaseId = 192, TimeEt = "10:00", Importance = 2 },
        new() { Name = "Wnioski o zasiłek", ReleaseId = 180, TimeEt = "08:30", Importance = 1 },
        new() { Name = "Nastroje konsumentów (UMich)", ReleaseId = 91, TimeEt = "10:00", Importance = 1 },
    ];
}

/// <summary>
/// Filtr wydarzeń jednego wykresu (TPO, świecowy D/W/M, SPX 30 min) – zawęża wydarzenia zaznaczone „Na wykresie”.
/// Domyślny niczego nie zawęża.
/// </summary>
public sealed record ChartEventFilter
{
    /// <summary>Najmniejsza waga (1–3).</summary>
    public int MinImportance { get; init; } = 1;

    /// <summary>Ukryte rodzaje – nazwy <c>MarketEventCategory</c>.</summary>
    public IReadOnlyList<string> HiddenCategories { get; init; } = [];

    /// <summary>Ukryte źródła – klucze grup (<c>rules</c>, <c>fred</c>, <c>ics:Nazwa</c>, <c>wsh</c>, <c>user</c>).</summary>
    public IReadOnlyList<string> HiddenSources { get; init; } = [];
}

/// <summary>Kalendarz ICS importowany do kalendarza aplikacji.</summary>
public sealed record IcsSourceSetting
{
    /// <summary>Nazwa (pokazywana jako źródło wydarzeń).</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Adres iCal (https / webcal – np. „Adres tajny w formacie iCal” z Google) albo ścieżka pliku .ics.</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>Waga wydarzeń z tego kalendarza (1–3).</summary>
    public int Importance { get; init; } = 2;

    public bool Enabled { get; init; } = true;
}

/// <summary>Położenie wskaźnika tempa budowania TPO na wykresie.</summary>
public enum TempoGaugePosition
{
    /// <summary>Pod zegarem TPO (wyrównany do niego); bez zegara – w miejscu zegara.</summary>
    UnderTimer,

    /// <summary>Lewy górny róg wykresu.</summary>
    TopLeft,

    /// <summary>Góra, na środku wykresu.</summary>
    TopCenter,

    /// <summary>Prawy górny róg wykresu.</summary>
    TopRight,

    /// <summary>Lewy dolny róg wykresu.</summary>
    BottomLeft,

    /// <summary>Prawy dolny róg wykresu.</summary>
    BottomRight,
}

/// <summary>Grubość czcionki.</summary>
public enum FontWeightKind
{
    /// <summary>Zwykła.</summary>
    Normal,

    /// <summary>Półgruba.</summary>
    SemiBold,

    /// <summary>Gruba (pogrubiona).</summary>
    Bold,
}

/// <summary>
/// Zegar bieżącego okresu TPO: litera rysowanego okresu, jego przedział czasu
/// i czas pozostały do końca okresu – wyświetlany na wykresie podczas pracy na żywo i w symulacji.
/// </summary>
public sealed record PeriodTimerStyle
{
    /// <summary>Czy wyświetlać zegar.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Położenie zegara na wykresie.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TimerPosition>))]
    public TimerPosition Position { get; init; } = TimerPosition.TopRight;

    /// <summary>Wielkość czcionki (w punktach).</summary>
    public int FontSize { get; init; } = 16;

    /// <summary>Grubość czcionki.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<FontWeightKind>))]
    public FontWeightKind FontWeight { get; init; } = FontWeightKind.Bold;

    /// <summary>Kolor czcionki (#RRGGBB).</summary>
    public string Color { get; init; } = "#30C070";
}

/// <summary>Sposób kolorowania liter TPO.</summary>
public enum LetterColorMode
{
    /// <summary>Każdy okres TPO w innym kolorze (kolejne barwy koła kolorów).</summary>
    Rainbow,

    /// <summary>Wszystkie litery w jednym kolorze.</summary>
    Single,
}

/// <summary>
/// Schemat kolorów profilu – osobny dla sesji dziennej i nocnej.
/// </summary>
public sealed record SessionColorScheme
{
    /// <summary>Sposób kolorowania liter TPO.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<LetterColorMode>))]
    public LetterColorMode LetterMode { get; init; } = LetterColorMode.Rainbow;

    /// <summary>Kolor liter w trybie jednego koloru (#RRGGBB).</summary>
    public string LetterColor { get; init; } = "#C8CDD4";

    /// <summary>Kolor wiersza POC – litery i ramka (#RRGGBB).</summary>
    public string PocColor { get; init; } = "#FF5050";

    /// <summary>Kolor tła obszaru wartości (Value Area) (#RRGGBB).</summary>
    public string ValueAreaColor { get; init; } = "#4090FF";

    /// <summary>Krycie tła Value Area w procentach.</summary>
    public int ValueAreaOpacity { get; init; } = 19;

    /// <summary>Kolor paska Initial Balance (#RRGGBB).</summary>
    public string IbColor { get; init; } = "#F0C030";

    /// <summary>Domyślne kolory sesji dziennej – kolorowe litery.</summary>
    public static SessionColorScheme DefaultDay { get; } = new();

    /// <summary>Domyślne kolory sesji nocnej – stonowane, jednokolorowe litery.</summary>
    public static SessionColorScheme DefaultNight { get; } = new()
    {
        LetterMode = LetterColorMode.Single,
        LetterColor = "#7A8CA8",
        ValueAreaColor = "#8090A0",
        ValueAreaOpacity = 15,
    };
}

/// <summary>
/// Odczyt i zapis ustawień do pliku JSON.
/// </summary>
public static class SettingsStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarketProfile", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Wczytuje ustawienia; jeśli plik nie istnieje lub jest uszkodzony – zwraca domyślne.</summary>
    public static AppSettings Load()
    {
        // Lista instrumentów: uzupełniana przy pierwszym uruchomieniu nowej wersji (z przeniesieniem starych godzin sesji).
        // Uszkodzony plik: kopia zapasowa + komunikat i ustawienia domyślne (patrz JsonFileStore).
        try
        {
            return (JsonFileStore.Read<AppSettings>(FilePath, JsonOptions) ?? new AppSettings()).WithInstrumentsInitialized();
        }
        catch (Exception)
        {
            // Odczytany plik ma niepoprawne wartości (np. instrument bez sesji) – ustawienia domyślne.
            return new AppSettings().WithInstrumentsInitialized();
        }
    }

    /// <summary>Zapisuje ustawienia do pliku (atomowo; błąd zapisu jest zgłaszany, nie rzucany).</summary>
    public static void Save(AppSettings settings) => JsonFileStore.Write(FilePath, settings, JsonOptions);
}
