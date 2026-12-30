namespace MarketProfile.Core;

/// <summary>
/// Dodawanie linii poziomów profilu bez duplikatów: profil ma najwyżej jedną zwykłą linię danego poziomu
/// (HIGH i WEAK_HIGH to ten sam poziom, tak samo LOW i WEAK_LOW). Poziomów alarmowych nie zmienia ani nie usuwa.
/// Gdy nic się nie zmienia, zwraca tę samą listę (ten sam obiekt).
/// </summary>
public static class ProfileLineMerge
{
    /// <summary>
    /// Dodaje linie poziomów profilu z menu: na tej samej cenie zostaje dotychczasowa linia (ze swoim stylem),
    /// linia tego poziomu na innej cenie jest zastępowana nową.
    /// </summary>
    /// <param name="existing">Linie na wykresie.</param>
    /// <param name="added">Nowe linie z opisem NAZWA_dd.MM.yyyy, wszystkie z profilu <paramref name="profile"/>.</param>
    /// <param name="profile">Profil (albo część rozbitego profilu), którego linie są dodawane.</param>
    /// <param name="profiles">Wszystkie profile – do rozpoznania starszych linii bez zapisanego źródła.</param>
    public static IReadOnlyList<PriceLine> Add(IReadOnlyList<PriceLine> existing, IEnumerable<PriceLine> added,
        ProfileSnapshot profile, IReadOnlyList<ProfileSnapshot> profiles)
    {
        var result = existing.ToList();
        var changed = false;
        foreach (var line in added)
        {
            var owned = result.Where(l => IsSameLevel(l, line) && BelongsTo(l, profile, profiles)).ToList();
            var hasAlert = owned.Any(l => l.IsAlert && l.Price == line.Price);
            var kept = hasAlert ? null : owned.FirstOrDefault(l => !l.IsAlert && l.Price == line.Price);

            changed |= result.RemoveAll(l => !l.IsAlert && l.Id != kept?.Id && owned.Any(o => o.Id == l.Id)) > 0;
            if (kept is not null)
            {
                changed |= MarkWeak(result, kept, line);
            }
            else if (!hasAlert && !result.Any(l => l.Price == line.Price && l.Label == line.Label))
            {
                result.Add(line);
                changed = true;
            }
        }

        return changed ? result : existing;
    }

    /// <summary>
    /// Dodaje linie słabych poziomów: linia HIGH / LOW tej sesji na tej samej cenie dostaje opis WEAK_… zamiast drugiej
    /// linii. Niczego nie usuwa (wykrywanie automatyczne nie podlega cofaniu).
    /// </summary>
    public static (IReadOnlyList<PriceLine> Lines, int Added) AddWeak(IReadOnlyList<PriceLine> existing, IEnumerable<PriceLine> added)
    {
        var result = existing.ToList();
        var count = 0;
        var changed = false;
        foreach (var line in added)
        {
            var same = result.Where(l => l.Price == line.Price && (l.Label == line.Label || IsSameLevel(l, line) &&
                (l.SourceStart is null || line.SourceStart is null || l.SourceStart == line.SourceStart))).ToList();
            if (same.Count == 0)
            {
                result.Add(line);
                count++;
                changed = true;
            }
            else if (!same.Any(l => l.IsAlert || l.Label == line.Label))
            {
                changed |= MarkWeak(result, same[0], line);
            }
        }

        return (changed ? result : existing, count);
    }

    /// <summary>Linia HIGH / LOW przejmuje opis słabego poziomu i jego stronę (odwrotnie – nie: WEAK_… zostaje).</summary>
    private static bool MarkWeak(List<PriceLine> lines, PriceLine kept, PriceLine added)
    {
        if (!added.Label.StartsWith("WEAK_", StringComparison.Ordinal) || kept.Label == added.Label)
        {
            return false;
        }

        lines[lines.FindIndex(l => l.Id == kept.Id)] = kept with { Label = added.Label, LabelPosition = WeakLevel.LabelSide(added.Label) };
        return true;
    }

    /// <summary>Ten sam rodzaj poziomu i ta sama data handlowa w opisie.</summary>
    private static bool IsSameLevel(PriceLine a, PriceLine b) =>
        CrossedLines.ParseLabel(a.Label) is { } x && CrossedLines.ParseLabel(b.Label) is { } y &&
        x.Date == y.Date && Kind(x.Name) == Kind(y.Name);

    private static string Kind(string name) => name switch
    {
        "WEAK_HIGH" => "HIGH",
        "WEAK_LOW" => "LOW",
        _ => name,
    };

    /// <summary>
    /// Czy linia (o dacie z opisu zgodnej z profilem) pochodzi z tego profilu. Starsze linie nie mają zapisanego źródła:
    /// rozstrzyga cena poziomu, a gdy nie pasuje do żadnego profilu – słabe poziomy należą do sesji dziennej,
    /// pozostałe uznajemy za linie tego profilu.
    /// </summary>
    private static bool BelongsTo(PriceLine line, ProfileSnapshot profile, IReadOnlyList<ProfileSnapshot> profiles)
    {
        if (line.SourceStart is { } source)
        {
            return source == profile.PartStart;
        }

        var (name, date) = CrossedLines.ParseLabel(line.Label)!.Value;
        var kind = Kind(name);
        if (CrossedLines.HasLevel(profile, kind, line.Price))
        {
            return true;
        }

        if (profiles.Any(p => !p.IsEmpty && p.TradingDate == date && p.PartStart != profile.PartStart &&
                              CrossedLines.HasLevel(p, kind, line.Price)))
        {
            return false;
        }

        return kind == name || SessionNames.IsDay(profile.Session.Name) && profile.PartStart == profile.SessionStart;
    }
}
