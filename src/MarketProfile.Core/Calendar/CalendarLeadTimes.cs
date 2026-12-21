using System.Globalization;

namespace MarketProfile.Core.Calendar;

/// <summary>Lista czasów ostrzeżeń przed wydarzeniem w minutach, np. „15, 5” (0 = w chwili wydarzenia).</summary>
public static class CalendarLeadTimes
{
    public const int MaxMinutes = 240;
    public const int MaxCount = 5;

    /// <summary>Odczyt listy oddzielonej przecinkami / średnikami / spacjami; malejąco, bez powtórzeń. False – błędny wpis.</summary>
    public static bool TryParse(string? text, out IReadOnlyList<int> minutes)
    {
        minutes = [];
        var parts = (text ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > MaxCount)
        {
            return false;
        }

        var values = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > MaxMinutes)
            {
                return false;
            }

            values.Add(value);
        }

        minutes = [.. values];
        return true;
    }

    /// <summary>Tekst do pola w ustawieniach, np. „15, 5”.</summary>
    public static string Format(IEnumerable<int> minutes) => string.Join(", ", minutes);
}
