namespace MarketProfile.Core;

/// <summary>Rodzaj słabego (istotnego) poziomu cenowego. Kolejne rodzaje poziomów dopisujemy tutaj.</summary>
public enum WeakLevelKind
{
    /// <summary>WEAK_HIGH – kilka słupków kończy się na szczycie profilu (brak „ogona”).</summary>
    WeakHigh,

    /// <summary>WEAK_LOW – kilka słupków kończy się na dole profilu.</summary>
    WeakLow,

    /// <summary>WEAK_PROFILE – dwie kolejne sesje kasowe kończą się (szczytem albo dołem) na tym samym poziomie.</summary>
    WeakProfile,
}

/// <summary>Po której stronie ceny leży poziom: szczyt (unieważnia go cena wyżej) albo dół (cena niżej).</summary>
public enum LevelSide
{
    High,
    Low,
}

/// <summary>Progi ważności poziomu – w wierszach TPO, osobno dla każdego instrumentu.</summary>
public sealed record WeakLevelRules(int ExtremeRows, int ProfileRows, int CrossRows)
{
    public static WeakLevelRules For(Instrument instrument) => new(
        Math.Max(1, instrument.WeakExtremeRows), Math.Max(1, instrument.WeakProfileRows), Math.Max(1, instrument.WeakCrossRows));
}

/// <summary>
/// Słaby poziom cenowy: rodzaj, strona, cena, data handlowa sesji i czas wystąpienia zdarzenia (czas giełdy) –
/// dla WEAK_HIGH / WEAK_LOW początek okresu TPO, który drugi doszedł do skrajnego poziomu; dla WEAK_PROFILE
/// początek okresu, w którym druga sesja doszła do poziomu poprzedniej.
/// </summary>
public sealed partial record WeakLevel(WeakLevelKind Kind, LevelSide Side, decimal Price, DateOnly TradingDate, DateTime OccurredAt)
{
    /// <summary>Nazwa rodzaju w opisie linii.</summary>
    public string Name => Kind switch
    {
        WeakLevelKind.WeakHigh => "WEAK_HIGH",
        WeakLevelKind.WeakLow => "WEAK_LOW",
        _ => "WEAK_PROFILE",
    };

    /// <summary>Opis linii, np. WEAK_HIGH_02.12.2026.</summary>
    public string Label => LabelFor(Name, TradingDate);

    /// <summary>Klucz poziomu (jeden poziom danego rodzaju i strony na sesję).</summary>
    public (WeakLevelKind, LevelSide, DateOnly) Key => (Kind, Side, TradingDate);

    /// <summary>Opis linii poziomu profilu: NAZWA_dd.MM.yyyy.</summary>
    public static string LabelFor(string name, DateOnly date) =>
        $"{name}_{date.ToString("dd'.'MM'.'yyyy", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Strona wykresu, po której domyślnie stoi opis linii poziomu profilu: słabe poziomy – po lewej, pozostałe – po prawej.</summary>
    public static LabelPosition LabelSide(string label) =>
        CrossedLines.ParseLabel(label) is { } l && l.Name.StartsWith("WEAK_", StringComparison.Ordinal)
            ? LabelPosition.Left
            : LabelPosition.Right;

    /// <summary>Linia słabego poziomu z opisem przestawionym na lewo; inne linie i poziomy alarmowe – bez zmian (ten sam obiekt).</summary>
    public static PriceLine MoveLabelLeft(PriceLine line) =>
        !line.IsAlert && line.LabelPosition != LabelPosition.Left && LabelSide(line.Label) == LabelPosition.Left
            ? line with { LabelPosition = LabelPosition.Left }
            : line;

    /// <summary>
    /// Opis zapisany w starym formacie (NAZWA_dd:MM:yy, np. WEAK_LOW_27:11:25) → nowy (NAZWA_dd.MM.yyyy);
    /// inne opisy bez zmian.
    /// </summary>
    public static string? MigrateLabel(string? label)
    {
        if (label is null)
        {
            return null;
        }

        var match = OldLabel().Match(label);
        return match.Success
            ? $"{match.Groups[1].Value}_{match.Groups[2].Value}.{match.Groups[3].Value}.20{match.Groups[4].Value}"
            : label;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(HIGH|LOW|POC|HB|WEAK_HIGH|WEAK_LOW|WEAK_PROFILE)_(\d\d):(\d\d):(\d\d)$")]
    private static partial System.Text.RegularExpressions.Regex OldLabel();
}

/// <summary>
/// Wykrywanie słabych poziomów na profilach sesji kasowej i sprawdzanie, czy późniejsza cena je unieważniła.
/// „N TPO” = N wierszy profilu (N × wysokość wiersza instrumentu).
/// </summary>
public static class WeakLevelDetector
{
    private static long Row(decimal price, decimal rowHeight) => (long)Math.Floor(price / rowHeight);

    /// <summary>
    /// Słaby szczyt / dół profilu: co najmniej 2 okresy TPO kończą się na skrajnym wierszu albo bliżej niż
    /// <paramref name="extremeRows"/> wierszy od niego. Null – skraj jest „mocny” (pojedynczy słupek, ogon).
    /// </summary>
    public static WeakLevel? FindWeakExtreme(ProfileSnapshot profile, LevelSide side, int extremeRows)
    {
        if (profile.IsEmpty || profile.RowHeight <= 0)
        {
            return null;
        }

        var h = profile.RowHeight;
        var extremeRow = Row(side == LevelSide.High ? profile.High : profile.Low, h);
        var touching = profile.Periods
            .Where(p => side == LevelSide.High
                ? extremeRow - Row(p.High, h) < extremeRows
                : Row(p.Low, h) - extremeRow < extremeRows)
            .OrderBy(p => p.Index)
            .ToList();

        if (touching.Count < 2)
        {
            return null;
        }

        return new WeakLevel(side == LevelSide.High ? WeakLevelKind.WeakHigh : WeakLevelKind.WeakLow, side,
            side == LevelSide.High ? profile.High : profile.Low, profile.TradingDate, touching[1].Start);
    }

    /// <summary>
    /// Słaby profil: szczyt (albo dół) sesji <paramref name="current"/> różni się od szczytu (dołu) poprzedniej sesji
    /// kasowej mniej niż o <paramref name="profileRows"/> wierszy. Poziom = skrajniejsza z dwóch cen.
    /// </summary>
    public static WeakLevel? FindWeakProfile(ProfileSnapshot previous, ProfileSnapshot current, LevelSide side, int profileRows)
    {
        if (previous.IsEmpty || current.IsEmpty || current.RowHeight <= 0)
        {
            return null;
        }

        var h = current.RowHeight;
        var high = side == LevelSide.High;
        var prevRow = Row(high ? previous.High : previous.Low, h);
        var curRow = Row(high ? current.High : current.Low, h);
        if (Math.Abs(prevRow - curRow) >= profileRows)
        {
            return null;
        }

        // Chwila zdarzenia: pierwszy okres bieżącej sesji, który doszedł do strefy poziomu poprzedniej sesji.
        var reached = current.Periods
            .OrderBy(p => p.Index)
            .FirstOrDefault(p => high ? prevRow - Row(p.High, h) < profileRows : Row(p.Low, h) - prevRow < profileRows);

        return new WeakLevel(WeakLevelKind.WeakProfile, side,
            high ? Math.Max(previous.High, current.High) : Math.Min(previous.Low, current.Low),
            current.TradingDate, reached?.Start ?? current.SessionStart);
    }

    /// <summary>Czy zakres cen (high / low) przeszedł za poziom o co najmniej <paramref name="crossRows"/> wierszy.</summary>
    public static bool IsCrossed(WeakLevel level, decimal high, decimal low, decimal rowHeight, int crossRows)
    {
        var distance = crossRows * rowHeight;
        return level.Side == LevelSide.High ? high >= level.Price + distance : low <= level.Price - distance;
    }

    /// <summary>Czy poziom unieważniła któraś z sesji kasowych, które zaczęły się po jego wystąpieniu (cena nocna się nie liczy).</summary>
    public static bool IsCrossedLater(WeakLevel level, IEnumerable<ProfileSnapshot> profiles, int crossRows) =>
        profiles.Any(p => !p.IsEmpty && SessionNames.IsDay(p.Session.Name) && p.SessionStart > level.OccurredAt &&
                          IsCrossed(level, p.High, p.Low, p.RowHeight, crossRows));

    /// <summary>
    /// Wszystkie słabe poziomy zakończonych sesji kasowych (sesja jest zakończona, gdy po niej jest już kolejny profil),
    /// także te już unieważnione – <see cref="IsCrossedLater"/> mówi, które nadal obowiązują.
    /// </summary>
    /// <param name="profiles">Pełne profile (wszystkie sesje) w kolejności czasu.</param>
    public static IReadOnlyList<WeakLevel> Detect(IReadOnlyList<ProfileSnapshot> profiles, WeakLevelRules rules)
    {
        var result = new List<WeakLevel>();
        ProfileSnapshot? previousDay = null;
        for (var i = 0; i < profiles.Count - 1; i++)
        {
            var day = profiles[i];
            if (!SessionNames.IsDay(day.Session.Name) || day.IsEmpty)
            {
                continue;
            }

            foreach (var side in (LevelSide[])[LevelSide.High, LevelSide.Low])
            {
                if (FindWeakExtreme(day, side, rules.ExtremeRows) is { } extreme)
                {
                    result.Add(extreme);
                }

                if (previousDay is not null && FindWeakProfile(previousDay, day, side, rules.ProfileRows) is { } weakProfile)
                {
                    result.Add(weakProfile);
                }
            }

            previousDay = day;
        }

        return result;
    }
}
