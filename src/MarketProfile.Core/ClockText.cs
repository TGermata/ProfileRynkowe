using System.Globalization;

namespace MarketProfile.Core;

/// <summary>
/// Godzina wpisywana ręcznie. Przyjmuje zwykłe skróty: 9:30, 09:30, 9.30, 9 30, 930, 0930 oraz samą godzinę (9 = 09:00).
/// </summary>
public static class ClockText
{
    public static bool TryParse(string? text, out TimeOnly time)
    {
        time = default;
        var value = text?.Trim() ?? string.Empty;
        var separator = value.IndexOfAny([':', '.', ',', ' ']);
        string hours, minutes;
        if (separator >= 0)
        {
            (hours, minutes) = (value[..separator], value[(separator + 1)..].Trim());
            if (minutes.Length != 2)
            {
                return false; // „9:3” mogłoby znaczyć 9:03 albo 9:30
            }
        }
        else
        {
            (hours, minutes) = value.Length is 3 or 4 ? (value[..^2], value[^2..]) : (value, "00");
        }

        if (hours.Length is < 1 or > 2 || !TryNumber(hours, 23, out var h) || !TryNumber(minutes, 59, out var m))
        {
            return false;
        }

        time = new TimeOnly(h, m);
        return true;
    }

    /// <summary>Zapis GG:MM; tekst, który nie jest godziną, zostaje bez zmian.</summary>
    public static string Normalize(string? text) => TryParse(text, out var time) ? Format(time) : text?.Trim() ?? string.Empty;

    public static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool TryNumber(string digits, int max, out int number) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number <= max;
}
