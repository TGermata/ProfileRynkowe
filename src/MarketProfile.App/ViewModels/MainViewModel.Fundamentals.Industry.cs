using System.Collections.ObjectModel;
using System.Globalization;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” – porównanie z branżą: spółki z tym samym kodem SIC (lista EDGAR, bufor 30 dni) i wartości
/// pozycji za ostatni kwartał kalendarzowy dla wszystkich spółek (SEC „frames”, bufor 7 dni), a do tego pełne dane
/// 10 największych notowanych konkurentów z bazy (pobierane w tle – <see cref="RefreshIndustryPeersAsync"/>):
/// wszystkie wskaźniki z zakładki „Wskaźniki”. Ładowane po otwarciu podzakładki „Branża”.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan SicListMaxAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan FrameMaxAge = TimeSpan.FromDays(7);

    /// <summary>Najwięcej spółek z branży na liście (od największych przychodów; bieżąca spółka zawsze).</summary>
    private const int MaxPeersShown = 60;

    /// <summary>Konkurentów w pełnym porównaniu (wskaźniki z bazy).</summary>
    private const int ComparedPeers = 10;

    private const string FrameKeyPrefix = "frame:";
    private const string PeerRatioKeyPrefix = "ratio:";

    /// <summary>Pozycje „frames” potrzebne do porównania (tag us-gaap, w kolejności pierwszeństwa dla przychodów).</summary>
    private static readonly string[] RevenueTags = ["Revenues", "RevenueFromContractWithCustomerExcludingAssessedTax"];

    private string _fundamentalsIndustryInfo = string.Empty;
    private bool _industryLoading;
    private readonly HashSet<string> _peersRequested = []; // kody SIC, dla których „Branża” już zleciła pobranie konkurentów
    private IReadOnlyList<PeerCompany> _industryPeers = [];
    private long _industryCik;
    private string _industryCompanyName = string.Empty;
    private IReadOnlySet<long> _industryListedCiks = new HashSet<long>();
    private IReadOnlyList<double?> _industryCompanyRatios = [];
    private IReadOnlyList<(string Name, IReadOnlyList<double?> Ratios)> _industryPeerRatios = [];
    private IReadOnlyList<BarChartItem> _industryBars = [];
    private string _industryBarsNote = string.Empty;
    private IndustryStatView? _selectedIndustryStat;

    /// <summary>Słupki: wybrana spółka, mediana i 10 największych notowanych spółek z kodu SIC.</summary>
    public IReadOnlyList<BarChartItem> FundamentalsIndustryBars
    {
        get => _industryBars;
        private set => SetProperty(ref _industryBars, value);
    }

    /// <summary>Podpis pod wykresem słupkowym (pominięte spółki bez danych).</summary>
    public string FundamentalsIndustryBarsNote
    {
        get => _industryBarsNote;
        private set => SetProperty(ref _industryBarsNote, value);
    }

    /// <summary>Wskaźniki do wyboru nad wykresem słupkowym: dane zbiorcze całej branży i wskaźniki konkurentów.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> IndustryMetricOptions { get; } =
    [
        .. IndustryComparison.StatMetrics.Append(IndustryMetric.Revenue)
            .Select(m => new KeyValuePair<string, string>(FrameKeyPrefix + m, $"Cała branża · {IndustryComparison.Name(m)}")),
        .. FundamentalRatios.All.Select(r => new KeyValuePair<string, string>(PeerRatioKeyPrefix + r.Symbol, $"10 największych · {r.Name}")),
    ];

    /// <summary>Wskaźnik na wykresie słupkowym: „frame:NetMargin” albo „ratio:ROE” (zapamiętany w ustawieniach).</summary>
    public string IndustryChartMetric
    {
        get
        {
            var key = _settings.Fundamentals.IndustryChartMetric;
            key = key.Contains(':') ? key : FrameKeyPrefix + key; // zapis sprzed wskaźników konkurentów: „NetMargin”
            return IndustryMetricOptions.Any(o => o.Key == key) ? key : FrameKeyPrefix + IndustryMetric.NetMargin;
        }
        set
        {
            if (value is null || value == IndustryChartMetric)
            {
                return;
            }

            SaveFundamentalsSettings(_settings.Fundamentals with { IndustryChartMetric = value });
            OnPropertyChanged();
            _selectedIndustryStat = FundamentalsIndustryStats.FirstOrDefault(s => s.Key == value); // lista ↔ wiersz tabeli
            OnPropertyChanged(nameof(SelectedIndustryStat));
            UpdateIndustryBars();
        }
    }

    public string FundamentalsIndustryChartTitle => "Na tle branży";

    /// <summary>Podział wysokości tabel w „Branży” (udział tabeli wskaźników, zapamiętany po przeciągnięciu paska).</summary>
    public double FundamentalsIndustrySplit
    {
        get => _settings.Fundamentals.IndustrySplit;
        set
        {
            var share = Math.Clamp(value, 0.1, 0.9);
            if (Math.Abs(share - _settings.Fundamentals.IndustrySplit) > 0.001)
            {
                SaveFundamentalsSettings(_settings.Fundamentals with { IndustrySplit = share });
            }
        }
    }

    /// <summary>Zaznaczony wiersz tabeli statystyk – kliknięcie pokazuje wskaźnik na wykresie słupkowym.</summary>
    public IndustryStatView? SelectedIndustryStat
    {
        get => _selectedIndustryStat;
        set
        {
            if (SetProperty(ref _selectedIndustryStat, value) && value is not null)
            {
                IndustryChartMetric = value.Key;
            }
        }
    }

    /// <summary>Prawy panel: wykres słupkowy branży (gdy otwarta podzakładka „Branża”).</summary>
    public bool IsIndustryChartShown => _fundamentalsDetailTab == FundamentalsIndustryDetailTab;

    /// <summary>Prawy panel: wykres serii albo cena (poza podzakładką „Branża”).</summary>
    public bool IsSeriesPanelShown => !IsIndustryChartShown;

    /// <summary>Wskaźniki spółki na tle branży (dane zbiorcze) i konkurentów (pełne dane).</summary>
    public ObservableCollection<IndustryStatView> FundamentalsIndustryStats { get; } = [];

    /// <summary>Spółki z branży (od największych przychodów).</summary>
    public ObservableCollection<PeerView> FundamentalsPeers { get; } = [];

    /// <summary>Opis branży, kwartał i liczba spółek albo stan pobierania.</summary>
    public string FundamentalsIndustryInfo
    {
        get => _fundamentalsIndustryInfo;
        private set => SetProperty(ref _fundamentalsIndustryInfo, value);
    }

    /// <summary>Słupki dla bieżących spółek branży i wskaźnika.</summary>
    private void UpdateIndustryBars()
    {
        var key = IndustryChartMetric;
        if (_industryPeers.Count == 0)
        {
            FundamentalsIndustryBars = [];
            FundamentalsIndustryBarsNote = string.Empty;
            return;
        }

        if (key.StartsWith(PeerRatioKeyPrefix, StringComparison.Ordinal))
        {
            UpdatePeerRatioBars(key[PeerRatioKeyPrefix.Length..]);
            return;
        }

        var metric = Enum.TryParse<IndustryMetric>(key[FrameKeyPrefix.Length..], out var m) ? m : IndustryMetric.NetMargin;
        var stat = IndustryComparison.Stats(_industryPeers, _industryCik).FirstOrDefault(s => s.Metric == metric);
        var result = IndustryComparison.Bars(_industryPeers, _industryCik, metric, ComparedPeers,
            _industryListedCiks.Count > 0 ? _industryListedCiks : null);
        string Format(double v) => metric == IndustryMetric.Revenue ? FundamentalsFormat.Money(v) : FundamentalsFormat.Percent(v);
        var name = IndustryComparison.Name(metric);
        FundamentalsIndustryBars =
        [
            .. result.Bars.Select(bar => new BarChartItem(bar.Name, bar.Value, Format(bar.Value), bar.Kind, bar.Kind switch
            {
                IndustryBarKind.Median => $"Mediana branży: {Format(bar.Value)}\n{name} – połowa spółek z danymi ma więcej, połowa mniej" +
                                          (stat is null ? string.Empty : $" ({stat.Count} spółek)"),
                IndustryBarKind.Company => $"{bar.Name} (wybrana spółka)\n{name}: {Format(bar.Value)}" +
                                           (stat?.Percentile is { } p ? $"\nPercentyl w branży: {Pct(p)} – więcej niż u {Pct(p)}% spółek" : string.Empty),
                _ => $"{bar.Name}\n{name}: {Format(bar.Value)}",
            })),
        ];
        FundamentalsIndustryBarsNote = string.Join(" · ", new[]
        {
            $"Dane zbiorcze SEC za kwartał: {ComparedPeers} największych notowanych spółek branży, wybrana spółka i mediana całej branży",
            result.SkippedWithoutData > 0 ? $"bez danych: {result.SkippedWithoutData} spółek branży" : null,
            result.Bars.Any(b => b.Kind == IndustryBarKind.Company) ? null : "brak wartości wybranej spółki za ten kwartał",
        }.Where(t => t is not null));
    }

    /// <summary>Słupki wskaźnika z zakładki „Wskaźniki” (TTM, ostatnia cena) dla spółki i konkurentów z bazy.</summary>
    private void UpdatePeerRatioBars(string symbol)
    {
        var index = FundamentalRatios.All.ToList().FindIndex(r => r.Symbol == symbol);
        if (index < 0)
        {
            FundamentalsIndustryBars = [];
            return;
        }

        if (_industryPeerRatios.Count == 0)
        {
            FundamentalsIndustryBars = [];
            FundamentalsIndustryBarsNote = "Dane konkurentów jeszcze niepobrane – pobierają się w tle (SEC i ceny z IB)";
            return;
        }

        var definition = FundamentalRatios.All[index];
        var stat = IndustryComparison.PeerRatios(_industryCompanyRatios, [.. _industryPeerRatios.Select(p => p.Ratios)])[index];
        var result = IndustryComparison.RatioBars(_industryCompanyName, _industryCompanyRatios, _industryPeerRatios, index);
        string Format(double v) => FundamentalsFormat.Ratio(v, definition.Format);
        FundamentalsIndustryBars =
        [
            .. result.Bars.Select(bar => new BarChartItem(bar.Name, bar.Value, Format(bar.Value), bar.Kind, bar.Kind switch
            {
                IndustryBarKind.Median => $"Mediana {stat.Count} konkurentów z danymi: {Format(bar.Value)}\n{definition.Name}",
                IndustryBarKind.Company => $"{bar.Name} (wybrana spółka)\n{definition.Name}: {Format(bar.Value)}" +
                                           (stat.Rank is { } rank ? $"\nMiejsce {rank}. z {stat.Count + 1} (od najwyższej wartości)" : string.Empty),
                _ => $"{bar.Name}\n{definition.Name}: {Format(bar.Value)}",
            })),
        ];
        FundamentalsIndustryBarsNote = string.Join(" · ", new[]
        {
            $"{ComparedPeers} największych notowanych konkurentów (dane z bazy, TTM, ostatnia cena z IB) i ich mediana",
            result.SkippedWithoutData > 0 ? $"bez wartości: {result.SkippedWithoutData} konkurentów" : null,
            result.Bars.Any(b => b.Kind == IndustryBarKind.Company) ? null : "brak wartości wybranej spółki",
        }.Where(t => t is not null));
    }

    private static string Pct(double fraction) => (fraction * 100).ToString("0", CultureInfo.InvariantCulture);

    private async Task LoadIndustryAsync(FundamentalsCompanyRow row)
    {
        if (_industryLoading)
        {
            return;
        }

        _industryLoading = true;
        try
        {
            FundamentalsIndustryStats.Clear();
            FundamentalsPeers.Clear();
            _industryPeers = [];
            _industryPeerRatios = [];
            UpdateIndustryBars();
            var ticker = SecEdgarClient.NormalizeTicker(row.Ticker);
            var company = FundamentalsStore.GetCompany(ticker);
            if (company is null || company.Sic.Length == 0)
            {
                FundamentalsIndustryInfo = "Brak kodu branży (SIC) – kliknij „Odśwież”, żeby pobrać dane spółki z SEC.";
                return;
            }

            var sec = new SecEdgarClient(_settings.Fundamentals.SecUserAgent);
            var industry = await EnsureIndustryDataAsync(sec, company, text => FundamentalsIndustryInfo = text);
            if (industry is null)
            {
                return; // błąd – w FundamentalsIndustryInfo
            }

            var (peers, year, quarter, label) = industry.Value;
            var fromSeries = false;
            if (peers.All(p => p.Cik != company.Cik) &&
                IndustryComparison.FromSeries(company.Cik, company.Name, row.Series, year, quarter) is { } own)
            {
                peers = [.. peers.Append(own).OrderByDescending(p => p.Revenue)]; // brak we „frames” – z raportów spółki
                fromSeries = true;
            }

            // Pełne dane konkurentów z bazy (pobierane w tle).
            var stored = FundamentalsStore.ReadPeers(company.Sic).Where(p => p.Cik != company.Cik).Take(ComparedPeers).ToList();
            var peerRows = await Task.Run(() => stored.Select(p => (Peer: p, Row: LoadPeerRow(p.Ticker))).ToList());
            if (!ReferenceEquals(row, _selectedFundamentalsCompany))
            {
                return; // w międzyczasie wybrano inną spółkę
            }

            _industryPeers = peers;
            _industryCik = company.Cik;
            _industryCompanyName = company.Name;
            _industryListedCiks = FundamentalsStore.ReadListedTickersByCik().Keys.ToHashSet();
            _industryCompanyRatios = LatestRatios(row);
            _industryPeerRatios = [.. peerRows.Where(p => !p.Row.Series.IsEmpty).Select(p => (p.Peer.Name, LatestRatios(p.Row)))];

            foreach (var stat in IndustryComparison.Stats(peers, company.Cik))
            {
                FundamentalsIndustryStats.Add(IndustryStatView.FromFrames(stat));
            }

            if (_industryPeerRatios.Count > 0)
            {
                foreach (var stat in IndustryComparison.PeerRatios(_industryCompanyRatios, [.. _industryPeerRatios.Select(p => p.Ratios)]))
                {
                    FundamentalsIndustryStats.Add(IndustryStatView.FromPeers(stat));
                }
            }

            _selectedIndustryStat = FundamentalsIndustryStats.FirstOrDefault(s => s.Key == IndustryChartMetric);
            OnPropertyChanged(nameof(SelectedIndustryStat));
            UpdateIndustryBars();

            var full = peerRows.Where(p => !p.Row.Series.IsEmpty).ToDictionary(p => p.Peer.Cik, p => p.Row);
            full[company.Cik] = row;
            foreach (var peer in peers.Take(MaxPeersShown).Concat(peers.Where(p => p.Cik == company.Cik)).Distinct())
            {
                FundamentalsPeers.Add(new PeerView(peer, peer.Cik == company.Cik, full.GetValueOrDefault(peer.Cik)));
            }

            var peersState = stored.Count == 0
                ? "konkurenci: pobieranie w tle"
                : $"pełne dane {_industryPeerRatios.Count} z {stored.Count} największych konkurentów";
            FundamentalsIndustryInfo = fromSeries
                ? $"{label} · {peers.Count} spółek z danymi (wartości tej spółki z jej raportów – kwartał obrachunkowy najbliższy kalendarzowemu) · {peersState}"
                : peers.Any(p => p.Cik == company.Cik)
                ? $"{label} · {peers.Count} spółek z danymi · {peersState}"
                : $"{label} · {peers.Count} spółek z danymi – brak danych tej spółki za ten kwartał (inny rok obrotowy albo brak raportu) · {peersState}";

            if (stored.Count == 0 && _peersRequested.Add(company.Sic))
            {
                RunSafely(RefreshFundamentalsAsync(force: false), "Fundamenty – konkurenci"); // wyznaczy i pobierze konkurentów
            }
        }
        finally
        {
            _industryLoading = false;
        }
    }

    /// <summary>Wskaźniki „Teraz”: ostatni kwartał spółki i ostatnia cena (jak kolumna „Teraz” w „Wskaźnikach”).</summary>
    private static IReadOnlyList<double?> LatestRatios(FundamentalsCompanyRow row)
    {
        var ends = FundamentalAnalysis.QuarterEnds(row.Series);
        return ends.Count == 0 ? [] : FundamentalRatios.Compute(row.Series, ends[^1], row.LastPrice);
    }

    /// <summary>
    /// Lista spółek z kodu SIC (bufor 30 dni) i „frames” ostatniego kwartału (bufor 7 dni) – pobiera brakujące.
    /// Zwraca spółki branży z przychodami (od największej), kwartał i opis; null – błąd (opisany przez <paramref name="progress"/>).
    /// </summary>
    private async Task<(IReadOnlyList<PeerCompany> Peers, int Year, int Quarter, string Label)?> EnsureIndustryDataAsync(
        SecEdgarClient sec, StoredCompany company, Action<string> progress)
    {
        var (year, quarter) = IndustryComparison.LatestReportedQuarter(DateOnly.FromDateTime(DateTime.Today));
        var period = IndustryComparison.FramePeriod(year, quarter);
        var yearAgo = IndustryComparison.FramePeriod(year - 1, quarter);
        var label = $"SIC {company.Sic} – {company.SicDescription}, kwartał kalendarzowy {quarter}/{year}";

        if (IsStale($"sic:{company.Sic}", SicListMaxAge))
        {
            progress($"{label}: pobieranie listy spółek z branży...");
            var list = await sec.GetSicCompaniesAsync(company.Sic);
            if (list.Value is not { } companies)
            {
                progress($"{label}: {list.Error}");
                return null;
            }

            await Task.Run(() => FundamentalsStore.SaveSicCompanies(company.Sic, companies));
        }

        var frames = new List<(string Tag, string Period)>();
        frames.AddRange(RevenueTags.Select(t => (t, period)));
        frames.AddRange(RevenueTags.Select(t => (t, yearAgo)));
        frames.AddRange(new[] { "GrossProfit", "OperatingIncomeLoss", "NetIncomeLoss", "ResearchAndDevelopmentExpense" }.Select(t => (t, period)));
        foreach (var (tag, framePeriod) in frames)
        {
            if (!IsStale($"frame:{tag}:USD:{framePeriod}", FrameMaxAge))
            {
                continue;
            }

            progress($"{label}: pobieranie {tag} {framePeriod}...");
            var frame = await sec.GetFrameAsync(tag, "USD", framePeriod);
            if (frame.Value is { } values)
            {
                await Task.Run(() => FundamentalsStore.SaveFrame(tag, "USD", framePeriod, values));
            }
            else if (frame.Error?.Contains("nie ma danych", StringComparison.Ordinal) == true)
            {
                await Task.Run(() => FundamentalsStore.SaveFrame(tag, "USD", framePeriod, new Dictionary<long, double>())); // brak = pusty
            }
            else
            {
                progress($"{label}: {frame.Error}");
                return null;
            }
        }

        var peers = await Task.Run(() =>
        {
            var data = new FrameData(
                Merge(RevenueTags.Select(t => FundamentalsStore.ReadFrame(t, "USD", period))),
                Merge(RevenueTags.Select(t => FundamentalsStore.ReadFrame(t, "USD", yearAgo))),
                FundamentalsStore.ReadFrame("GrossProfit", "USD", period),
                FundamentalsStore.ReadFrame("OperatingIncomeLoss", "USD", period),
                FundamentalsStore.ReadFrame("NetIncomeLoss", "USD", period),
                FundamentalsStore.ReadFrame("ResearchAndDevelopmentExpense", "USD", period));
            var sicCompanies = new Dictionary<long, string>(FundamentalsStore.ReadSicCompanies(company.Sic));
            sicCompanies.TryAdd(company.Cik, company.Name);
            return IndustryComparison.Peers(sicCompanies, data);
        });
        return (peers, year, quarter, label);
    }

    private bool IsStale(string key, TimeSpan maxAge) =>
        FundamentalsStore.GetFetchedAt(key) is not { } at || DateTimeOffset.UtcNow - at > maxAge;

    /// <summary>Łączy wartości kilku tagów: pierwszy tag ma pierwszeństwo, kolejne uzupełniają brakujące spółki.</summary>
    private static Dictionary<long, double> Merge(IEnumerable<IReadOnlyDictionary<long, double>> frames)
    {
        var result = new Dictionary<long, double>();
        foreach (var frame in frames)
        {
            foreach (var (cik, value) in frame)
            {
                result.TryAdd(cik, value);
            }
        }

        return result;
    }
}

/// <summary>Wskaźnik na tle branży (tekst): wiersz danych zbiorczych („frame:…”) albo wskaźnik wobec konkurentów („ratio:…”).</summary>
public sealed class IndustryStatView
{
    private IndustryStatView(string key, string group, string name, string company, string median, string percentile, int count, double? fraction)
    {
        Key = key;
        Group = group;
        Name = name;
        Company = company;
        Median = median;
        Percentile = percentile;
        Count = count.ToString(CultureInfo.InvariantCulture);
        Sign = fraction switch { >= 0.75 => 1, <= 0.25 => -1, _ => 0 };
    }

    public static IndustryStatView FromFrames(IndustryStat stat) => new(
        "frame:" + stat.Metric, "cała branża", stat.Name, FundamentalsFormat.Ratio(stat.Company, stat.Format),
        FundamentalsFormat.Ratio(stat.Median, stat.Format), stat.Percentile is { } p ? $"{p * 100:0}" : "—", stat.Count, stat.Percentile);

    public static IndustryStatView FromPeers(PeerRatioStat stat)
    {
        var symbol = FundamentalRatios.All[stat.Index].Symbol;
        // Kolor: wyżej = lepiej, poza wskaźnikami, gdzie lepiej mniej (dług, rotacja, rozwodnienie), i neutralnymi (koszty R&D, SG&A).
        var fraction = symbol switch
        {
            "RD" or "SGA" => null,
            "DLUG_NETTO_EBITDA" or "DLUG_KAPITAL" or "DSO" or "DNI_ZAPASOW" or "SBC" or "ZMIANA_AKCJI" => 1 - stat.Percentile,
            _ => stat.Percentile,
        };
        return new IndustryStatView("ratio:" + symbol, "10 największych", stat.Name, FundamentalsFormat.Ratio(stat.Company, stat.Format),
            FundamentalsFormat.Ratio(stat.Median, stat.Format), stat.Rank is { } rank ? $"{rank}. z {stat.Count + 1}" : "—", stat.Count, fraction);
    }

    /// <summary>Klucz wskaźnika wykresu słupkowego.</summary>
    public string Key { get; }

    /// <summary>Z czym porównanie: „cała branża” (dane zbiorcze SEC) albo „10 największych” (konkurenci z bazy).</summary>
    public string Group { get; }

    public string Name { get; }
    public string Company { get; }
    public string Median { get; }

    /// <summary>Percentyl w branży albo miejsce wśród konkurentów (od najwyższej wartości).</summary>
    public string Percentile { get; }

    public string Count { get; }

    /// <summary>1 = spółka w lepszej ćwiartce, −1 = w gorszej, 0 = pośrodku, wskaźnik neutralny albo brak danych.</summary>
    public int Sign { get; }
}

/// <summary>Spółka z branży (tekst); <see cref="IsCurrent"/> – wybrana spółka; wycena i ROE – gdy jej pełne dane są w bazie.</summary>
public sealed class PeerView(PeerCompany peer, bool isCurrent, FundamentalsCompanyRow? full)
{
    private static readonly int RoeIndex = FundamentalRatios.All.ToList().FindIndex(r => r.Symbol == "ROE");

    public string Name { get; } = peer.Name;
    public bool IsCurrent { get; } = isCurrent;
    public string Revenue { get; } = FundamentalsFormat.Money(peer.Revenue);
    public string RevenueYoY { get; } = FundamentalsFormat.Percent(peer.RevenueYoY, signed: true);
    public string GrossMargin { get; } = FundamentalsFormat.Percent(peer.GrossMargin);
    public string OperatingMargin { get; } = FundamentalsFormat.Percent(peer.OperatingMargin);
    public string NetMargin { get; } = FundamentalsFormat.Percent(peer.NetMargin);
    public string Rnd { get; } = FundamentalsFormat.Percent(peer.RndShare);
    public string MarketCap { get; } = full?.MarketCap ?? string.Empty;
    public string Pe { get; } = full?.Pe ?? string.Empty;

    public string Roe { get; } = full is null || FundamentalAnalysis.QuarterEnds(full.Series) is not { Count: > 0 } ends
        ? string.Empty
        : FundamentalsFormat.Ratio(FundamentalRatios.Compute(full.Series, ends[^1], full.LastPrice)[RoeIndex], FundamentalRatios.All[RoeIndex].Format);
}
