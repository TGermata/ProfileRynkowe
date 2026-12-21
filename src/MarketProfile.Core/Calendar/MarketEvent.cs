namespace MarketProfile.Core.Calendar;

/// <summary>Rodzaj wydarzenia w kalendarzu aplikacji.</summary>
public enum MarketEventCategory
{
    /// <summary>Publikacja danych makro (CPI, NFP, PKB…).</summary>
    Macro,

    /// <summary>Posiedzenie FOMC (decyzja, konferencja, protokół).</summary>
    Fomc,

    /// <summary>Wygasanie kontraktów / opcji, rolowanie.</summary>
    Expiration,

    /// <summary>Wyniki spółki.</summary>
    Earnings,

    /// <summary>Święto giełdowe – rynek zamknięty.</summary>
    Holiday,

    /// <summary>Sesja skrócona.</summary>
    EarlyClose,

    /// <summary>Własny termin użytkownika.</summary>
    User,

    /// <summary>Wydarzenie z importowanego kalendarza (ICS – Google, Outlook…).</summary>
    Imported,
}

/// <summary>
/// Wydarzenie kalendarza aplikacji. <see cref="Id"/> – „źródło:identyfikator w źródle” (dla własnych terminów –
/// „user:GUID”), dzięki czemu ponowna synchronizacja źródła nadpisuje te same wydarzenia zamiast je dublować.
/// </summary>
/// <param name="Start">Początek (dla całodniowych – północ dnia w strefie ET).</param>
/// <param name="Importance">Waga 1–3 (★–★★★) ze źródeł; 4 (★★★★) – szczególnie ważne, ustawia tylko użytkownik.</param>
/// <param name="Hidden">Ukryte przez użytkownika (zostaje ukryte po kolejnych synchronizacjach).</param>
/// <param name="OnChart">Na wykresach: null – wg wagi z ustawień, true/false – wybór użytkownika (przeżywa synchronizacje).</param>
public sealed record MarketEvent(
    string Id,
    string Source,
    string Title,
    MarketEventCategory Category,
    int Importance,
    DateTimeOffset Start,
    DateTimeOffset? End = null,
    bool AllDay = false,
    string? Symbol = null,
    string Notes = "",
    bool Hidden = false,
    bool? OnChart = null)
{
    /// <summary>Źródło własnych terminów użytkownika.</summary>
    public const string UserSource = "user";

    /// <summary>Czy to własny termin (edytowalny w całości).</summary>
    public bool IsUser => Source == UserSource;

    /// <summary>Waga „szczególnie ważne” (★★★★) – ustawiana tylko przez użytkownika, przeżywa synchronizacje.</summary>
    public const int SpecialImportance = 4;

    /// <summary>Wydarzenie szczególnie ważne (★★★★).</summary>
    public bool IsSpecial => Importance >= SpecialImportance;

    /// <summary>Gwiazdki wagi, np. „★★★” (szczególnie ważne – „★★★★”).</summary>
    public string Stars => new('★', Math.Clamp(Importance, 1, SpecialImportance));

    /// <summary>Identyfikator wydarzenia ze źródła.</summary>
    public static string MakeId(string source, string externalId) => $"{source}:{externalId}";
}

/// <summary>Polskie nazwy kategorii.</summary>
public static class MarketEventCategories
{
    public static string DisplayName(this MarketEventCategory category) => category switch
    {
        MarketEventCategory.Macro => "Makro",
        MarketEventCategory.Fomc => "FOMC",
        MarketEventCategory.Expiration => "Wygasanie",
        MarketEventCategory.Earnings => "Wyniki",
        MarketEventCategory.Holiday => "Święto",
        MarketEventCategory.EarlyClose => "Krótka sesja",
        MarketEventCategory.User => "Własne",
        MarketEventCategory.Imported => "Import",
        _ => category.ToString(),
    };
}
