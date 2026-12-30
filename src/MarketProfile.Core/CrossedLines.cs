using System.Globalization;
using System.Text.RegularExpressions;

namespace MarketProfile.Core;

/// <summary>Wynik szukania linii przeciętych przez nowsze profile.</summary>
/// <param name="Crossed">Przecięte linie (także zablokowane), w kolejności z wykresu.</param>
/// <param name="Undated">Ile linii pominięto, bo ich opis nie wskazuje profilu (linie ręczne).</param>
/// <param name="Alerts">Ile pominięto poziomów alarmowych.</param>
public sealed record CrossedLinesResult(IReadOnlyList<PriceLine> Crossed, int Undated, int Alerts);

/// <summary>
/// Linie poziomów profilu (opis NAZWA_dd.MM.yyyy) przecięte przez profil sesji kasowej nowszy od tego, z którego
/// pochodzą (dziennego albo nocnego). Profile nocne niczego nie przecinają. Przecięcie = nowszy profil ma ceny po obu stronach poziomu, z każdej co najmniej o margines.
/// </summary>
public static partial class CrossedLines
{
    /// <param name="lines">Linie z wykresu.</param>
    /// <param name="sessions">Pełne profile sesji (części rozbitego profilu złączone), także nocne – do rozpoznania źródła linii.</param>
    /// <param name="parts">Profile tak, jak na wykresie (z częściami) – linia mogła powstać z części profilu.</param>
    /// <param name="marginRows">Margines w wierszach TPO; 0 = co najmniej jeden tick (samo dotknięcie nie przecina).</param>
    public static CrossedLinesResult Find(IEnumerable<PriceLine> lines, IReadOnlyList<ProfileSnapshot> sessions,
        IReadOnlyList<ProfileSnapshot> parts, int marginRows)
    {
        var crossed = new List<PriceLine>();
        var undated = 0;
        var alerts = 0;
        foreach (var line in lines)
        {
            if (line.IsAlert)
            {
                alerts++;
            }
            else if (ParseLabel(line.Label) is not { } origin)
            {
                undated++;
            }
            else
            {
                var source = FindSource(origin.Name, origin.Date, line.Price, sessions.Concat(parts));
                if (sessions.Any(s => !s.IsEmpty && SessionNames.IsDay(s.Session.Name) && IsNewer(s, source, origin.Date) && Crosses(s, line.Price, marginRows)))
                {
                    crossed.Add(line);
                }
            }
        }

        return new CrossedLinesResult(crossed, undated, alerts);
    }

    /// <summary>Nazwa poziomu i data handlowa z opisu linii; null – opis nie jest opisem poziomu profilu.</summary>
    public static (string Name, DateOnly Date)? ParseLabel(string? label)
    {
        var match = LevelLabel().Match(label ?? string.Empty);
        return match.Success && DateOnly.TryParseExact(match.Groups[2].Value, "dd'.'MM'.'yyyy",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (match.Groups[1].Value, date)
            : null;
    }

    /// <summary>
    /// Początek sesji, z której pochodzi poziom. Noc i dzień mają tę samą datę handlową, więc rozstrzyga cena poziomu;
    /// gdy pasuje kilka profili – najnowszy. Null – linia przesunięta albo profil niewczytany.
    /// </summary>
    private static DateTime? FindSource(string name, DateOnly date, decimal price, IEnumerable<ProfileSnapshot> profiles) =>
        profiles
            .Where(p => !p.IsEmpty && p.TradingDate == date && HasLevel(p, name, price))
            .Max(p => (DateTime?)p.SessionStart);

    /// <summary>Czy cena jest dokładnie poziomem <paramref name="name"/> profilu.</summary>
    internal static bool HasLevel(ProfileSnapshot p, string name, decimal price) => name switch
    {
        "HIGH" => p.High == price,
        "LOW" => p.Low == price,
        "POC" => p.Poc == price,
        "HB" => ProfileLineLevelsExtensions.Halfback(p) == price,
        _ => SessionNames.IsDay(p.Session.Name), // słabe poziomy (WEAK_…) powstają tylko z sesji kasowej
    };

    private static bool IsNewer(ProfileSnapshot session, DateTime? source, DateOnly date) =>
        source is { } start ? session.SessionStart > start : session.TradingDate > date;

    private static bool Crosses(ProfileSnapshot session, decimal price, int marginRows)
    {
        var margin = Math.Max(marginRows * session.RowHeight, session.TickSize);
        return session.Low <= price - margin && session.High >= price + margin;
    }

    [GeneratedRegex(@"^(HIGH|LOW|POC|HB|WEAK_HIGH|WEAK_LOW|WEAK_PROFILE)_(\d\d\.\d\d\.\d{4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex LevelLabel();
}
