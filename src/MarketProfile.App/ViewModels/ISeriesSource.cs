using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Źródło serii wykresów siatki (<see cref="ChartGridViewModel"/>, <see cref="VolatilityChartViewModel"/>): jakie symbole
/// wolno użyć w formułach, skąd wziąć ich punkty i jak opisać braki. „Analizy” – indeksy z tabel <c>*_bars</c>,
/// „Fundamenty” – wyniki i wskaźniki spółek z SEC.
/// </summary>
public interface ISeriesSource
{
    /// <summary>Parsuje formułę z symbolami tego źródła; null i opis błędu, gdy niepoprawna.</summary>
    SeriesFormula? Parse(string text, out string? error);

    /// <summary>Punkty symboli (brak danych – pusta lista albo brak klucza).</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>> LoadAsync(IReadOnlySet<string> symbols, BarInterval interval);

    /// <summary>Interwał podstawowy wykresu (Analizy – dzienny, Fundamenty – miesięczna oś dla kwartałów).</summary>
    BarInterval BaseInterval { get; }

    /// <summary>Czy źródło ma w ogóle świece 30 min (przycisk „30 min” na pasku wykresu).</summary>
    bool HasIntraday { get; }

    /// <summary>Czy symbol ma świece 30 min.</summary>
    bool SupportsIntraday(string symbol);

    /// <summary>Zakresy czasu do wyboru (wartość – opis).</summary>
    IReadOnlyList<KeyValuePair<VolatilityRange, string>> Ranges { get; }

    /// <summary>Zakres nowego wykresu.</summary>
    VolatilityRange DefaultRange { get; }

    /// <summary>Seria wpisana na start w oknie „Dodaj wskaźnik”.</summary>
    string DefaultExpression { get; }

    /// <summary>Podpowiedzi serii w oknie „Dodaj wskaźnik” (poza seriami wykresu).</summary>
    IEnumerable<string> ExpressionOptions { get; }

    /// <summary>Opis pustego wykresu, gdy symbole nie mają danych.</summary>
    string MissingText(IReadOnlyList<string> missing, BarInterval interval);
}
