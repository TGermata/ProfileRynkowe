using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.Settings;

/// <summary>Oś wartości wykresu zakładki „Analizy”.</summary>
public enum VolatilityAxisMode
{
    /// <summary>Wspólna oś wartości dla wszystkich serii.</summary>
    Common,

    /// <summary>% zmiany od pierwszego widocznego punktu każdej serii.</summary>
    Normalized,
}

/// <summary>Zakres czasu wykresu (od najnowszego punktu wstecz).</summary>
public enum VolatilityRange
{
    Month1,
    Month3,
    Month6,
    Year1,
    Year5,
    Year10,
    All,
}

/// <summary>Seria na wykresie: formuła (symbol albo działanie, np. VIX/VIX3M) i kolor (#RRGGBB).</summary>
public sealed class VolatilitySeriesConfig
{
    public string Expression { get; set; } = string.Empty;
    public string Color { get; set; } = "#4FC3F7";
}

/// <summary>Wielkość kropki punktu na wykresie.</summary>
public enum VolatilityMarkerSize
{
    Small,
    Medium,
    Large,
}

/// <summary>
/// Punkt zaznaczony na wykresie (kropka): seria, chwila punktu serii i interwał wykresu przy zaznaczeniu,
/// kolor, wielkość i notatka (widoczna po wybraniu punktu).
/// </summary>
public sealed class VolatilityMarkerConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Expression { get; set; } = string.Empty;
    public DateTimeOffset Time { get; set; }
    public BarInterval Interval { get; set; } = BarInterval.Day;
    public string Color { get; set; } = "#FFD54F";
    public VolatilityMarkerSize Size { get; set; } = VolatilityMarkerSize.Medium;
    public string Note { get; set; } = string.Empty;
}

/// <summary>Styl linii wskaźnika na podwykresie.</summary>
public enum VolatilityIndicatorStyle
{
    Line,

    /// <summary>Linia z wypełnieniem od zera (zielone powyżej, czerwone poniżej) – np. spread.</summary>
    Area,
}

/// <summary>Wskaźnik na podwykresie: rodzaj, seria albo formuła, okres, kolor, styl.</summary>
public sealed class VolatilityIndicatorConfig
{
    public IndicatorKind Kind { get; set; } = IndicatorKind.Formula;
    public string Expression { get; set; } = string.Empty;
    public int Period { get; set; } = 14;
    public string Color { get; set; } = "#4FC3F7";
    public VolatilityIndicatorStyle Style { get; set; } = VolatilityIndicatorStyle.Line;
}

/// <summary>Podwykres pod wykresem głównym (opcja wykresu).</summary>
public sealed class VolatilitySubChartConfig
{
    public bool Visible { get; set; }

    /// <summary>Wysokość podwykresu w % wysokości wykresu (15–70).</summary>
    public double HeightPercent { get; set; } = 30;

    /// <summary>Wartości wskaźników jako % zmiany od pierwszego widocznego punktu (porównanie procentowe).</summary>
    public bool Normalized { get; set; }

    /// <summary>Poziomy odniesienia, np. „30; 70”.</summary>
    public string Levels { get; set; } = string.Empty;

    public List<VolatilityIndicatorConfig> Indicators { get; set; } = [];
}

/// <summary>Rodzaj linii (pionowej i poziomej).</summary>
public enum VolatilityLineStyle
{
    Solid,
    Dash,
    Dot,
    DashDot,
}

/// <summary>Panel wykresu: główny albo podwykres.</summary>
public enum VolatilityPane
{
    Main,
    Sub,
}

/// <summary>Wygląd linii zdefiniowany przez użytkownika: kolor, grubość, rodzaj, krycie i notatka.</summary>
public abstract class VolatilityLineConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Color { get; set; } = "#FFB74D";

    /// <summary>Grubość w px (1–4).</summary>
    public int Thickness { get; set; } = 1;

    public VolatilityLineStyle Style { get; set; } = VolatilityLineStyle.Solid;

    /// <summary>Krycie w % (10–100; mniej – linia bardziej przezroczysta).</summary>
    public int Opacity { get; set; } = 100;

    public string Note { get; set; } = string.Empty;

    /// <summary>Zgodność ze starszym zapisem („Dashed”: true) – wczytywane jako kreskowana, nie zapisywane.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Dashed
    {
        get => false;
        set
        {
            if (value && Style == VolatilityLineStyle.Solid)
            {
                Style = VolatilityLineStyle.Dash;
            }
        }
    }

    /// <summary>Wygląd skopiowany z innej linii (nowa linia „jak ostatnia”, kopia z Ctrl).</summary>
    public void CopyAppearanceFrom(VolatilityLineConfig other)
    {
        Color = other.Color;
        Thickness = other.Thickness;
        Style = other.Style;
        Opacity = other.Opacity;
    }
}

/// <summary>Pionowa linia (znacznik czasu): chwila i interwał przy dodaniu.</summary>
public sealed class VolatilityTimeLineConfig : VolatilityLineConfig
{
    public DateTimeOffset Time { get; set; }
    public BarInterval Interval { get; set; } = BarInterval.Day;
}

/// <summary>
/// Pozioma linia na wykresie albo podwykresie. Na wykresie głównym pamięta tryb osi (wspólna / %) – w trybie % wartości są
/// w procentach, więc linia jest widoczna tylko w trybie, w którym ją dodano.
/// </summary>
public sealed class VolatilityPriceLineConfig : VolatilityLineConfig
{
    public VolatilityPane Pane { get; set; } = VolatilityPane.Main;
    public double Value { get; set; }
    public VolatilityAxisMode Mode { get; set; } = VolatilityAxisMode.Common;
}

/// <summary>Wykres w polu siatki.</summary>
public sealed class VolatilityChartConfig
{
    /// <summary>Numer pola siatki (od 0, wierszami).</summary>
    public int Cell { get; set; }

    public string Title { get; set; } = string.Empty;
    public BarInterval Interval { get; set; } = BarInterval.Day;
    public VolatilityRange Range { get; set; } = VolatilityRange.Year1;
    public VolatilityAxisMode Mode { get; set; } = VolatilityAxisMode.Common;
    public List<VolatilitySeriesConfig> Series { get; set; } = [];

    /// <summary>Punkty (kropki z notatkami) zaznaczone na wykresie.</summary>
    public List<VolatilityMarkerConfig> Markers { get; set; } = [];

    /// <summary>Pionowe linie (znaczniki czasu).</summary>
    public List<VolatilityTimeLineConfig> TimeLines { get; set; } = [];

    /// <summary>Poziome linie (wykres i podwykres).</summary>
    public List<VolatilityPriceLineConfig> PriceLines { get; set; } = [];

    /// <summary>Podwykres ze wskaźnikami (opcja).</summary>
    public VolatilitySubChartConfig SubChart { get; set; } = new();
}

/// <summary>Układ siatki wykresów („Analizy” albo „Fundamenty”): siatka, zapisane formuły i wykresy.</summary>
public sealed class VolatilityLayout
{
    public int Rows { get; set; } = 2;
    public int Columns { get; set; } = 2;

    /// <summary>Wagi wysokości wierszy siatki (uchwyty między polami); pusta albo zła długość – pola równe.</summary>
    public List<double> RowSizes { get; set; } = [];

    /// <summary>Wagi szerokości kolumn siatki; pusta albo zła długość – pola równe.</summary>
    public List<double> ColumnSizes { get; set; } = [];

    /// <summary>Formuły dodane przez użytkownika (lista serii w panelu, obok indeksów).</summary>
    public List<string> Formulas { get; set; } = [];

    public List<VolatilityChartConfig> Charts { get; set; } = [];
}

/// <summary>Odczyt i zapis układu siatki wykresów (%AppData%\MarketProfile): „Analizy” – volatility.json, „Fundamenty” – fundamentals-charts.json.</summary>
public static class VolatilityLayoutStore
{
    /// <summary>Plik układu zakładki „Analizy”.</summary>
    public const string AnalysisFile = "volatility.json";

    /// <summary>Plik układu wykresów zakładki „Fundamenty”.</summary>
    public const string FundamentalsFile = "fundamentals-charts.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static string PathOf(string fileName) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarketProfile", fileName);

    /// <summary>Wczytuje układ (brak lub uszkodzony plik – domyślny: siatka 2×2 bez wykresów).</summary>
    public static VolatilityLayout Load(string fileName = AnalysisFile)
    {
        var layout = JsonFileStore.Read<VolatilityLayout>(PathOf(fileName), JsonOptions) ?? new VolatilityLayout();
        layout.Rows = Math.Clamp(layout.Rows, 1, 4);
        layout.Columns = Math.Clamp(layout.Columns, 1, 4);
        return layout;
    }

    public static void Save(VolatilityLayout layout, string fileName = AnalysisFile) => JsonFileStore.Write(PathOf(fileName), layout, JsonOptions);
}
