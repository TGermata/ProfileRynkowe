using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;
using Microsoft.Data.Sqlite;

namespace MarketProfile.Core.Tests;

/// <summary>Fundamenty, etap 2: submissions, formularz 4, frames, lista SIC, wskaźniki, daty wyników, insiderzy, branża, migracja.</summary>
public sealed class FundamentalsStage2Tests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private const string Submissions = """
        {"cik":"0000320193","sic":"3571","sicDescription":"Electronic Computers","fiscalYearEnd":"0925","name":"Apple Inc.",
         "filings":{"recent":{
           "accessionNumber":["0001140361-26-047716","0000320193-26-000024","0000320193-26-000020"],
           "filingDate":["2026-12-10","2026-11-02","2026-10-01"],
           "acceptanceDateTime":["2026-12-10T22:05:11.000Z","2026-11-02T21:30:23.000Z","2026-10-01T12:00:00.000Z"],
           "form":["4","8-K","8-K"],
           "items":["","2.02,9.01","5.02"],
           "primaryDocument":["xslF345X06/form4.xml","aapl-20261102.htm","x.htm"]},
          "files":[]}}
        """;

    /// <summary>Formularz 4 jak z EDGAR (flagi „true/false” bez &lt;value&gt;, kwoty w &lt;value&gt;, 10b5-1 w przypisie).</summary>
    private const string Form4 = """
        <?xml version="1.0"?>
        <ownershipDocument>
          <schemaVersion>X0609</schemaVersion><documentType>4</documentType>
          <reportingOwner>
            <reportingOwnerId><rptOwnerCik>0001780525</rptOwnerCik><rptOwnerName>Newstead Jennifer</rptOwnerName></reportingOwnerId>
            <reportingOwnerRelationship><isDirector>false</isDirector><isOfficer>true</isOfficer>
              <isTenPercentOwner>false</isTenPercentOwner><isOther>false</isOther><officerTitle>SVP, GC and Government Affairs</officerTitle>
            </reportingOwnerRelationship>
          </reportingOwner>
          <nonDerivativeTable>
            <nonDerivativeTransaction>
              <securityTitle><value>Common Stock</value><footnoteId id="F1"/></securityTitle>
              <transactionDate><value>2026-12-08</value></transactionDate>
              <transactionCoding><transactionFormType>4</transactionFormType><transactionCode>S</transactionCode></transactionCoding>
              <transactionAmounts><transactionShares><value>2398</value></transactionShares>
                <transactionPricePerShare><value>350.37</value></transactionPricePerShare>
                <transactionAcquiredDisposedCode><value>D</value></transactionAcquiredDisposedCode></transactionAmounts>
              <postTransactionAmounts><sharesOwnedFollowingTransaction><value>18006</value></sharesOwnedFollowingTransaction></postTransactionAmounts>
            </nonDerivativeTransaction>
            <nonDerivativeTransaction>
              <transactionDate><value>2026-12-09</value></transactionDate>
              <transactionCoding><transactionCode>P</transactionCode></transactionCoding>
              <transactionAmounts><transactionShares><value>100</value></transactionShares>
                <transactionPricePerShare><value>340</value></transactionPricePerShare>
                <transactionAcquiredDisposedCode><value>A</value></transactionAcquiredDisposedCode></transactionAmounts>
            </nonDerivativeTransaction>
          </nonDerivativeTable>
          <footnotes><footnote id="F1">This transaction was made pursuant to a Rule 10b5-1 trading plan.</footnote></footnotes>
        </ownershipDocument>
        """;

    [Fact]
    public void Ratios_AllHaveFormulaAndDescription()
    {
        Assert.All(FundamentalRatios.All, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Formula), r.Name);
            Assert.False(string.IsNullOrWhiteSpace(r.Description), r.Name);
        });
    }

    [Fact]
    public void ParseSubmissions_ReadsSicAndFilings()
    {
        var result = SecEdgarClient.ParseSubmissions(Submissions).Value!;

        Assert.Equal("3571", result.Sic);
        Assert.Equal("Electronic Computers", result.SicDescription);
        Assert.Equal(3, result.Filings.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 21, 30, 23, TimeSpan.Zero), result.Filings[1].AcceptedAt);
        Assert.True(EarningsReleases.IsEarnings(result.Filings[1]));
        Assert.False(EarningsReleases.IsEarnings(result.Filings[2]));
        Assert.Equal("https://www.sec.gov/Archives/edgar/data/320193/000114036126047716/form4.xml",
            SecEdgarClient.Form4Url(320193, result.Filings[0]).ToString());
    }

    [Fact]
    public void ParseForm4_ReadsOwnerRoleTradesAndPlan()
    {
        var trades = SecEdgarClient.ParseForm4(Form4, "acc").Value!;

        Assert.Equal(2, trades.Count);
        var sale = trades[0];
        Assert.Equal("Newstead Jennifer", sale.Owner);
        Assert.Equal("SVP, GC and Government Affairs", sale.Relation);
        Assert.Equal(D(2026, 12, 8), sale.Date);
        Assert.Equal("S", sale.Code);
        Assert.Equal(2398, sale.Shares);
        Assert.Equal(350.37, sale.Price);
        Assert.False(sale.Acquired);
        Assert.Equal(18006, sale.OwnedAfter);
        Assert.True(sale.Plan10b51);
        Assert.True(trades[1].Acquired);
        Assert.Null(trades[1].OwnedAfter);
    }

    [Fact]
    public void ParseFrameAndSicAtom()
    {
        var frame = SecEdgarClient.ParseFrame("""
            {"taxonomy":"us-gaap","tag":"Revenues","ccp":"CY2024Q3","uom":"USD","pts":2,"data":[
              {"accn":"a","cik":2098,"entityName":"ACME","loc":"US-CT","start":"2024-07-01","end":"2024-09-30","val":48166000},
              {"accn":"b","cik":12927,"entityName":"BOEING","loc":"US-VA","start":"2024-07-01","end":"2024-09-30","val":17840000000}]}
            """).Value!;
        Assert.Equal(48166000, frame[2098]);

        var atom = SecEdgarClient.ParseSicAtom("""
            <?xml version="1.0" encoding="ISO-8859-1" ?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><content type="text/xml"><company-info><cik>0000320193</cik><name>Apple Inc.</name><sic>3571</sic></company-info></content>
                <id>urn:tag:www.sec.gov:cik=0000320193</id><title>Apple Inc.</title></entry>
              <entry><content type="text/xml"><company-info><sic>3571</sic></company-info></content>
                <id>urn:tag:www.sec.gov:cik=0000861289</id><title>ADVANCED LOGIC RESEARCH INC</title></entry>
            </feed>
            """);
        Assert.Equal([(320193L, "Apple Inc."), (861289L, "ADVANCED LOGIC RESEARCH INC")], atom);
    }

    [Fact]
    public void EarningsReleases_TimingReactionAndNextEstimate()
    {
        SecFiling Filing(string accession, DateTimeOffset accepted) =>
            new(accession, "8-K", DateOnly.FromDateTime(accepted.UtcDateTime), accepted, "2.02,9.01", "x.htm");

        var filings = new[]
        {
            Filing("a", new DateTimeOffset(2026, 10, 30, 20, 30, 0, TimeSpan.Zero)), // 16:30 ET – po zamknięciu
            Filing("b", new DateTimeOffset(2026, 7, 31, 11, 0, 0, TimeSpan.Zero)),   // 7:00 ET – przed otwarciem
            Filing("c", new DateTimeOffset(2026, 5, 1, 20, 30, 0, TimeSpan.Zero)),
        };
        var closes = new List<(DateOnly, double)>
        {
            (D(2026, 7, 30), 100), (D(2026, 7, 31), 110),
            (D(2026, 10, 30), 200), (D(2026, 11, 2), 190),
        };

        var releases = EarningsReleases.From(filings, closes);

        Assert.Equal(ReleaseTiming.AfterClose, releases[0].Timing);
        Assert.Equal(new TimeOnly(16, 30), releases[0].TimeEt);
        Assert.Equal(D(2026, 11, 2), releases[0].ReactionDay);
        Assert.Equal(-0.05, releases[0].ReactionPercent!.Value, 6);
        Assert.Equal(ReleaseTiming.BeforeOpen, releases[1].Timing);
        Assert.Equal(0.10, releases[1].ReactionPercent!.Value, 6);
        Assert.Null(releases[2].ReactionPercent); // brak notowań
        Assert.Equal(D(2026, 10, 30).AddDays(91), EarningsReleases.NextEstimate(releases));
    }

    [Fact]
    public void InsiderSummary_CountsOnlyOpenMarket()
    {
        InsiderTrade T(string code, DateOnly date, string owner, double shares, double price) =>
            new("a", 1, owner, "", date, code, shares, price, code == "P", null, false);

        var trades = new[]
        {
            T("P", D(2026, 12, 1), "A", 100, 10), T("P", D(2026, 11, 1), "B", 50, 10),
            T("S", D(2026, 10, 1), "C", 10, 20), T("A", D(2026, 12, 1), "A", 1000, 0),
            T("P", D(2025, 1, 1), "D", 1, 1),
        };

        var summary = InsiderTrades.Summary(trades, D(2026, 12, 15), 3);

        Assert.Equal(2, summary.BuyCount);
        Assert.Equal(1500, summary.BuyValue);
        Assert.Equal(1, summary.SellCount);
        Assert.Equal(1300, summary.Net);
        Assert.Equal(2, summary.Buyers);
    }

    [Fact]
    public void Industry_MedianPercentileAndQuarter()
    {
        var sic = new Dictionary<long, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "Bez danych" };
        var frames = new FrameData(
            Revenue: new Dictionary<long, double> { [1] = 100, [2] = 200, [3] = 300 },
            RevenueYearAgo: new Dictionary<long, double> { [1] = 80, [2] = 200 },
            GrossProfit: new Dictionary<long, double> { [1] = 50, [2] = 60, [3] = 90 },
            OperatingIncome: new Dictionary<long, double>(),
            NetIncome: new Dictionary<long, double> { [1] = 10 },
            Rnd: new Dictionary<long, double>());

        var peers = IndustryComparison.Peers(sic, frames);
        var stats = IndustryComparison.Stats(peers, 1);

        Assert.Equal([3L, 2L, 1L], peers.Select(p => p.Cik));
        var gross = stats.Single(s => s.Name == "Marża brutto");
        Assert.Equal(0.5, gross.Company);
        Assert.Equal(0.3, gross.Median!.Value, 6);
        Assert.Equal(5.0 / 6, gross.Percentile!.Value, 6);
        Assert.Equal(0.25, stats[0].Company!.Value, 6);
        Assert.Equal((2026, 3), IndustryComparison.LatestReportedQuarter(D(2026, 12, 15)));
        Assert.Equal((2025, 3), IndustryComparison.LatestReportedQuarter(D(2026, 3, 1)));
        Assert.Equal((2026, 1), IndustryComparison.LatestReportedQuarter(D(2026, 6, 15)));
    }

    [Fact]
    public void Ratios_FromSeries()
    {
        PeriodValue[] Quarterly(double value) =>
            [new(D(2025, 12, 31), value, false), new(D(2026, 3, 31), value, false), new(D(2026, 6, 30), value, false), new(D(2026, 9, 30), value, false)];
        PeriodValue[] Point(double value) => [new(D(2026, 9, 30), value, false)];

        var series = new CompanySeries(new Dictionary<FundamentalMetric, IReadOnlyList<PeriodValue>>
        {
            [FundamentalMetric.Revenue] = Quarterly(100),
            [FundamentalMetric.NetIncome] = Quarterly(10),
            [FundamentalMetric.OperatingIncome] = Quarterly(20),
            [FundamentalMetric.DepreciationAmortization] = Quarterly(5),
            [FundamentalMetric.IncomeTax] = Quarterly(4),
            [FundamentalMetric.PretaxIncome] = Quarterly(20),
            [FundamentalMetric.Equity] = Point(200),
            [FundamentalMetric.DebtTotal] = Point(150),
            [FundamentalMetric.Cash] = Point(50),
            [FundamentalMetric.Receivables] = Point(40),
        });

        var values = FundamentalRatios.Compute(series, D(2026, 9, 30), price: null);
        double? Get(string name) => values[FundamentalRatios.All.ToList().FindIndex(r => r.Name == name)];

        Assert.Equal(0.2, Get("ROE")!.Value, 6);                  // 40 / 200
        Assert.Equal(64.0 / 300, Get("ROIC")!.Value, 6);          // 80 × (1 − 0.2) / (200 + 150 − 50)
        Assert.Equal(1.0, Get("Dług netto / EBITDA")!.Value, 6);  // (150 − 50) / 100
        Assert.Equal(36.5, Get("Rotacja należności (DSO)")!.Value, 6);
        Assert.Null(Get("Stopa FCF"));                            // brak ceny
    }

    [Fact]
    public void Store_MigratesOldCompaniesTable_AndKeepsInsiders()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fund2-{Guid.NewGuid():N}.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE fund_companies (ticker TEXT PRIMARY KEY, cik INTEGER NOT NULL, name TEXT NOT NULL, updated_at TEXT);" +
                                      "INSERT INTO fund_companies VALUES ('AAPL', 320193, 'Apple Inc.', NULL);";
                command.ExecuteNonQuery();
            }

            var store = new FundamentalsStore(path);
            Assert.Equal("", store.GetCompany("AAPL")!.Sic);
            store.SaveCompanyInfo("AAPL", "3571", "Electronic Computers", "0925");
            Assert.Equal("3571", store.GetCompany("AAPL")!.Sic);

            var submissions = SecEdgarClient.ParseSubmissions(Submissions).Value!;
            store.SaveFilings("AAPL", submissions.Filings);
            Assert.Single(store.ReadFilings("AAPL", "4", unprocessedOnly: true));
            store.SaveInsiderTrades("AAPL", "0001140361-26-047716", SecEdgarClient.ParseForm4(Form4, "0001140361-26-047716").Value!);
            Assert.Empty(store.ReadFilings("AAPL", "4", unprocessedOnly: true));
            Assert.Equal(2, store.ReadInsiderTrades("AAPL", D(2026, 1, 1)).Count);

            store.SaveFrame("Revenues", "USD", "CY2026Q3", new Dictionary<long, double> { [1] = 5 });
            Assert.Equal(5, store.ReadFrame("Revenues", "USD", "CY2026Q3")[1]);
            Assert.NotNull(store.GetFetchedAt("frame:Revenues:USD:CY2026Q3"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public void InsiderDaily_SumsOpenMarketTradesPerDay_AndSeparatesPlannedSells()
    {
        var d1 = new DateOnly(2026, 12, 8);
        var d2 = new DateOnly(2026, 12, 10);
        InsiderTrade T(DateOnly date, string code, double shares, double? price, bool plan = false) =>
            new("acc", 1, "Owner", "Dyrektor", date, code, shares, price, code is "P" or "A" or "M", null, plan);

        var days = InsiderTrades.Daily(
        [
            T(d2, "S", 100, 10, plan: true),
            T(d1, "P", 50, 20),
            T(d1, "S", 10, 30),
            T(d1, "S", 20, 30, plan: true),
            T(d1, "A", 1000, null),
            T(d1, "M", 500, 5),
            T(d1, "F", 40, 30),
        ]);

        Assert.Equal(2, days.Count);
        Assert.Equal(d1, days[0].Date);
        Assert.Equal(1, days[0].BuyCount);
        Assert.Equal(1000, days[0].BuyValue, 6);
        Assert.Equal(2, days[0].SellCount);
        Assert.Equal(900, days[0].SellValue, 6);
        Assert.Equal(600, days[0].PlannedSellValue, 6);
        Assert.False(days[0].OnlyPlannedSells);

        Assert.Equal(d2, days[1].Date);
        Assert.Equal(0, days[1].BuyCount);
        Assert.True(days[1].OnlyPlannedSells);
    }
}
