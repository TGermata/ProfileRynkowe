using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarketProfile.Core;

namespace MarketProfile.App.Settings;

/// <summary>Oś wartości wykresu zakładki „Zmienność”.</summary>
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
}

/// <summary>Układ zakładki „Zmienność”: siatka, zapisane formuły i wykresy.</summary>
public sealed class VolatilityLayout
{
    public int Rows { get; set; } = 2;
    public int Columns { get; set; } = 2;

    /// <summary>Formuły dodane przez użytkownika (lista serii w panelu, obok indeksów).</summary>
    public List<string> Formulas { get; set; } = [];

    public List<VolatilityChartConfig> Charts { get; set; } = [];
}

/// <summary>Odczyt i zapis układu zakładki „Zmienność” (volatility.json w %AppData%\MarketProfile).</summary>
public static class VolatilityLayoutStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarketProfile", "volatility.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Wczytuje układ (brak lub uszkodzony plik – domyślny: siatka 2×2 bez wykresów).</summary>
    public static VolatilityLayout Load()
    {
        var layout = JsonFileStore.Read<VolatilityLayout>(FilePath, JsonOptions) ?? new VolatilityLayout();
        layout.Rows = Math.Clamp(layout.Rows, 1, 4);
        layout.Columns = Math.Clamp(layout.Columns, 1, 4);
        return layout;
    }

    public static void Save(VolatilityLayout layout) => JsonFileStore.Write(FilePath, layout, JsonOptions);
}
