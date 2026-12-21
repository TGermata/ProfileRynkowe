using System.Collections.ObjectModel;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” – porównanie z branżą: spółki z tym samym kodem SIC (lista EDGAR, bufor 30 dni) i wartości
/// pozycji za ostatni kwartał kalendarzowy dla wszystkich spółek (SEC „frames”, bufor 7 dni). Ładowane dopiero po
/// otwarciu podzakładki „Branża”.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan SicListMaxAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan FrameMaxAge = TimeSpan.FromDays(7);

    /// <summary>Najwięcej spółek z branży na liście (od największych przychodów; bieżąca spółka zawsze).</summary>
    private const int MaxPeersShown = 60;

    /// <summary>Pozycje „frames” potrzebne do porównania (tag us-gaap, w kolejności pierwszeństwa dla przychodów).</summary>
    private static readonly string[] RevenueTags = ["Revenues", "RevenueFromContractWithCustomerExcludingAssessedTax"];

    private string _fundamentalsIndustryInfo = string.Empty;
    private bool _industryLoading;

    /// <summary>Wskaźniki spółki na tle branży.</summary>
    public ObservableCollection<IndustryStatView> FundamentalsIndustryStats { get; } = [];

    /// <summary>Spółki z branży (od największych przychodów).</summary>
    public ObservableCollection<PeerView> FundamentalsPeers { get; } = [];

    /// <summary>Opis branży, kwartał i liczba spółek albo stan pobierania.</summary>
    public string FundamentalsIndustryInfo
    {
        get => _fundamentalsIndustryInfo;
        private set => SetProperty(ref _fundamentalsIndustryInfo, value);
    }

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
            var ticker = SecEdgarClient.NormalizeTicker(row.Ticker);
            var company = FundamentalsStore.GetCompany(ticker);
            if (company is null || company.Sic.Length == 0)
            {
                FundamentalsIndustryInfo = "Brak kodu branży (SIC) – kliknij „Odśwież”, żeby pobrać dane spółki z SEC.";
                return;
            }

            var sec = new SecEdgarClient(_settings.Fundamentals.SecUserAgent);
            var (year, quarter) = IndustryComparison.LatestReportedQuarter(DateOnly.FromDateTime(DateTime.Today));
            var period = IndustryComparison.FramePeriod(year, quarter);
            var yearAgo = IndustryComparison.FramePeriod(year - 1, quarter);
            var label = $"SIC {company.Sic} – {company.SicDescription}, kwartał kalendarzowy {quarter}/{year}";

            if (IsStale($"sic:{company.Sic}", SicListMaxAge))
            {
                FundamentalsIndustryInfo = $"{label}: pobieranie listy spółek z branży...";
                var list = await sec.GetSicCompaniesAsync(company.Sic);
                if (list.Value is { } companies)
                {
                    await Task.Run(() => FundamentalsStore.SaveSicCompanies(company.Sic, companies));
                }
                else
                {
                    FundamentalsIndustryInfo = $"{label}: {list.Error}";
                    return;
                }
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

                FundamentalsIndustryInfo = $"{label}: pobieranie {tag} {framePeriod}...";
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
                    FundamentalsIndustryInfo = $"{label}: {frame.Error}";
                    return;
                }
            }

            var data = new FrameData(
                Merge(RevenueTags.Select(t => FundamentalsStore.ReadFrame(t, "USD", period))),
                Merge(RevenueTags.Select(t => FundamentalsStore.ReadFrame(t, "USD", yearAgo))),
                FundamentalsStore.ReadFrame("GrossProfit", "USD", period),
                FundamentalsStore.ReadFrame("OperatingIncomeLoss", "USD", period),
                FundamentalsStore.ReadFrame("NetIncomeLoss", "USD", period),
                FundamentalsStore.ReadFrame("ResearchAndDevelopmentExpense", "USD", period));

            var sicCompanies = new Dictionary<long, string>(FundamentalsStore.ReadSicCompanies(company.Sic));
            sicCompanies.TryAdd(company.Cik, company.Name);
            var peers = IndustryComparison.Peers(sicCompanies, data);
            if (!ReferenceEquals(row, _selectedFundamentalsCompany))
            {
                return; // w międzyczasie wybrano inną spółkę
            }

            foreach (var stat in IndustryComparison.Stats(peers, company.Cik))
            {
                FundamentalsIndustryStats.Add(new IndustryStatView(stat));
            }

            foreach (var peer in peers.Take(MaxPeersShown).Concat(peers.Where(p => p.Cik == company.Cik)).Distinct())
            {
                FundamentalsPeers.Add(new PeerView(peer, peer.Cik == company.Cik));
            }

            FundamentalsIndustryInfo = peers.Any(p => p.Cik == company.Cik)
                ? $"{label} · {peers.Count} spółek z danymi"
                : $"{label} · {peers.Count} spółek z danymi – brak danych tej spółki za ten kwartał (inny rok obrotowy albo brak raportu)";
        }
        finally
        {
            _industryLoading = false;
        }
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

/// <summary>Wskaźnik na tle branży (tekst).</summary>
public sealed class IndustryStatView(IndustryStat stat)
{
    public string Name { get; } = stat.Name;
    public string Company { get; } = FundamentalsFormat.Ratio(stat.Company, stat.Format);
    public string Median { get; } = FundamentalsFormat.Ratio(stat.Median, stat.Format);
    public string Percentile { get; } = stat.Percentile is { } p ? $"{p * 100:0}" : "—";
    public string Count { get; } = stat.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>1 = spółka w górnej ćwiartce, −1 = w dolnej, 0 = pośrodku albo brak danych.</summary>
    public int Sign { get; } = stat.Percentile switch { >= 0.75 => 1, <= 0.25 => -1, _ => 0 };
}

/// <summary>Spółka z branży (tekst); <see cref="IsCurrent"/> – wybrana spółka.</summary>
public sealed class PeerView(PeerCompany peer, bool isCurrent)
{
    public string Name { get; } = peer.Name;
    public bool IsCurrent { get; } = isCurrent;
    public string Revenue { get; } = FundamentalsFormat.Money(peer.Revenue);
    public string RevenueYoY { get; } = FundamentalsFormat.Percent(peer.RevenueYoY, signed: true);
    public string GrossMargin { get; } = FundamentalsFormat.Percent(peer.GrossMargin);
    public string OperatingMargin { get; } = FundamentalsFormat.Percent(peer.OperatingMargin);
    public string NetMargin { get; } = FundamentalsFormat.Percent(peer.NetMargin);
    public string Rnd { get; } = FundamentalsFormat.Percent(peer.RndShare);
}
