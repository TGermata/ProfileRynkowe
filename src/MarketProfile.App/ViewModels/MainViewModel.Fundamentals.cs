using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;
using MarketProfile.Core.Volatility;
using MarketProfile.DataFeed.Fundamentals;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty”: obserwowane spółki z USA – wyniki kwartalne z SEC EDGAR (darmowe, <see cref="SecEdgarClient"/>),
/// ceny dzienne z IB (do wycen). Dane w bazie (<see cref="FundamentalsStore"/>, <c>ohlc_bars</c>), odświeżane po wejściu
/// na zakładkę, gdy mają ponad dobę, albo przyciskiem „Odśwież”.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks zakładki „Fundamenty” (kolejność jak w MainWindow.xaml).</summary>
    public const int FundamentalsTab = 6;

    /// <summary>Osobny Client ID dla pobierania cen akcji (zajęte: +1, +3…+9, +20).</summary>
    private const int FundamentalsClientIdOffset = 21;

    private static readonly TimeSpan FundamentalsMaxAge = TimeSpan.FromHours(24);

    private FundamentalsStore? _fundamentalsStore;
    private IReadOnlyDictionary<string, SecCompany>? _secTickers;
    private bool _fundamentalsRefreshing;
    private bool _fundamentalsLoaded;
    private FundamentalsCompanyRow? _selectedFundamentalsCompany;
    private string _newFundamentalsTicker = string.Empty;
    private string _fundamentalsStatus = string.Empty;
    private IReadOnlyList<SeriesLine> _fundamentalsLines = [];
    private IReadOnlyList<SeriesLine> _fundamentalsSubLines = [];
    private ICommand? _addFundamentalsTickerCommand;
    private ICommand? _removeFundamentalsTickerCommand;
    private ICommand? _refreshFundamentalsCommand;

    private FundamentalsStore FundamentalsStore => _fundamentalsStore ??= new FundamentalsStore(MarketDataStore.DefaultPath);

    /// <summary>Obserwowane spółki z bieżącą wyceną.</summary>
    public ObservableCollection<FundamentalsCompanyRow> FundamentalsCompanies { get; } = [];

    /// <summary>Kwartały wybranej spółki (od najnowszego).</summary>
    public ObservableCollection<FundamentalsQuarterView> FundamentalsQuarters { get; } = [];

    /// <summary>Wykres: przychody i zysk netto kwartalnie (mld USD).</summary>
    public IReadOnlyList<SeriesLine> FundamentalsLines
    {
        get => _fundamentalsLines;
        private set => SetProperty(ref _fundamentalsLines, value);
    }

    /// <summary>Podwykres: EPS rozwodniony kwartalnie i TTM.</summary>
    public IReadOnlyList<SeriesLine> FundamentalsSubLines
    {
        get => _fundamentalsSubLines;
        private set => SetProperty(ref _fundamentalsSubLines, value);
    }

    public FundamentalsCompanyRow? SelectedFundamentalsCompany
    {
        get => _selectedFundamentalsCompany;
        set
        {
            if (SetProperty(ref _selectedFundamentalsCompany, value))
            {
                ShowFundamentalsDetail();
                OnPropertyChanged(nameof(FundamentalsTitle));
                if (value is not null && value.Ticker != _settings.Fundamentals.SelectedTicker)
                {
                    SaveFundamentalsSettings(_settings.Fundamentals with { SelectedTicker = value.Ticker });
                }
            }
        }
    }

    /// <summary>Nagłówek szczegółów: ticker i nazwa wybranej spółki.</summary>
    public string FundamentalsTitle => _selectedFundamentalsCompany is { } c
        ? string.IsNullOrEmpty(c.Name) ? c.Ticker : $"{c.Ticker} – {c.Name}"
        : "Wybierz spółkę z listy";

    public string NewFundamentalsTicker
    {
        get => _newFundamentalsTicker;
        set => SetProperty(ref _newFundamentalsTicker, value);
    }

    /// <summary>Stan pobierania / ostatni błąd.</summary>
    public string FundamentalsStatus
    {
        get => _fundamentalsStatus;
        private set => SetProperty(ref _fundamentalsStatus, value);
    }

    public ICommand AddFundamentalsTickerCommand => _addFundamentalsTickerCommand ??= new RelayCommand(AddFundamentalsTicker);

    public ICommand RemoveFundamentalsTickerCommand => _removeFundamentalsTickerCommand ??= new RelayCommand(p =>
    {
        if (p is FundamentalsCompanyRow row)
        {
            RemoveFundamentalsTicker(row);
        }
    });

    public ICommand RefreshFundamentalsCommand => _refreshFundamentalsCommand ??=
        new AsyncRelayCommand(() => RefreshFundamentalsAsync(force: true));

    /// <summary>Zakładka na ekranie: dane z bazy, potem w tle pobranie tego, co ma ponad dobę.</summary>
    private void OnFundamentalsTabShown()
    {
        if (!_fundamentalsLoaded)
        {
            _fundamentalsLoaded = true;
            ReloadFundamentalsRows();
        }

        RunSafely(RefreshFundamentalsAsync(force: false), "Fundamenty");
    }

    /// <summary>Wiersze spółek z ustawień, z danymi z bazy.</summary>
    private void ReloadFundamentalsRows()
    {
        var selected = _selectedFundamentalsCompany?.Ticker ?? _settings.Fundamentals.SelectedTicker;
        FundamentalsCompanies.Clear();
        foreach (var ticker in _settings.Fundamentals.Tickers)
        {
            var row = new FundamentalsCompanyRow(ticker);
            LoadFundamentalsRow(row);
            FundamentalsCompanies.Add(row);
        }

        SelectedFundamentalsCompany = FundamentalsCompanies.FirstOrDefault(r => r.Ticker == selected) ?? FundamentalsCompanies.FirstOrDefault();
    }

    /// <summary>Dane spółki z bazy: serie SEC, ceny dzienne i bieżąca wycena.</summary>
    private void LoadFundamentalsRow(FundamentalsCompanyRow row)
    {
        var company = FundamentalsStore.GetCompany(SecEdgarClient.NormalizeTicker(row.Ticker));
        row.Name = company?.Name ?? string.Empty;
        row.Series = FundamentalsStore.ReadSeries(SecEdgarClient.NormalizeTicker(row.Ticker));
        row.SetPrices(GetStore().ReadOhlcBars(row.Ticker, BarInterval.Day));
        var ticker = SecEdgarClient.NormalizeTicker(row.Ticker);
        var months = Math.Max(1, _settings.Fundamentals.InsiderMonths);
        row.Trades = FundamentalsStore.ReadInsiderTrades(ticker, DateOnly.FromDateTime(DateTime.Today).AddMonths(-months));
        row.EarningsFilings = FundamentalsStore.ReadFilings(ticker, "8-K");
        row.UpdateValuation();
        if (string.IsNullOrEmpty(row.Status) && row.Series.IsEmpty)
        {
            row.Status = "brak danych – Odśwież";
        }
    }

    private void AddFundamentalsTicker()
    {
        var ticker = NewFundamentalsTicker.Trim().ToUpperInvariant();
        if (ticker.Length == 0)
        {
            return;
        }

        if (FundamentalsCompanies.FirstOrDefault(r => r.Ticker == ticker) is { } existing)
        {
            SelectedFundamentalsCompany = existing;
            NewFundamentalsTicker = string.Empty;
            return;
        }

        SaveFundamentalsSettings(_settings.Fundamentals with { Tickers = [.. _settings.Fundamentals.Tickers, ticker], SelectedTicker = ticker });
        var row = new FundamentalsCompanyRow(ticker);
        LoadFundamentalsRow(row);
        FundamentalsCompanies.Add(row);
        SelectedFundamentalsCompany = row;
        NewFundamentalsTicker = string.Empty;
        RunSafely(RefreshFundamentalsAsync(force: false), "Fundamenty");
    }

    private void RemoveFundamentalsTicker(FundamentalsCompanyRow row)
    {
        SaveFundamentalsSettings(_settings.Fundamentals with { Tickers = [.. _settings.Fundamentals.Tickers.Where(t => t != row.Ticker)] });
        var index = FundamentalsCompanies.IndexOf(row);
        FundamentalsCompanies.Remove(row);
        GetCalendarStore().DeleteSource(CalendarSync.SecSource(row.Ticker));
        RebuildCalendarRows();
        if (ReferenceEquals(row, _selectedFundamentalsCompany))
        {
            SelectedFundamentalsCompany = FundamentalsCompanies.ElementAtOrDefault(Math.Min(index, FundamentalsCompanies.Count - 1));
        }
    }

    private void SaveFundamentalsSettings(FundamentalsSettings fundamentals)
    {
        _settings = _settings with { Fundamentals = fundamentals };
        SettingsStore.Save(_settings);
    }

    /// <summary>
    /// Pobiera dane SEC spółek starszych niż doba (wszystkich przy <paramref name="force"/>) i ceny dzienne z IB.
    /// Błędy – w kolumnie „Stan” spółki i w dzienniku; pobieranie pozostałych idzie dalej.
    /// </summary>
    private async Task RefreshFundamentalsAsync(bool force)
    {
        if (_fundamentalsRefreshing)
        {
            return;
        }

        _fundamentalsRefreshing = true;
        try
        {
            var rows = FundamentalsCompanies.ToList();
            var userAgent = _settings.Fundamentals.SecUserAgent;
            var sec = new SecEdgarClient(userAgent);
            var secErrors = 0;
            foreach (var row in rows)
            {
                var ticker = SecEdgarClient.NormalizeTicker(row.Ticker);
                var company = FundamentalsStore.GetCompany(ticker);
                // Świeże dane – bez pobierania; ale spółka bez kodu SIC nie ma jeszcze raportów (submissions, etap 2).
                if (!force && company?.UpdatedAt is { } updated && DateTimeOffset.UtcNow - updated < FundamentalsMaxAge && company.Sic.Length > 0)
                {
                    continue;
                }

                FundamentalsStatus = $"SEC: {row.Ticker}...";
                var error = await RefreshSecAsync(sec, ticker, company);
                row.Status = error ?? string.Empty;
                if (error is not null)
                {
                    secErrors++;
                    AppLog.Warning("Fundamenty", $"{row.Ticker}: {error}");
                    if (string.IsNullOrWhiteSpace(userAgent))
                    {
                        break; // bez kontaktu żadna spółka się nie pobierze
                    }
                }

                RefreshFundamentalsRow(row);
            }

            var priceError = await RefreshFundamentalsPricesAsync(rows, force);
            SyncFundamentalsCalendar(rows);
            FundamentalsStatus = string.IsNullOrWhiteSpace(userAgent)
                ? "Wpisz „Kontakt dla SEC” (nazwa i e-mail) w Ustawienia → Kalendarz – SEC EDGAR wymaga go w każdym zapytaniu."
                : string.Join("  ·  ", new[]
                {
                    secErrors > 0 ? $"SEC: błędy przy {secErrors} spółkach (kolumna „Stan”)" : null,
                    priceError,
                    $"Odświeżono {DateTime.Now:HH:mm}",
                }.Where(s => s is not null));
        }
        finally
        {
            _fundamentalsRefreshing = false;
        }
    }

    /// <summary>Dane jednej spółki z SEC do bazy; zwraca błąd albo null.</summary>
    private async Task<string?> RefreshSecAsync(SecEdgarClient sec, string ticker, StoredCompany? company)
    {
        if (company is null)
        {
            if (_secTickers is null)
            {
                var map = await sec.GetTickersAsync();
                if (map.Value is null)
                {
                    return map.Error;
                }

                _secTickers = map.Value;
            }

            if (!_secTickers.TryGetValue(ticker, out var found))
            {
                return "SEC nie zna tego tickera (tylko spółki raportujące do SEC)";
            }

            await Task.Run(() => FundamentalsStore.SaveCompany(ticker, found.Cik, found.Name));
            company = new StoredCompany(ticker, found.Cik, found.Name, null);
        }

        var result = await sec.GetCompanySeriesAsync(company.Cik);
        if (result.Value is not { } series)
        {
            return result.Error;
        }

        if (series[FundamentalMetric.Revenue].Count == 0 && series[FundamentalMetric.NetIncome].Count == 0)
        {
            return "brak danych kwartalnych US GAAP (np. spółka zagraniczna raportująca w IFRS)";
        }

        var saved = await Task.Run(() => FundamentalsStore.ReplaceValues(ticker, series, DateTimeOffset.UtcNow));
        AppLog.Info("Fundamenty", $"{ticker}: zapisano {saved} wartości z SEC EDGAR");
        return await RefreshFilingsAsync(sec, ticker, company.Cik);
    }

    /// <summary>
    /// Świece dzienne spółek z IB (tylko brakujące – <see cref="OhlcBarDownloader"/>); bez IB albo przy błędzie połączenia
    /// zwraca opis (wyceny zostają z ostatnich cen w bazie).
    /// </summary>
    private async Task<string?> RefreshFundamentalsPricesAsync(IReadOnlyList<FundamentalsCompanyRow> rows, bool force)
    {
        if (_settings.LiveSource == LiveSourceKind.Generator)
        {
            return "ceny: źródło danych to generator – wyceny tylko z cen zapisanych w bazie";
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stale = rows.Where(r => force || r.LastPriceDate is not { } d || today.DayNumber - d.DayNumber > 1).ToList();
        if (stale.Count == 0)
        {
            return null;
        }

        var connection = _settings.ToIbSettings();
        connection = connection with { ClientId = connection.ClientId + FundamentalsClientIdOffset };
        string? error = null;
        foreach (var row in stale)
        {
            FundamentalsStatus = $"IB: ceny {row.Ticker}...";
            try
            {
                await Task.Run(async () =>
                {
                    IbFeeds.Prepare(_settings);
                    await using var feed = IbFeeds.Create(connection);
                    await feed.ConnectAsync(StockInstrument(row.Ticker));
                    var downloader = new OhlcBarDownloader(GetStore(), (interval, duration, ct) => IbFeeds.GetOhlcBarsAsync(feed, interval, duration, false, ct));
                    var result = await downloader.UpdateIntervalAsync(row.Ticker, BarInterval.Day, MarketDataStore.SourceBroker, DateTimeOffset.UtcNow,
                        CancellationToken.None);
                    if (result.Error is { } e)
                    {
                        throw new InvalidOperationException(e);
                    }
                });
                RefreshFundamentalsRow(row);
            }
            catch (Exception ex)
            {
                AppLog.Warning("Fundamenty", $"{row.Ticker}: ceny z IB – {ex.Message}");
                error = $"ceny z IB: {ex.Message}";
                if (row.Status.Length == 0)
                {
                    row.Status = "brak cen z IB";
                }
            }
        }

        return error;
    }

    /// <summary>Akcja z USA w IB (SMART, USD).</summary>
    private static Instrument StockInstrument(string ticker) => new()
    {
        Symbol = ticker,
        Description = ticker,
        Type = InstrumentType.Stock,
        Exchange = "SMART",
        Currency = "USD",
        TickSize = 0.01m,
        HasNightSession = false,
    };

    /// <summary>Wiersz po pobraniu: dane z bazy, a gdy wybrany – także szczegóły.</summary>
    private void RefreshFundamentalsRow(FundamentalsCompanyRow row)
    {
        var status = row.Status;
        LoadFundamentalsRow(row);
        row.Status = status;
        if (ReferenceEquals(row, _selectedFundamentalsCompany))
        {
            ShowFundamentalsDetail();
            OnPropertyChanged(nameof(FundamentalsTitle));
        }
    }

    /// <summary>Tabela kwartałów i wykres wybranej spółki.</summary>
    private void ShowFundamentalsDetail()
    {
        FundamentalsQuarters.Clear();
        if (_selectedFundamentalsCompany is not { } row)
        {
            FundamentalsLines = [];
            FundamentalsSubLines = [];
            FundamentalsRatios.Clear();
            FundamentalsInsiderSummary.Clear();
            FundamentalsInsiderTrades.Clear();
            FundamentalsEarnings.Clear();
            FundamentalsIndustryStats.Clear();
            FundamentalsPeers.Clear();
            UpdateFundamentalsPriceChart();
            return;
        }

        UpdateFundamentalsPriceChart();

        foreach (var quarter in FundamentalAnalysis.Quarters(row.Series, row.PriceAt, count: 24))
        {
            FundamentalsQuarters.Add(new FundamentalsQuarterView(quarter));
        }

        ShowFundamentalsRatios(row);
        ShowFundamentalsInsiders(row);
        ShowFundamentalsEarnings(row);
        if (_fundamentalsDetailTab == FundamentalsIndustryDetailTab)
        {
            RunSafely(LoadIndustryAsync(row), "Fundamenty – branża");
        }

        static IReadOnlyList<SeriesPoint> Points(IEnumerable<(DateOnly End, double? Value)> values, double scale) =>
        [
            .. values.Where(v => v.Value is not null)
                .Select(v => new SeriesPoint(new DateTimeOffset(v.End.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), v.Value!.Value / scale)),
        ];

        var series = row.Series;
        var quarters = FundamentalAnalysis.QuarterEnds(series);
        const double billion = 1e9;
        FundamentalsLines =
        [
            new SeriesLine("Przychody (mld USD)", Color.FromRgb(0x4F, 0x9D, 0xE0),
                Points(quarters.Select(e => (e, FundamentalAnalysis.At(series, FundamentalMetric.Revenue, e))), billion)),
            new SeriesLine("Zysk netto (mld USD)", Color.FromRgb(0x30, 0xC0, 0x70),
                Points(quarters.Select(e => (e, FundamentalAnalysis.At(series, FundamentalMetric.NetIncome, e))), billion)),
        ];
        FundamentalsSubLines =
        [
            new SeriesLine("EPS kwartał", Color.FromRgb(0xFF, 0xB7, 0x4D),
                Points(quarters.Select(e => (e, FundamentalAnalysis.At(series, FundamentalMetric.EpsDiluted, e))), 1)),
            new SeriesLine("EPS TTM", Color.FromRgb(0xC0, 0x8A, 0xFF),
                Points(quarters.Select(e => (e, FundamentalAnalysis.Ttm(series, FundamentalMetric.EpsDiluted, e))), 1)),
        ];
    }
}

/// <summary>Spółka na liście zakładki „Fundamenty”: serie z SEC, ceny dzienne i bieżąca wycena (tekst do tabeli).</summary>
public sealed class FundamentalsCompanyRow(string ticker) : ObservableObject
{
    private List<(DateOnly Date, double Close)> _prices = [];
    private string _name = string.Empty;
    private string _status = string.Empty;
    private ValuationSnapshot? _valuation;

    public string Ticker { get; } = ticker;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    /// <summary>Błąd ostatniego pobrania albo pusty.</summary>
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public CompanySeries Series { get; set; } = CompanySeries.Empty;

    /// <summary>Transakcje insiderów z ostatnich miesięcy (od najnowszej).</summary>
    public IReadOnlyList<InsiderTrade> Trades { get; set; } = [];

    /// <summary>Raporty 8-K z wynikami (2.02).</summary>
    public IReadOnlyList<SecFiling> EarningsFilings { get; set; } = [];

    /// <summary>Publikacje wyników z reakcją ceny (od najnowszej) – wyliczane w <see cref="UpdateValuation"/>.</summary>
    public IReadOnlyList<EarningsRelease> Releases { get; private set; } = [];

    /// <summary>Szacunek następnej publikacji wyników.</summary>
    public DateOnly? NextEarningsDate { get; private set; }

    /// <summary>Ostatnia cena zamknięcia z bazy.</summary>
    public double? LastPrice => _prices.Count > 0 ? _prices[^1].Close : null;

    /// <summary>Data ostatniej świecy dziennej w bazie.</summary>
    public DateOnly? LastPriceDate => _prices.Count > 0 ? _prices[^1].Date : null;

    public void SetPrices(IReadOnlyList<Bar> bars) =>
        _prices = [.. bars.Select(b => (DateOnly.FromDateTime(b.Time.UtcDateTime), (double)b.Close)).OrderBy(p => p.Item1)];

    /// <summary>Cena zamknięcia w dniu albo ostatnia wcześniejsza (najwyżej tydzień wstecz).</summary>
    public double? PriceAt(DateOnly date)
    {
        var lo = 0;
        var hi = _prices.Count - 1;
        var found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_prices[mid].Date <= date)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return found >= 0 && date.DayNumber - _prices[found].Date.DayNumber <= 7 ? _prices[found].Close : null;
    }

    /// <summary>Wycena przy ostatniej cenie z bazy.</summary>
    public void UpdateValuation()
    {
        var date = LastPriceDate ?? DateOnly.FromDateTime(DateTime.Today);
        _valuation = FundamentalAnalysis.Valuation(Series, date, _prices.Count > 0 ? _prices[^1].Close : null);
        Releases = EarningsReleases.From(EarningsFilings, _prices);
        NextEarningsDate = EarningsReleases.NextEstimate(Releases);
        _insiders = InsiderTrades.Summary(Trades, DateOnly.FromDateTime(DateTime.Today), 3);
        foreach (var name in new[]
                 {
                     nameof(Price), nameof(MarketCap), nameof(Pe), nameof(Ps), nameof(Pb), nameof(EvEbitda), nameof(DividendYield), nameof(LastQuarter),
                     nameof(Insiders), nameof(InsiderSign), nameof(NextEarnings),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public string Price => FundamentalsFormat.Number(_valuation?.Price, "0.00");
    public string MarketCap => FundamentalsFormat.Money(_valuation?.MarketCap);
    public string Pe => FundamentalsFormat.Number(_valuation?.Pe, "0.0");
    public string Ps => FundamentalsFormat.Number(_valuation?.Ps, "0.0");
    public string Pb => FundamentalsFormat.Number(_valuation?.Pb, "0.0");
    public string EvEbitda => FundamentalsFormat.Number(_valuation?.EvEbitda, "0.0");
    public string DividendYield => FundamentalsFormat.Percent(_valuation?.DividendYield);
    public string LastQuarter => _valuation?.QuarterEnd is { } end ? end.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "—";

    private InsiderSummary? _insiders;

    /// <summary>Saldo kupna i sprzedaży insiderów na rynku w ostatnich 3 miesiącach.</summary>
    public string Insiders => _insiders is not { } s || s.BuyCount + s.SellCount == 0
        ? "—"
        : (s.Net > 0 ? "+" : string.Empty) + FundamentalsFormat.Money(s.Net);

    public int InsiderSign => Math.Sign(_insiders?.Net ?? 0);

    public string NextEarnings => NextEarningsDate is { } next ? "~" + next.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "—";
}

/// <summary>Kwartał w tabeli (tekst), z kierunkiem dynamiki do kolorowania.</summary>
public sealed class FundamentalsQuarterView(QuarterRow row)
{
    public string End { get; } = row.End.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + (row.Derived ? " *" : string.Empty);
    public string Revenue { get; } = FundamentalsFormat.Money(row.Revenue);
    public string RevenueYoY { get; } = FundamentalsFormat.Percent(row.RevenueYoY, signed: true);
    public int RevenueSign { get; } = Math.Sign(row.RevenueYoY ?? 0);
    public string GrossMargin { get; } = FundamentalsFormat.Percent(row.GrossMargin);
    public string OperatingMargin { get; } = FundamentalsFormat.Percent(row.OperatingMargin);
    public string NetMargin { get; } = FundamentalsFormat.Percent(row.NetMargin);
    public string NetIncome { get; } = FundamentalsFormat.Money(row.NetIncome);
    public string Eps { get; } = FundamentalsFormat.Number(row.Eps, "0.00");
    public string EpsYoY { get; } = FundamentalsFormat.Percent(row.EpsYoY, signed: true);
    public int EpsSign { get; } = Math.Sign(row.EpsYoY ?? 0);
    public string EpsTtm { get; } = FundamentalsFormat.Number(row.EpsTtm, "0.00");
    public string FreeCashFlow { get; } = FundamentalsFormat.Money(row.FreeCashFlow);
    public string Price { get; } = FundamentalsFormat.Number(row.Price, "0.00");
    public string Pe { get; } = FundamentalsFormat.Number(row.Pe, "0.0");
}

/// <summary>Formatowanie liczb zakładki „Fundamenty” (brak danych – „—”).</summary>
public static class FundamentalsFormat
{
    private static readonly CultureInfo Pl = CultureInfo.GetCultureInfo("pl-PL");

    public static string Number(double? value, string format) => value is { } v ? v.ToString(format, Pl) : "—";

    public static string Percent(double? value, bool signed = false) => value is { } v
        ? (signed && v > 0 ? "+" : string.Empty) + (v * 100).ToString("0.0", Pl) + "%"
        : "—";

    /// <summary>Wskaźnik w swoim formacie: % / krotność / dni.</summary>
    public static string Ratio(double? value, RatioFormat format) => format switch
    {
        RatioFormat.Percent => Percent(value),
        RatioFormat.Multiple => value is { } v ? v.ToString("0.00", Pl) + "x" : "—",
        _ => value is { } d ? d.ToString("0", Pl) + " dni" : "—",
    };

    /// <summary>Kwota w USD w skrócie: mld / mln.</summary>
    public static string Money(double? value) => value switch
    {
        null => "—",
        { } v when Math.Abs(v) >= 1e9 => (v / 1e9).ToString("0.00", Pl) + " mld",
        { } v when Math.Abs(v) >= 1e6 => (v / 1e6).ToString("0.0", Pl) + " mln",
        { } v => v.ToString("0", Pl),
    };
}
