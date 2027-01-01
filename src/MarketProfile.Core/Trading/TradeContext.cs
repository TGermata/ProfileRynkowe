namespace MarketProfile.Core.Trading;

/// <summary>Kontekst TPO w chwili wejścia – wyłącznie z danych znanych w tej chwili (profil bieżącej sesji jest niedokończony).</summary>
public sealed record TradeContext
{
    public required string Session { get; init; }
    public required DateOnly TradingDate { get; init; }

    /// <summary>Litera okresu, w którym było wejście.</summary>
    public required char Letter { get; init; }
    public int TpoMinutes { get; init; }

    // --- Bieżąca sesja (null – wejście przed pierwszymi danymi sesji) ---
    public decimal? Poc { get; init; }
    public decimal? ValueAreaHigh { get; init; }
    public decimal? ValueAreaLow { get; init; }

    /// <summary>Wejście względem obszaru wartości, jaki był wtedy: nad, w, pod.</summary>
    public ValueLocation EntryVsValue { get; init; }

    // --- Poprzednia zakończona sesja dzienna ---
    public decimal? PreviousPoc { get; init; }
    public decimal? PreviousValueAreaHigh { get; init; }
    public decimal? PreviousValueAreaLow { get; init; }
    public ValueLocation EntryVsPreviousValue { get; init; }

    // --- Otwarcie ---
    public ValueLocation OpenVsPreviousValue { get; init; }

    /// <summary>Typ otwarcia; <see cref="Core.OpenType.None"/> przed końcem litery B i w sesji nocnej.</summary>
    public OpenType OpenType { get; init; }
    public int OpenDirection { get; init; }

    // --- Najbliższy poziom ---
    public string? NearestLevel { get; init; }
    public decimal? NearestLevelPrice { get; init; }

    /// <param name="profiles">Profile pełnych sesji od najstarszego, zbudowane tylko z danych do chwili wejścia.</param>
    /// <param name="price">Cena wejścia.</param>
    /// <param name="local">Czas wejścia w strefie giełdy.</param>
    /// <returns>Null – wejście poza godzinami sesji.</returns>
    public static TradeContext? Create(ProfileSettings settings, IReadOnlyList<ProfileSnapshot> profiles, decimal price, DateTime local)
    {
        SessionDefinition? session = null;
        var start = default(DateTime);
        foreach (var candidate in settings.Sessions)
        {
            if (candidate.TryGetSessionStart(local, out start))
            {
                session = candidate;
                break;
            }
        }

        if (session is null)
        {
            return null;
        }

        var tpoMinutes = (int)settings.TpoPeriod.TotalMinutes;
        var period = (int)((local - start).Ticks / settings.TpoPeriod.Ticks);
        var filled = profiles.Where(p => !p.IsEmpty).ToList();
        var current = filled.Find(p => p.Session.Name == session.Name && p.SessionStart == start);
        var earlier = filled.Where(p => p.SessionStart < start).ToList();
        var previous = earlier.LastOrDefault(p => SessionNames.IsDay(p.Session.Name));
        var stats = current is null ? null : ProfileAnalyzer.Analyze(current, earlier, isComplete: false, tpoMinutes);

        // Typ otwarcia wynika z zamknięcia litery B – w jej trakcie jeszcze się zmienia.
        var openKnown = stats is { IsDaySession: true } && period >= 2;
        var nearest = Levels(stats, previous, settings, period)
            .Select(l => (l.Name, l.Price, Distance: Math.Abs(price - l.Price)))
            .OrderBy(l => l.Distance)
            .FirstOrDefault();

        return new TradeContext
        {
            Session = session.Name,
            TradingDate = current?.TradingDate ?? DateOnly.FromDateTime((start + session.Duration).AddTicks(-1)),
            Letter = TpoLetters.ForPeriod(period),
            TpoMinutes = tpoMinutes,
            Poc = current?.Poc,
            ValueAreaHigh = current?.ValueAreaHigh,
            ValueAreaLow = current?.ValueAreaLow,
            EntryVsValue = current is null ? ValueLocation.None
                : ProfileAnalyzer.LocateOpen(price, decimal.MaxValue, decimal.MinValue, current.ValueAreaHigh, current.ValueAreaLow, current.RowHeight),
            PreviousPoc = previous?.Poc,
            PreviousValueAreaHigh = previous?.ValueAreaHigh,
            PreviousValueAreaLow = previous?.ValueAreaLow,
            EntryVsPreviousValue = previous is null ? ValueLocation.None
                : ProfileAnalyzer.LocateOpen(price, previous.High, previous.Low, previous.ValueAreaHigh, previous.ValueAreaLow, previous.RowHeight),
            OpenVsPreviousValue = stats?.OpenVsPreviousValue ?? ValueLocation.None,
            OpenType = openKnown ? stats!.OpenType : OpenType.None,
            OpenDirection = openKnown ? stats!.OpenDirection : 0,
            NearestLevel = nearest.Name,
            NearestLevelPrice = nearest.Name is null ? null : nearest.Price,
        };
    }

    private static IEnumerable<(string Name, decimal Price)> Levels(ProfileStats? stats, ProfileSnapshot? previous, ProfileSettings settings, int period)
    {
        if (stats is not null)
        {
            yield return ("POC", stats.Poc);
            yield return ("VAH", stats.ValueAreaHigh);
            yield return ("VAL", stats.ValueAreaLow);

            // IB jest poziomem dopiero po zakończeniu – wcześniej to po prostu bieżące High i Low.
            if (period >= settings.InitialBalancePeriods && stats is { IbHigh: { } ibh, IbLow: { } ibl })
            {
                yield return ("IBH", ibh);
                yield return ("IBL", ibl);
            }

            if (stats is { OvernightHigh: { } onh, OvernightLow: { } onl })
            {
                yield return ("ONH", onh);
                yield return ("ONL", onl);
            }

            if (stats.OvernightPoc is { } onpoc)
            {
                yield return ("ONPOC", onpoc);
            }
        }

        if (previous is not null)
        {
            yield return ("POC poprz.", previous.Poc);
            yield return ("VAH poprz.", previous.ValueAreaHigh);
            yield return ("VAL poprz.", previous.ValueAreaLow);
            yield return ("High poprz.", previous.High);
            yield return ("Low poprz.", previous.Low);
        }
    }
}

/// <summary>
/// Największy ruch ceny przeciw pozycji (MAE) i na jej korzyść (MFE) od wejścia do wyjścia: punkty na kontrakt, zawsze ≥ 0.
/// </summary>
/// <param name="IsApproximate">Część danych to świece 1-min – przebieg ceny wewnątrz minuty nie jest znany.</param>
public sealed record TradeExcursion(decimal Adverse, decimal Favorable, bool IsApproximate)
{
    /// <param name="range">Zakresy cen od wejścia do wyjścia (tick = Low i High równe).</param>
    public static TradeExcursion Of(int direction, decimal entry, IEnumerable<(decimal Low, decimal High, bool IsBar)> range)
    {
        decimal low = entry, high = entry;
        var approximate = false;
        foreach (var (l, h, isBar) in range)
        {
            low = Math.Min(low, l);
            high = Math.Max(high, h);
            approximate |= isBar;
        }

        return direction > 0 ? new(entry - low, high - entry, approximate) : new(high - entry, entry - low, approximate);
    }
}
