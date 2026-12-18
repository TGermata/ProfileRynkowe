using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” – konkurenci obserwowanych spółek: dla branży (kodu SIC) każdej obserwowanej spółki
/// 11 największych notowanych spółek według przychodów kwartału (lista w <c>fund_peers</c>; „Branża” pokazuje 10 bez
/// wybranej spółki). Ich pełne dane z SEC (companyfacts, bez raportów i insiderów) są pobierane do bazy co 7 dni,
/// a ceny dzienne z IB – razem z cenami obserwowanych spółek.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan PeerDataMaxAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Wyznacza konkurentów i pobiera brakujące albo starsze niż 7 dni dane z SEC. Zwraca wiersze konkurentów
    /// (ticker w zapisie IB) do pobrania cen. Błąd jednej spółki – w dzienniku, pozostałe idą dalej.
    /// </summary>
    private async Task<IReadOnlyList<FundamentalsCompanyRow>> RefreshIndustryPeersAsync(SecEdgarClient sec,
        IReadOnlyList<FundamentalsCompanyRow> watched)
    {
        if (string.IsNullOrWhiteSpace(_settings.Fundamentals.SecUserAgent))
        {
            return [];
        }

        var watchedTickers = watched.Select(r => SecEdgarClient.NormalizeTicker(r.Ticker)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tickerByCik = await Task.Run(FundamentalsStore.ReadListedTickersByCik);
        if (tickerByCik.Count == 0)
        {
            return []; // lista spółek notowanych jeszcze niepobrana (pobiera się w tle – następnym razem)
        }

        var companies = watched
            .Select(r => FundamentalsStore.GetCompany(SecEdgarClient.NormalizeTicker(r.Ticker)))
            .OfType<StoredCompany>()
            .Where(c => c.Sic.Length > 0)
            .DistinctBy(c => c.Sic)
            .ToList();
        var result = new Dictionary<string, FundamentalsCompanyRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var company in companies)
        {
            var industry = await EnsureIndustryDataAsync(sec, company, text => FundamentalsStatus = text);
            if (industry is null)
            {
                AppLog.Warning("Fundamenty", $"konkurenci {company.Ticker}: {FundamentalsStatus}");
                continue;
            }

            // 11 – po odjęciu wybranej spółki z tej branży zostaje 10.
            var peers = IndustryComparison.TopListed(industry.Value.Peers, tickerByCik, excludeCik: -1, ComparedPeers + 1);
            await Task.Run(() => FundamentalsStore.SavePeers(company.Sic, peers));
            var done = 0;
            foreach (var peer in peers)
            {
                done++;
                if (watchedTickers.Contains(peer.Ticker))
                {
                    continue; // obserwowana – odświeżana z listą
                }

                var stored = FundamentalsStore.GetCompany(peer.Ticker);
                if (stored?.UpdatedAt is not { } updated || DateTimeOffset.UtcNow - updated > PeerDataMaxAge)
                {
                    FundamentalsStatus = $"SEC: konkurenci {company.Ticker} {done}/{peers.Count} ({peer.Ticker})...";
                    if (stored is null)
                    {
                        await Task.Run(() => FundamentalsStore.SaveCompany(peer.Ticker, peer.Cik, peer.Name));
                        stored = new StoredCompany(peer.Ticker, peer.Cik, peer.Name, null);
                    }

                    if (await RefreshSecAsync(sec, peer.Ticker, stored, withFilings: false) is { } error)
                    {
                        AppLog.Warning("Fundamenty", $"konkurent {peer.Ticker} ({company.Ticker}): {error}");
                        continue;
                    }
                }

                var ibTicker = peer.Ticker.Replace('-', ' ');
                if (!result.ContainsKey(ibTicker))
                {
                    result[ibTicker] = await Task.Run(() => LoadPeerRow(ibTicker));
                }
            }
        }

        if (result.Count > 0)
        {
            AppLog.Info("Fundamenty", $"konkurenci: {result.Count} spółek z {companies.Count} branż");
        }

        return [.. result.Values];
    }

    /// <summary>Konkurent z bazy: serie SEC i ceny dzienne (bez insiderów i raportów) – do wskaźników i pobrania cen.</summary>
    private FundamentalsCompanyRow LoadPeerRow(string ticker)
    {
        var ibTicker = ticker.Replace('-', ' ');
        var secTicker = SecEdgarClient.NormalizeTicker(ibTicker);
        var row = new FundamentalsCompanyRow(ibTicker)
        {
            Name = FundamentalsStore.GetCompany(secTicker)?.Name ?? string.Empty,
            Series = FundamentalsStore.ReadSeries(secTicker),
        };
        row.SetPrices(GetStore().ReadOhlcBars(ibTicker, BarInterval.Day));
        row.UpdateValuation();
        return row;
    }
}
