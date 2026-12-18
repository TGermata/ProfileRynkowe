using System.Collections.ObjectModel;
using System.Windows.Input;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” – wyszukiwarka spółek: lista spółek notowanych z SEC (company_tickers_exchange, ok. 10 tys.)
/// i ich kody SIC (lista EDGAR po kodzie, wszystkie kody) w bazie, pobierane w tle po wejściu na zakładkę.
/// Szukanie po nazwie albo tickerze z filtrami sektora, branży i giełdy (<see cref="CompanySearch"/>).
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan ListedMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan SicCodesMaxAge = TimeSpan.FromDays(30);

    /// <summary>Kody SIC pomijane w pobieraniu masowym: 6189 – papiery zabezpieczone aktywami (dziesiątki tysięcy trustów, bez akcji).</summary>
    private static readonly HashSet<string> SkippedSicCodes = ["6189"];

    /// <summary>Co ile kodów SIC odświeżać listę w pamięci podczas pobierania.</summary>
    private const int DirectoryReloadEvery = 25;

    private const string AllSectors = "Wszystkie sektory";
    private const string AllIndustries = "Wszystkie branże";
    private const int SearchLimit = 200;

    private IReadOnlyList<ListedCompany> _listedCompanies = [];
    private bool _directoryRefreshing;
    private string _searchText = string.Empty;
    private string _selectedSector = AllSectors;
    private string _selectedIndustry = AllIndustries;
    private ExchangeFilter _exchangeFilter = ExchangeFilter.Major;
    private bool _isSearchOpen;
    private string _searchInfo = string.Empty;
    private string _directoryStatus = string.Empty;
    private CompanySearchRow? _selectedSearchResult;
    private ICommand? _addSearchResultCommand;
    private ICommand? _openSearchCommand;
    private ICommand? _closeSearchCommand;
    private ICommand? _searchEnterCommand;

    /// <summary>Tekst wyszukiwania (nazwa albo ticker); wpisanie otwiera panel wyników.</summary>
    public string FundamentalsSearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                if (_searchText.Length > 0)
                {
                    IsFundamentalsSearchOpen = true;
                }

                UpdateSearchResults();
            }
        }
    }

    /// <summary>Panel wyszukiwania pod paskiem.</summary>
    public bool IsFundamentalsSearchOpen
    {
        get => _isSearchOpen;
        set
        {
            if (SetProperty(ref _isSearchOpen, value) && value)
            {
                UpdateSearchResults();
            }
        }
    }

    public IReadOnlyList<string> SectorOptions { get; } = [AllSectors, .. SicSectors.All];

    public string SelectedSector
    {
        get => _selectedSector;
        set
        {
            if (SetProperty(ref _selectedSector, value ?? AllSectors))
            {
                OnPropertyChanged(nameof(IndustryOptions));
                _selectedIndustry = AllIndustries;
                OnPropertyChanged(nameof(SelectedIndustry));
                UpdateSearchResults();
            }
        }
    }

    /// <summary>Branże (grupy SIC) wybranego sektora albo wszystkie.</summary>
    public IReadOnlyList<string> IndustryOptions =>
        [AllIndustries, .. _selectedSector == AllSectors ? SicSectors.AllIndustries : SicSectors.IndustriesOf(_selectedSector)];

    public string SelectedIndustry
    {
        get => _selectedIndustry;
        set
        {
            if (SetProperty(ref _selectedIndustry, value ?? AllIndustries))
            {
                UpdateSearchResults();
            }
        }
    }

    public IReadOnlyList<KeyValuePair<ExchangeFilter, string>> ExchangeOptions { get; } =
    [
        new(ExchangeFilter.Major, "NYSE i Nasdaq"), new(ExchangeFilter.Nyse, "NYSE"), new(ExchangeFilter.Nasdaq, "Nasdaq"),
        new(ExchangeFilter.Cboe, "CBOE"), new(ExchangeFilter.Otc, "OTC (pozagiełdowe)"), new(ExchangeFilter.All, "Wszystkie"),
    ];

    public ExchangeFilter SelectedExchange
    {
        get => _exchangeFilter;
        set
        {
            if (SetProperty(ref _exchangeFilter, value))
            {
                UpdateSearchResults();
            }
        }
    }

    public ObservableCollection<CompanySearchRow> FundamentalsSearchResults { get; } = [];

    public CompanySearchRow? SelectedSearchResult
    {
        get => _selectedSearchResult;
        set => SetProperty(ref _selectedSearchResult, value);
    }

    /// <summary>Liczba trafień (i czy lista jest przycięta).</summary>
    public string FundamentalsSearchInfo
    {
        get => _searchInfo;
        private set => SetProperty(ref _searchInfo, value);
    }

    /// <summary>Stan listy spółek i pobierania sektorów.</summary>
    public string FundamentalsDirectoryStatus
    {
        get => _directoryStatus;
        private set => SetProperty(ref _directoryStatus, value);
    }

    /// <summary>Dodaje spółkę z wyników (parametr albo wybrany wiersz) do obserwowanych.</summary>
    public ICommand AddSearchResultCommand => _addSearchResultCommand ??= new RelayCommand(p =>
    {
        if ((p as CompanySearchRow ?? _selectedSearchResult) is { } row)
        {
            AddTickerFromSearch(row.Company.Ticker);
        }
    });

    public ICommand OpenSearchCommand => _openSearchCommand ??= new RelayCommand(() => IsFundamentalsSearchOpen = true);

    public ICommand CloseSearchCommand => _closeSearchCommand ??= new RelayCommand(() => IsFundamentalsSearchOpen = false);

    /// <summary>
    /// Enter w polu wyszukiwania: wybrany wiersz, a bez wyboru – pierwsze trafienie; brak trafień – wpisany tekst jako ticker
    /// (spółka spoza listy SEC albo lista jeszcze niepobrana).
    /// </summary>
    public ICommand SearchEnterCommand => _searchEnterCommand ??= new RelayCommand(() =>
    {
        if ((_selectedSearchResult ?? FundamentalsSearchResults.FirstOrDefault()) is { } row)
        {
            AddTickerFromSearch(row.Company.Ticker);
        }
        else if (_searchText.Trim().Length > 0)
        {
            AddTickerFromSearch(_searchText.Trim());
        }
    });

    /// <summary>Ticker SEC (BRK-B) w zapisie IB (BRK B) – dodanie przez zwykłą ścieżkę „Dodaj”.</summary>
    private void AddTickerFromSearch(string ticker)
    {
        NewFundamentalsTicker = ticker.Replace('-', ' ').ToUpperInvariant();
        AddFundamentalsTicker();
        UpdateSearchResults(); // znacznik ✓ obserwowanej
    }

    private void UpdateSearchResults()
    {
        if (!_isSearchOpen)
        {
            return;
        }

        var sector = _selectedSector == AllSectors ? null : _selectedSector;
        var industry = _selectedIndustry == AllIndustries ? null : _selectedIndustry;
        var found = CompanySearch.Search(_listedCompanies, _searchText, sector, industry, _exchangeFilter, SearchLimit + 1);
        var watched = FundamentalsCompanies.Select(c => SecEdgarClient.NormalizeTicker(c.Ticker)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FundamentalsSearchResults.Clear();
        foreach (var company in found.Take(SearchLimit))
        {
            FundamentalsSearchResults.Add(new CompanySearchRow(company, watched.Contains(company.Ticker)));
        }

        SelectedSearchResult = null;
        FundamentalsSearchInfo = _listedCompanies.Count == 0
            ? "Lista spółek z SEC jeszcze niepobrana – Enter doda wpisany ticker"
            : found.Count > SearchLimit ? $"Pokazano pierwsze {SearchLimit} trafień – zawęź wyszukiwanie"
            : found.Count == 0 ? "Brak trafień – Enter doda wpisany tekst jako ticker"
            : $"Trafień: {found.Count}";
    }

    /// <summary>Lista spółek z bazy do pamięci (w tle) i przeliczenie wyników.</summary>
    private async Task ReloadListedCompaniesAsync()
    {
        _listedCompanies = await Task.Run(FundamentalsStore.ReadListedCompanies);
        var withSic = _listedCompanies.Count(c => c.Sic is not null);
        if (!_directoryRefreshing)
        {
            FundamentalsDirectoryStatus = _listedCompanies.Count == 0
                ? string.Empty
                : $"Spółek na liście SEC: {_listedCompanies.Count:N0}, z sektorem: {withSic:N0}";
        }

        UpdateSearchResults();
    }

    /// <summary>
    /// Lista spółek (co 7 dni), lista kodów SIC (co 30 dni) i spółki każdego kodu SIC (co 30 dni, wspólne z „Branżą”) –
    /// w tle po wejściu na zakładkę. Błąd przerywa (następna próba przy kolejnym wejściu).
    /// </summary>
    private async Task RefreshCompanyDirectoryAsync()
    {
        if (_directoryRefreshing)
        {
            return;
        }

        if (_listedCompanies.Count == 0)
        {
            await ReloadListedCompaniesAsync();
        }

        var userAgent = _settings.Fundamentals.SecUserAgent;
        if (string.IsNullOrWhiteSpace(userAgent) || !userAgent.Contains('@'))
        {
            return; // komunikat o kontakcie SEC pokazuje już odświeżanie spółek
        }

        _directoryRefreshing = true;
        var sec = new SecEdgarClient(userAgent);
        try
        {
            if (IsStale(FundamentalsStore.ListedKey, ListedMaxAge))
            {
                FundamentalsDirectoryStatus = "SEC: pobieranie listy spółek...";
                var listed = await sec.GetListedCompaniesAsync();
                if (listed.Value is not { } companies)
                {
                    FundamentalsDirectoryStatus = $"Lista spółek z SEC: {listed.Error}";
                    AppLog.Warning("Fundamenty", $"lista spółek z SEC: {listed.Error}");
                    return;
                }

                await Task.Run(() => FundamentalsStore.SaveListedCompanies(companies));
                AppLog.Info("Fundamenty", $"lista spółek z SEC: {companies.Count}");
                await ReloadListedCompaniesAsync();
            }

            if (IsStale(FundamentalsStore.SicCodesKey, SicCodesMaxAge))
            {
                var codes = await sec.GetSicCodesAsync();
                if (codes.Value is not { } list)
                {
                    FundamentalsDirectoryStatus = $"Kody SIC z SEC: {codes.Error}";
                    AppLog.Warning("Fundamenty", $"kody SIC z SEC: {codes.Error}");
                    return;
                }

                await Task.Run(() => FundamentalsStore.SaveSicCodes(list));
            }

            var pending = (await Task.Run(FundamentalsStore.ReadSicCodes))
                .Where(c => !SkippedSicCodes.Contains(c.Code) && IsStale($"sic:{c.Code}", SicListMaxAge))
                .ToList();
            if (pending.Count > 0)
            {
                AppLog.Info("Fundamenty", $"sektory spółek: pobieranie {pending.Count} kodów SIC");
            }

            for (var i = 0; i < pending.Count; i++)
            {
                var code = pending[i];
                FundamentalsDirectoryStatus = $"Sektory spółek: kod SIC {i + 1}/{pending.Count} ({code.Code})...";
                var companies = await sec.GetSicCompaniesAsync(code.Code, maxPages: 100);
                if (companies.Value is not { } map)
                {
                    FundamentalsDirectoryStatus = $"Sektory spółek: przerwano na kodzie {code.Code} – {companies.Error}";
                    AppLog.Warning("Fundamenty", $"sektory spółek: kod SIC {code.Code} – {companies.Error}");
                    return;
                }

                await Task.Run(() => FundamentalsStore.SaveSicCompanies(code.Code, map));
                if ((i + 1) % DirectoryReloadEvery == 0)
                {
                    _listedCompanies = await Task.Run(FundamentalsStore.ReadListedCompanies);
                    UpdateSearchResults();
                }
            }

            if (pending.Count > 0)
            {
                AppLog.Info("Fundamenty", "sektory spółek: pobrano");
            }
        }
        finally
        {
            _directoryRefreshing = false;
        }

        await ReloadListedCompaniesAsync();
    }
}

/// <summary>Wiersz wyników wyszukiwania (tekst) – spółka z listy SEC; <see cref="IsWatched"/> – już obserwowana.</summary>
public sealed class CompanySearchRow(ListedCompany company, bool isWatched)
{
    public ListedCompany Company { get; } = company;
    public string Ticker => Company.Ticker;
    public string Name => Company.Name;
    public string Exchange => Company.Exchange;
    public string Sector => Company.Sic is null ? "—" : Company.Sector;
    public string Industry => Company.Industry ?? "—";
    public bool IsWatched { get; } = isWatched;
    public string Watched => IsWatched ? "✓" : string.Empty;

    public string ToolTip => Company.Sic is null
        ? "Kod SIC jeszcze nieznany (pobierają się w tle)"
        : $"SIC {Company.Sic}: {Company.SicTitle}\nSektor: {Company.Sector} · Branża: {Company.Industry}\nDwuklik albo Enter – dodaj do obserwowanych";
}
