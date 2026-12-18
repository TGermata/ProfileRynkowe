using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Fundamenty – wyszukiwarka spółek: sektory z SIC, wyszukiwanie z filtrami, parsery list SEC i zapis w bazie.</summary>
public sealed class CompanySearchTests
{
    [Theory]
    [InlineData("3571", SicSectors.Technology)]        // AAPL
    [InlineData("7372", SicSectors.Technology)]        // MSFT
    [InlineData("3674", SicSectors.Technology)]        // NVDA
    [InlineData("2834", SicSectors.HealthCare)]        // JNJ
    [InlineData("6324", SicSectors.HealthCare)]        // UNH
    [InlineData("3841", SicSectors.HealthCare)]
    [InlineData("6021", SicSectors.Financials)]        // JPM
    [InlineData("6770", SicSectors.Financials)]        // SPAC
    [InlineData("6798", SicSectors.RealEstate)]        // O
    [InlineData("2911", SicSectors.Energy)]            // XOM
    [InlineData("1311", SicSectors.Energy)]
    [InlineData("4911", SicSectors.Utilities)]         // DUK
    [InlineData("4953", SicSectors.Industrials)]       // WM
    [InlineData("5331", SicSectors.ConsumerStaples)]   // WMT
    [InlineData("2840", SicSectors.ConsumerStaples)]   // PG
    [InlineData("2080", SicSectors.ConsumerStaples)]   // KO
    [InlineData("3711", SicSectors.ConsumerDiscretionary)] // TSLA
    [InlineData("5961", SicSectors.ConsumerDiscretionary)] // AMZN
    [InlineData("5812", SicSectors.ConsumerDiscretionary)] // MCD
    [InlineData("4813", SicSectors.Communication)]     // T
    [InlineData("7812", SicSectors.Communication)]
    [InlineData("3721", SicSectors.Industrials)]       // BA
    [InlineData("2810", SicSectors.Materials)]         // LIN
    [InlineData("1040", SicSectors.Materials)]
    [InlineData("9995", SicSectors.Other)]
    [InlineData("", SicSectors.Other)]
    [InlineData(null, SicSectors.Other)]
    public void Sector_FromSic(string? sic, string expected) => Assert.Equal(expected, SicSectors.Sector(sic));

    [Fact]
    public void Industry_IsSicMajorGroup_AndSectorListsItsIndustries()
    {
        Assert.Equal("Elektronika i półprzewodniki", SicSectors.Industry("3674"));
        Assert.Equal("Chemia i farmacja", SicSectors.Industry("2834"));
        Assert.Equal("Uprawy rolne", SicSectors.Industry("0100"));
        Assert.Null(SicSectors.Industry(null));
        Assert.Contains("Chemia i farmacja", SicSectors.IndustriesOf(SicSectors.HealthCare));
        Assert.Contains("Usługi dla firm i oprogramowanie", SicSectors.IndustriesOf(SicSectors.Technology));
        Assert.DoesNotContain("Banki", SicSectors.IndustriesOf(SicSectors.Technology));
        Assert.All(SicSectors.All, sector => Assert.NotEmpty(SicSectors.IndustriesOf(sector)));
    }

    private static readonly ListedCompany[] Companies =
    [
        new("AAPL", 320193, "Apple Inc.", "Nasdaq", "3571", "ELECTRONIC COMPUTERS"),
        new("APLE", 1418121, "Apple Hospitality REIT, Inc.", "NYSE", "6798", "REAL ESTATE INVESTMENT TRUSTS"),
        new("MSFT", 789019, "MICROSOFT CORP", "Nasdaq", "7372", "SERVICES-PREPACKAGED SOFTWARE"),
        new("MU", 723125, "MICRON TECHNOLOGY INC", "Nasdaq", "3674", "SEMICONDUCTORS"),
        new("BRK-B", 1067983, "BERKSHIRE HATHAWAY INC", "NYSE", "6331", null),
        new("JNJ", 200406, "JOHNSON & JOHNSON", "NYSE", "2834", null),
        new("PFE", 78003, "PFIZER INC", "NYSE", null, null),
        new("APPLX", 1, "Pineapple Holdings", "OTC", "2834", null),
    ];

    private static string[] Tickers(IEnumerable<ListedCompany> found) => [.. found.Select(c => c.Ticker)];

    [Fact]
    public void Search_RanksTickerThenNamePrefixThenWord_AndSkipsOtcByDefault()
    {
        Assert.Equal(["AAPL", "APLE"], Tickers(CompanySearch.Search(Companies, "apple", null, null, ExchangeFilter.Major)));
        Assert.Equal(["AAPL", "APLE", "APPLX"], Tickers(CompanySearch.Search(Companies, "apple", null, null, ExchangeFilter.All)));
        Assert.Equal("MU", CompanySearch.Search(Companies, "mu", null, null, ExchangeFilter.Major)[0].Ticker);
        Assert.Equal(["MSFT", "MU"], Tickers(CompanySearch.Search(Companies, "micro", null, null, ExchangeFilter.Major)));
        Assert.Equal(["BRK-B"], Tickers(CompanySearch.Search(Companies, "brk", null, null, ExchangeFilter.Major)));
        Assert.Equal(["BRK-B"], Tickers(CompanySearch.Search(Companies, "BRK.B", null, null, ExchangeFilter.Major)));
        Assert.Equal(["BRK-B"], Tickers(CompanySearch.Search(Companies, "hathaway", null, null, ExchangeFilter.Major)));
        Assert.Empty(CompanySearch.Search(Companies, "xyzzy", null, null, ExchangeFilter.All));
    }

    [Fact]
    public void Search_FiltersBySectorIndustryAndExchange()
    {
        Assert.Equal(["JNJ"], Tickers(CompanySearch.Search(Companies, "", SicSectors.HealthCare, null, ExchangeFilter.Major)));
        Assert.Equal(["APPLX", "JNJ"], Tickers(CompanySearch.Search(Companies, "", SicSectors.HealthCare, "Chemia i farmacja", ExchangeFilter.All)
            .OrderBy(c => c.Ticker)));
        Assert.Equal(["MU"], Tickers(CompanySearch.Search(Companies, "", null, "Elektronika i półprzewodniki", ExchangeFilter.Major)));
        Assert.Equal(["AAPL", "MSFT", "MU"], Tickers(CompanySearch.Search(Companies, "", null, null, ExchangeFilter.Nasdaq).OrderBy(c => c.Ticker)));
        Assert.Equal(["APPLX"], Tickers(CompanySearch.Search(Companies, "", null, null, ExchangeFilter.Otc)));
        Assert.Equal(2, CompanySearch.Search(Companies, "", null, null, ExchangeFilter.All, limit: 2).Count);
    }

    [Fact]
    public void ParseListedCompanies_UsesFieldOrder_AndNormalizesTickers()
    {
        const string json = """
            {"fields":["cik","name","ticker","exchange"],
             "data":[[320193,"Apple Inc.","AAPL","Nasdaq"],[1067983,"BERKSHIRE HATHAWAY INC","BRK.B","NYSE"],
                     [1067983,"BERKSHIRE HATHAWAY INC","BRK-B","NYSE"],[5,"No exchange","NOEX",null],["x","bad","BAD","NYSE"]]}
            """;
        var list = SecEdgarClient.ParseListedCompanies(json).Value!;
        Assert.Equal(["AAPL", "BRK-B", "NOEX"], list.Select(c => c.Ticker).OrderBy(t => t).ToArray());
        Assert.Equal("Nasdaq", list.Single(c => c.Ticker == "AAPL").Exchange);
        Assert.Equal("", list.Single(c => c.Ticker == "NOEX").Exchange);
        Assert.NotNull(SecEdgarClient.ParseListedCompanies("{}").Error);
    }

    [Fact]
    public void ParseSicCodes_ReadsHtmlTable()
    {
        const string html = """
            <table><thead><tr><th>SIC Code</th><th>Office</th><th>Industry Title</th></tr></thead><tbody>
            <tr><td>100</td><td>Industrial Applications and Services</td><td>AGRICULTURAL PRODUCTION-CROPS</td></tr>
            <tr>
              <td>3674</td>
              <td>Office of Manufacturing</td>
              <td><a href="#">SEMICONDUCTORS &amp; RELATED DEVICES</a></td>
            </tr></tbody></table>
            """;
        var codes = SecEdgarClient.ParseSicCodes(html);
        Assert.Equal(2, codes.Count);
        Assert.Equal(new SicCode("3674", "Office of Manufacturing", "SEMICONDUCTORS & RELATED DEVICES"), codes[1]);
    }

    [Fact]
    public void Store_ListedCompanies_JoinSicFromEdgarListAndWatchedCompanies()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fund-search-{Guid.NewGuid():N}.db");
        try
        {
            var store = new FundamentalsStore(path);
            store.SaveListedCompanies(
            [
                new ListedCompany("AAPL", 320193, "Apple Inc.", "Nasdaq", null, null),
                new ListedCompany("MSFT", 789019, "MICROSOFT CORP", "Nasdaq", null, null),
                new ListedCompany("ZZZ", 42, "Unknown", "OTC", null, null),
            ]);
            store.SaveSicCodes([new SicCode("3571", "Office of Technology", "ELECTRONIC COMPUTERS")]);
            store.SaveSicCompanies("3571", new Dictionary<long, string> { [320193] = "Apple Inc." });
            store.SaveCompany("MSFT", 789019, "MICROSOFT CORP");
            store.SaveCompanyInfo("MSFT", "7372", "SERVICES-PREPACKAGED SOFTWARE", "0630");

            var listed = store.ReadListedCompanies().ToDictionary(c => c.Ticker);
            Assert.Equal(3, listed.Count);
            Assert.Equal("3571", listed["AAPL"].Sic);
            Assert.Equal("ELECTRONIC COMPUTERS", listed["AAPL"].SicTitle);
            Assert.Equal(SicSectors.Technology, listed["AAPL"].Sector);
            Assert.Equal("7372", listed["MSFT"].Sic);
            Assert.Null(listed["ZZZ"].Sic);
            Assert.NotNull(store.GetFetchedAt(FundamentalsStore.ListedKey));
            Assert.NotNull(store.GetFetchedAt(FundamentalsStore.SicCodesKey));

            store.SaveListedCompanies([new ListedCompany("AAPL", 320193, "Apple Inc.", "Nasdaq", null, null)]);
            Assert.Single(store.ReadListedCompanies());

            store.SavePeers("3571", [new IndustryPeer(1, "DELL", "Dell", 1), new IndustryPeer(2, "SMCI", "Super Micro", 2)]);
            Assert.Equal(["DELL", "SMCI"], store.ReadPeers("3571").Select(p => p.Ticker).ToArray());
            store.SavePeers("3571", [new IndustryPeer(2, "SMCI", "Super Micro", 1)]);
            Assert.Equal("SMCI", Assert.Single(store.ReadPeers("3571")).Ticker);
            Assert.Empty(store.ReadPeers("9999"));
            Assert.Equal("AAPL", store.ReadListedTickersByCik()[320193]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
