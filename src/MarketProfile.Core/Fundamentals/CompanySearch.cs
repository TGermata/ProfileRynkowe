namespace MarketProfile.Core.Fundamentals;

/// <summary>Spółka notowana z listy SEC: ticker (zapis SEC, np. BRK-B), CIK, nazwa, giełda i kod SIC (null – jeszcze nieznany).</summary>
public sealed record ListedCompany(string Ticker, long Cik, string Name, string Exchange, string? Sic, string? SicTitle)
{
    public string Sector => SicSectors.Sector(Sic);

    public string? Industry => SicSectors.Industry(Sic);
}

/// <summary>Filtr giełdy wyszukiwarki.</summary>
public enum ExchangeFilter
{
    /// <summary>NYSE i Nasdaq (domyślnie).</summary>
    Major,
    Nyse,
    Nasdaq,
    Cboe,
    Otc,
    All,
}

/// <summary>
/// Wyszukiwanie spółek po nazwie albo tickerze z filtrami sektora, branży i giełdy. Kolejność trafień: ticker dokładnie,
/// początek tickera, początek nazwy, początek słowa w nazwie, fragment nazwy; w grupie najpierw krótszy ticker (trafienia
/// tickera) albo krótsza nazwa (trafienia nazwy – bliższe dopasowanie, np. „apple” → Apple Inc. przed Apple Hospitality).
/// Wielkość liter i znaki „. , - '” bez znaczenia.
/// </summary>
public static class CompanySearch
{
    public static IReadOnlyList<ListedCompany> Search(IEnumerable<ListedCompany> companies, string? text, string? sector, string? industry,
        ExchangeFilter exchange, int limit = 200)
    {
        var query = Normalize(text ?? string.Empty);
        var ranked = new List<(int Rank, ListedCompany Company)>();
        foreach (var company in companies)
        {
            if (!Matches(company.Exchange, exchange) ||
                (sector is not null && company.Sector != sector) ||
                (industry is not null && company.Industry != industry))
            {
                continue;
            }

            var rank = query.Length == 0 ? 4 : Rank(company, query);
            if (rank >= 0)
            {
                ranked.Add((rank, company));
            }
        }

        return
        [
            .. ranked.OrderBy(r => r.Rank)
                .ThenBy(r => r.Rank <= 1 ? r.Company.Ticker.Length : r.Company.Name.Length)
                .ThenBy(r => r.Company.Ticker, StringComparer.Ordinal)
                .Take(limit).Select(r => r.Company),
        ];
    }

    /// <summary>0 – ticker dokładnie, 1 – początek tickera, 2 – początek nazwy, 3 – początek słowa, 4 – fragment nazwy, −1 – brak.</summary>
    private static int Rank(ListedCompany company, string query)
    {
        var ticker = Normalize(company.Ticker);
        if (ticker == query)
        {
            return 0;
        }

        if (ticker.StartsWith(query, StringComparison.Ordinal))
        {
            return 1;
        }

        var name = Normalize(company.Name);
        if (name.StartsWith(query, StringComparison.Ordinal))
        {
            return 2;
        }

        var at = name.IndexOf(query, StringComparison.Ordinal);
        if (at < 0)
        {
            return -1;
        }

        return name.Contains(" " + query, StringComparison.Ordinal) ? 3 : 4;
    }

    /// <summary>Wielkie litery, bez „. , - '”, pojedyncze spacje.</summary>
    public static string Normalize(string text)
    {
        var chars = text.ToUpperInvariant().Where(c => c is not ('.' or ',' or '-' or '\'')).ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Czy giełda spółki (z SEC: NYSE, Nasdaq, CBOE, OTC, pusta) pasuje do filtra.</summary>
    public static bool Matches(string exchange, ExchangeFilter filter) => filter switch
    {
        ExchangeFilter.Major => exchange.Equals("NYSE", StringComparison.OrdinalIgnoreCase) || exchange.Equals("Nasdaq", StringComparison.OrdinalIgnoreCase),
        ExchangeFilter.Nyse => exchange.Equals("NYSE", StringComparison.OrdinalIgnoreCase),
        ExchangeFilter.Nasdaq => exchange.Equals("Nasdaq", StringComparison.OrdinalIgnoreCase),
        ExchangeFilter.Cboe => exchange.Equals("CBOE", StringComparison.OrdinalIgnoreCase),
        ExchangeFilter.Otc => exchange.Equals("OTC", StringComparison.OrdinalIgnoreCase),
        _ => true,
    };
}
