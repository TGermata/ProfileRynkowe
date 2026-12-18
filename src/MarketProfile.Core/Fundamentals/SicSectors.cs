using System.Globalization;

namespace MarketProfile.Core.Fundamentals;

/// <summary>
/// Sektor i branża spółki z kodu SIC (SEC): 11 sektorów wzorowanych na GICS (mapowanie przybliżone – SIC opisuje
/// działalność, nie klasyfikację giełdową) i branża = grupa główna SIC (dwie pierwsze cyfry) z nazwą po polsku.
/// </summary>
public static class SicSectors
{
    public const string Technology = "Technologia";
    public const string Communication = "Usługi komunikacyjne";
    public const string HealthCare = "Ochrona zdrowia";
    public const string Financials = "Finanse";
    public const string RealEstate = "Nieruchomości";
    public const string Energy = "Energia";
    public const string Materials = "Materiały";
    public const string Industrials = "Przemysł";
    public const string ConsumerDiscretionary = "Dobra konsumpcyjne cykliczne";
    public const string ConsumerStaples = "Dobra konsumpcyjne podstawowe";
    public const string Utilities = "Użyteczność publiczna";
    public const string Other = "Inne";

    /// <summary>Sektory w kolejności listy filtra.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Technology, Communication, HealthCare, Financials, RealEstate, Energy, Materials, Industrials,
        ConsumerDiscretionary, ConsumerStaples, Utilities, Other,
    ];

    /// <summary>Reguły: zakres SIC (włącznie) → sektor; pierwsza pasująca wygrywa (szczegółowe przed ogólnymi).</summary>
    private static readonly (int From, int To, string Sector)[] Rules =
    [
        // Szczegółowe wyjątki
        (2830, 2836, HealthCare), (3841, 3851, HealthCare), (5047, 5047, HealthCare), (5122, 5122, HealthCare),
        (6324, 6324, HealthCare), (8731, 8731, HealthCare),
        (2840, 2844, ConsumerStaples), (5331, 5331, ConsumerStaples), (5912, 5912, ConsumerStaples), (5140, 5149, ConsumerStaples),
        (5180, 5182, ConsumerStaples),
        (3630, 3639, ConsumerDiscretionary), (3650, 3652, ConsumerDiscretionary), (3710, 3716, ConsumerDiscretionary),
        (3750, 3751, ConsumerDiscretionary), (3790, 3799, ConsumerDiscretionary), (1531, 1531, ConsumerDiscretionary),
        (3570, 3579, Technology), (3820, 3829, Technology), (7370, 7379, Technology), (5045, 5045, Technology),
        (6798, 6798, RealEstate),
        (4922, 4922, Energy), (4610, 4619, Energy), (5170, 5172, Energy),
        (4950, 4959, Industrials),
        (7810, 7841, Communication),

        // Grupy ogólne
        (100, 999, ConsumerStaples),            // rolnictwo, leśnictwo, rybołówstwo
        (1000, 1099, Materials),                // górnictwo metali
        (1200, 1399, Energy),                   // węgiel, ropa i gaz
        (1400, 1499, Materials),                // surowce niemetaliczne
        (1500, 1799, Industrials),              // budownictwo
        (2000, 2199, ConsumerStaples),          // żywność, napoje, tytoń
        (2200, 2399, ConsumerDiscretionary),    // tekstylia, odzież
        (2400, 2499, Materials),                // drewno
        (2500, 2599, ConsumerDiscretionary),    // meble
        (2600, 2699, Materials),                // papier
        (2700, 2799, Communication),            // wydawnictwa, druk
        (2800, 2899, Materials),                // chemia
        (2900, 2999, Energy),                   // rafinerie
        (3000, 3099, Materials),                // guma i tworzywa
        (3100, 3199, ConsumerDiscretionary),    // skóry, obuwie
        (3200, 3399, Materials),                // szkło, cement, hutnictwo
        (3400, 3599, Industrials),              // wyroby metalowe, maszyny
        (3600, 3699, Technology),               // elektronika, półprzewodniki, sprzęt telekomunikacyjny
        (3700, 3799, Industrials),              // środki transportu, lotnictwo
        (3800, 3899, Industrials),              // przyrządy
        (3900, 3999, ConsumerDiscretionary),    // biżuteria, zabawki, sport
        (4000, 4799, Industrials),              // transport
        (4800, 4899, Communication),            // telekomunikacja, radio i TV
        (4900, 4999, Utilities),                // energia elektryczna, gaz, woda
        (5000, 5199, Industrials),              // hurt
        (5200, 5999, ConsumerDiscretionary),    // handel detaliczny
        (6000, 6499, Financials),               // banki, kredyt, maklerzy, ubezpieczenia
        (6500, 6599, RealEstate),
        (6700, 6799, Financials),               // spółki holdingowe i inwestycyjne, SPAC
        (7000, 7299, ConsumerDiscretionary),    // hotele, usługi osobiste
        (7300, 7399, Industrials),              // usługi dla firm
        (7500, 7699, ConsumerDiscretionary),    // naprawy
        (7800, 7999, ConsumerDiscretionary),    // rozrywka, rekreacja
        (8000, 8099, HealthCare),               // usługi medyczne
        (8100, 8199, Industrials),              // usługi prawne
        (8200, 8299, ConsumerDiscretionary),    // edukacja
        (8300, 8699, Other),
        (8700, 8799, Industrials),              // inżynieria, księgowość, badania, doradztwo
        (8800, 8999, Other),
    ];

    /// <summary>Grupy główne SIC (dwie pierwsze cyfry) – nazwy po polsku.</summary>
    private static readonly Dictionary<int, string> Groups = new()
    {
        [1] = "Uprawy rolne", [2] = "Hodowla zwierząt", [7] = "Usługi rolnicze", [8] = "Leśnictwo", [9] = "Rybołówstwo i łowiectwo",
        [10] = "Górnictwo metali", [12] = "Górnictwo węgla", [13] = "Wydobycie ropy i gazu", [14] = "Górnictwo surowców niemetalicznych",
        [15] = "Budownictwo ogólne i deweloperzy", [16] = "Budownictwo infrastrukturalne", [17] = "Roboty budowlane specjalistyczne",
        [20] = "Żywność i napoje", [21] = "Wyroby tytoniowe", [22] = "Tekstylia", [23] = "Odzież", [24] = "Drewno i wyroby z drewna",
        [25] = "Meble", [26] = "Papier i opakowania", [27] = "Wydawnictwa i poligrafia", [28] = "Chemia i farmacja",
        [29] = "Rafinerie i paliwa", [30] = "Guma i tworzywa sztuczne", [31] = "Skóry i obuwie", [32] = "Szkło, cement i ceramika",
        [33] = "Hutnictwo i metale", [34] = "Wyroby metalowe", [35] = "Maszyny i sprzęt komputerowy",
        [36] = "Elektronika i półprzewodniki", [37] = "Pojazdy, lotnictwo i środki transportu",
        [38] = "Przyrządy pomiarowe, medyczne i optyczne", [39] = "Biżuteria, zabawki, sport i inne wyroby",
        [40] = "Kolej", [41] = "Transport miejski i pasażerski", [42] = "Transport drogowy i magazyny", [43] = "Usługi pocztowe",
        [44] = "Transport wodny", [45] = "Transport lotniczy", [46] = "Rurociągi", [47] = "Usługi transportowe i logistyka",
        [48] = "Telekomunikacja, radio i TV", [49] = "Energia, gaz, woda i odpady",
        [50] = "Hurt – dobra trwałe", [51] = "Hurt – dobra nietrwałe",
        [52] = "Sklepy budowlane i ogrodnicze", [53] = "Domy towarowe i dyskonty", [54] = "Sklepy spożywcze",
        [55] = "Dealerzy samochodów i stacje paliw", [56] = "Sklepy odzieżowe", [57] = "Sklepy meblowe i RTV",
        [58] = "Restauracje i bary", [59] = "Handel detaliczny – inne i internetowy",
        [60] = "Banki", [61] = "Instytucje kredytowe (nie banki)", [62] = "Maklerzy i giełdy", [63] = "Ubezpieczyciele",
        [64] = "Agenci i pośrednicy ubezpieczeniowi", [65] = "Nieruchomości", [67] = "Holdingi, fundusze i REIT",
        [70] = "Hotele", [72] = "Usługi osobiste", [73] = "Usługi dla firm i oprogramowanie", [75] = "Usługi motoryzacyjne",
        [76] = "Naprawy", [78] = "Film i wideo", [79] = "Rozrywka i rekreacja", [80] = "Usługi medyczne", [81] = "Usługi prawne",
        [82] = "Edukacja", [83] = "Usługi społeczne", [84] = "Muzea i ogrody", [86] = "Organizacje członkowskie",
        [87] = "Inżynieria, badania i doradztwo", [88] = "Gospodarstwa domowe", [89] = "Usługi – inne",
        [91] = "Administracja publiczna", [92] = "Wymiar sprawiedliwości", [93] = "Finanse publiczne", [94] = "Programy społeczne",
        [95] = "Ochrona środowiska (administracja)", [96] = "Programy gospodarcze", [97] = "Bezpieczeństwo narodowe",
        [99] = "Nieklasyfikowane",
    };

    private static int? Code(string? sic) =>
        int.TryParse(sic?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code > 0 ? code : null;

    /// <summary>Sektor z kodu SIC; brak albo nieznany kod – „Inne”.</summary>
    public static string Sector(string? sic)
    {
        if (Code(sic) is not { } code)
        {
            return Other;
        }

        foreach (var (from, to, sector) in Rules)
        {
            if (code >= from && code <= to)
            {
                return sector;
            }
        }

        return Other;
    }

    /// <summary>Branża (grupa główna SIC) z kodu, np. 3674 → „Elektronika i półprzewodniki”; brak kodu – null.</summary>
    public static string? Industry(string? sic) =>
        Code(sic) is { } code ? Groups.GetValueOrDefault(code / 100, $"Grupa SIC {code / 100:00}") : null;

    /// <summary>Wszystkie nazwy branż (grupy główne SIC) w kolejności kodów.</summary>
    public static IReadOnlyList<string> AllIndustries { get; } = [.. Groups.OrderBy(g => g.Key).Select(g => g.Value)];

    /// <summary>Branże, których kody SIC należą (choćby częściowo) do sektora – lista filtra „Branża” po wybraniu sektora.</summary>
    public static IReadOnlyList<string> IndustriesOf(string sector) =>
    [
        .. Groups.OrderBy(g => g.Key)
            .Where(g => Enumerable.Range(g.Key * 100, 100).Any(code => Sector(code.ToString(CultureInfo.InvariantCulture)) == sector))
            .Select(g => g.Value),
    ];
}
