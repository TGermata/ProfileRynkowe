namespace MarketProfile.Core;

/// <summary>Kierunek wartości w tabeli pod profilem (decyduje o kolorze).</summary>
public enum NoteTone
{
    Neutral,
    Up,
    Down,
}

/// <summary>Wiersz tabeli pod profilem.</summary>
/// <param name="Name">Nazwa, np. „Otwarcie”.</param>
/// <param name="ShortName">Nazwa skrócona – do wąskich kolumn.</param>
/// <param name="Value">Wartość, np. „pod Low”.</param>
/// <param name="Tone">Kierunek wartości.</param>
public sealed record ProfileNoteRow(string Name, string ShortName, string Value, NoteTone Tone);

/// <summary>
/// Tabela pod profilem dziennym: Wartość (albo Trend), Otwarcie, GAP, Inwentarz – zawsze w tej kolejności;
/// wiersz bez danych jest pomijany.
/// </summary>
public static class ProfileNoteTable
{
    /// <param name="stats">Parametry profilu.</param>
    /// <param name="format">Zapis ceny (liczba miejsc po przecinku wg instrumentu).</param>
    public static IReadOnlyList<ProfileNoteRow> Build(ProfileStats stats, Func<decimal, string> format)
    {
        var rows = new List<ProfileNoteRow>(4);
        if (stats.IsTrendDay)
        {
            var up = stats.TrendDirection > 0;
            rows.Add(new("Trend", "TREND", $"{(up ? "↑" : "↓")} {stats.TrendFrom}–{stats.TrendTo}", up ? NoteTone.Up : NoteTone.Down));
        }
        else if (Migration(stats.ValueMigration) is var (value, tone))
        {
            rows.Add(new("Wartość", "WART.", value, tone));
        }

        // Otwarcie względem poprzedniej sesji kasowej (VA i zakres).
        if (Opening(stats.OpenVsPreviousValue) is var (opening, openingTone))
        {
            rows.Add(new("Otwarcie", "OTW.", opening, openingTone));
        }

        // Luka od High / Low poprzedniego dnia – tylko przy otwarciu poza jego zakresem.
        if (stats.OpenVsPreviousValue is ValueLocation.AboveRange or ValueLocation.BelowRange && stats.Gap is { } gap && gap != 0)
        {
            rows.Add(new("GAP", "GAP", Signed(gap, format), ToneOf(gap)));
        }

        if (stats.InventorySize is { } size && stats.Inventory is OpeningInventory.Long or OpeningInventory.Short)
        {
            var state = stats.InventoryCorrected == true ? $"✓{stats.InventoryCorrectedLetter}" : stats.IsComplete ? "✗" : "…";
            rows.Add(new("Inwentarz", "INW.", $"{Signed(size, format)} {state}", ToneOf(size)));
        }

        return rows;
    }

    private static (string, NoteTone)? Migration(ValueMigration migration) => migration switch
    {
        ValueMigration.Higher => ("↑ wyżej", NoteTone.Up),
        ValueMigration.OverlappingHigher => ("↗ pokr. wyżej", NoteTone.Up),
        ValueMigration.OverlappingLower => ("↘ pokr. niżej", NoteTone.Down),
        ValueMigration.Lower => ("↓ niżej", NoteTone.Down),
        ValueMigration.Inside => ("↔ węższa", NoteTone.Neutral),
        ValueMigration.Outside => ("⇕ szersza", NoteTone.Neutral),
        ValueMigration.TrendDay => ("pominięta (trend)", NoteTone.Neutral),
        _ => null,
    };

    private static (string, NoteTone)? Opening(ValueLocation location) => location switch
    {
        ValueLocation.AboveRange => ("nad High", NoteTone.Up),
        ValueLocation.AboveValue => ("nad VAH", NoteTone.Up),
        ValueLocation.InValue => ("w VA", NoteTone.Neutral),
        ValueLocation.BelowValue => ("pod VAL", NoteTone.Down),
        ValueLocation.BelowRange => ("pod Low", NoteTone.Down),
        _ => null,
    };

    private static string Signed(decimal value, Func<decimal, string> format) =>
        value > 0 ? $"↑ +{format(value)}" : $"↓ −{format(-value)}";

    private static NoteTone ToneOf(decimal value) => value > 0 ? NoteTone.Up : NoteTone.Down;
}
