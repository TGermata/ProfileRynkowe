using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarketProfile.Core;

namespace MarketProfile.App.Settings;

/// <summary>
/// Elementy dodane przez użytkownika dla jednego instrumentu: linie cenowe i punkty rozbicia profili.
/// </summary>
public sealed record InstrumentDrawings
{
    public List<PriceLine> Lines { get; init; } = [];
    public List<DateTime> Splits { get; init; } = [];

    /// <summary>Profile wyświetlane w trybie Split/Expanded (identyfikowane czasem rozpoczęcia profilu/części).</summary>
    public List<DateTime> ExpandedProfiles { get; init; } = [];
}

/// <summary>
/// Odczyt i zapis linii oraz rozbić profili do pliku drawings.json (w %AppData%\MarketProfile).
/// Dane są trzymane osobno dla każdego instrumentu (linie dla ES nie pokazują się na NQ).
/// </summary>
public static class DrawingsStore
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarketProfile");

    /// <summary>Rysunki sesji na żywo i – osobno – symulacji (pełne rozdzielenie: zmiany w jednej nie dotykają drugiej).</summary>
    private static string FilePath(bool simulation) => Path.Combine(Folder, simulation ? "drawings-sim.json" : "drawings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }, // styl linii zapisujemy jako tekst, np. "Dashed"
    };

    /// <summary>Wczytuje elementy wszystkich instrumentów (symbol -> elementy).</summary>
    /// <remarks>Uszkodzony plik: kopia zapasowa + komunikat i pusta lista (patrz <see cref="JsonFileStore"/>).</remarks>
    public static Dictionary<string, InstrumentDrawings> Load(bool simulation)
    {
        var drawings = JsonFileStore.Read<Dictionary<string, InstrumentDrawings>>(FilePath(simulation), JsonOptions) ?? [];

        // Opisy linii poziomów w starym formacie (NAZWA_dd:MM:yy) → NAZWA_dd.MM.yyyy; zapis przy najbliższym zapisie rysunków.
        foreach (var (symbol, d) in drawings.ToList())
        {
            if (d.Lines.Any(l => WeakLevel.MigrateLabel(l.Label) != l.Label))
            {
                drawings[symbol] = d with { Lines = [.. d.Lines.Select(l => l with { Label = WeakLevel.MigrateLabel(l.Label)! })] };
            }
        }

        return drawings;
    }

    /// <summary>
    /// Przestawia na lewo opisy zapisanych linii WEAK_… – wszystkie instrumenty, na żywo i w symulacji. False = nieudany zapis.
    /// </summary>
    public static bool MoveWeakLabelsLeft()
    {
        var saved = true;
        foreach (var simulation in new[] { false, true })
        {
            var drawings = Load(simulation);
            var changed = false;
            foreach (var (symbol, d) in drawings.ToList())
            {
                var lines = d.Lines.Select(WeakLevel.MoveLabelLeft).ToList();
                if (!lines.SequenceEqual(d.Lines))
                {
                    drawings[symbol] = d with { Lines = lines };
                    changed = true;
                }
            }

            if (changed)
            {
                saved &= Save(drawings, simulation);
            }
        }

        return saved;
    }

    /// <summary>Zapisuje elementy wszystkich instrumentów (atomowo; błąd zapisu jest zgłaszany, nie rzucany).</summary>
    public static bool Save(Dictionary<string, InstrumentDrawings> drawings, bool simulation) =>
        JsonFileStore.Write(FilePath(simulation), drawings, JsonOptions);
}
