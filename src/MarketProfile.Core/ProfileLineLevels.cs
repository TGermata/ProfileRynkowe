namespace MarketProfile.Core;

/// <summary>Poziomy profilu, na których można dodać linie cenowe z menu podręcznego profilu.</summary>
[Flags]
public enum ProfileLineLevels
{
    /// <summary>Żaden poziom.</summary>
    None = 0,

    /// <summary>Najwyższa cena profilu.</summary>
    High = 1,

    /// <summary>Najniższa cena profilu.</summary>
    Low = 2,

    /// <summary>Point of Control.</summary>
    Poc = 4,

    /// <summary>HalfBack – połowa zakresu profilu.</summary>
    Halfback = 8,
}

/// <summary>Ceny i opisy poziomów <see cref="ProfileLineLevels"/>.</summary>
public static class ProfileLineLevelsExtensions
{
    /// <summary>HalfBack – (High + Low) / 2 zaokrąglone do ticka (tak jak w parametrach profilu).</summary>
    public static decimal Halfback(ProfileSnapshot profile)
    {
        var mid = (profile.High + profile.Low) / 2;
        return profile.TickSize > 0
            ? Math.Round(mid / profile.TickSize, MidpointRounding.AwayFromZero) * profile.TickSize
            : mid;
    }

    /// <summary>Zaznaczone poziomy w stałej kolejności: (skrót do opisu, cena).</summary>
    public static IEnumerable<(string Name, decimal Price)> Prices(this ProfileLineLevels levels, ProfileSnapshot profile)
    {
        if (levels.HasFlag(ProfileLineLevels.High))
        {
            yield return ("HIGH", profile.High);
        }

        if (levels.HasFlag(ProfileLineLevels.Low))
        {
            yield return ("LOW", profile.Low);
        }

        if (levels.HasFlag(ProfileLineLevels.Poc))
        {
            yield return ("POC", profile.Poc);
        }

        if (levels.HasFlag(ProfileLineLevels.Halfback))
        {
            yield return ("HB", Halfback(profile));
        }
    }
}
