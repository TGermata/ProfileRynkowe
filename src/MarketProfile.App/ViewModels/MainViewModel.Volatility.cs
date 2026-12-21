using System.Collections.ObjectModel;
using System.Windows.Input;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>Seria na liście panelu zakładki „Analizy”: indeks z bazy albo formuła użytkownika.</summary>
public sealed record VolatilitySeriesOption(string Expression, string Description, bool IsFormula);

/// <summary>
/// Zakładka „Analizy”: siatka pól (domyślnie 2×2), do których przeciąga się wykresy, indeksy (SPX, VIX, VVIX, VIX9D,
/// VIX3M, VIX6M, SKEW) i formuły (np. VIX/VIX3M). Dane – z tabel analitycznych <c>*_bars</c> (<see cref="IndexBarsStore"/>),
/// układ – w <see cref="VolatilityLayoutStore"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks zakładki „Analizy” (kolejność jak w MainWindow.xaml).</summary>
    public const int VolatilityTab = 5;

    private VolatilityLayout? _volatilityLayout;
    private IndexBarsStore? _indexBarsStore;
    private readonly Dictionary<(string Symbol, BarInterval Interval), IReadOnlyList<SeriesPoint>> _volatilityData = [];
    private readonly SemaphoreSlim _volatilityDataLock = new(1, 1);
    private string _newFormulaText = string.Empty;
    private string _newFormulaError = string.Empty;

    /// <summary>Pola siatki (wierszami).</summary>
    public ObservableCollection<VolatilityCellViewModel> VolatilityCells { get; } = [];

    /// <summary>Indeksy i formuły do przeciągania na wykresy.</summary>
    public ObservableCollection<VolatilitySeriesOption> VolatilitySeriesOptions { get; } = [];

    /// <summary>Dostępne układy siatki (wiersze × kolumny).</summary>
    public IReadOnlyList<string> VolatilityGridOptions { get; } = ["1×1", "1×2", "2×1", "2×2", "2×3", "3×2", "3×3", "4×4"];

    private VolatilityLayout VolatilityLayout => _volatilityLayout ??= InitVolatilityLayout();

    public int VolatilityRows => VolatilityLayout.Rows;
    public int VolatilityColumns => VolatilityLayout.Columns;

    /// <summary>Wagi wysokości wierszy siatki (długość = liczba wierszy; równe, gdy nie zapisano).</summary>
    public IReadOnlyList<double> VolatilityRowSizes => GridWeights(VolatilityLayout.RowSizes, VolatilityLayout.Rows);

    /// <summary>Wagi szerokości kolumn siatki.</summary>
    public IReadOnlyList<double> VolatilityColumnSizes => GridWeights(VolatilityLayout.ColumnSizes, VolatilityLayout.Columns);

    private static double[] GridWeights(List<double> saved, int count) =>
        saved.Count == count && saved.All(w => double.IsFinite(w) && w > 0) ? [.. saved] : [.. Enumerable.Repeat(1.0, count)];

    /// <summary>Wielkości pól po przeciągnięciu uchwytu (wagi proporcjonalne) – zapis z układem.</summary>
    public void SetVolatilityGridSizes(IReadOnlyList<double> rows, IReadOnlyList<double> columns)
    {
        VolatilityLayout.RowSizes = [.. rows.Select(r => Math.Round(r, 1))];
        VolatilityLayout.ColumnSizes = [.. columns.Select(c => Math.Round(c, 1))];
        SaveVolatilityLayout();
    }

    /// <summary>Wybrany układ siatki, np. „2×2”.</summary>
    public string VolatilityGrid
    {
        get => $"{VolatilityLayout.Rows}×{VolatilityLayout.Columns}";
        set
        {
            var parts = value?.Split('×');
            if (parts is not { Length: 2 } || !int.TryParse(parts[0], out var rows) || !int.TryParse(parts[1], out var columns) ||
                (rows == VolatilityLayout.Rows && columns == VolatilityLayout.Columns))
            {
                return;
            }

            VolatilityLayout.Rows = rows;
            VolatilityLayout.Columns = columns;
            VolatilityLayout.RowSizes.Clear();      // nowy układ – pola równe
            VolatilityLayout.ColumnSizes.Clear();
            SaveVolatilityLayout();
            RebuildVolatilityCells();
        }
    }

    /// <summary>Informacja o wykresach w polach poza bieżącą siatką (zostają zapisane i wracają po jej powiększeniu).</summary>
    public string VolatilityHiddenInfo
    {
        get
        {
            var hidden = VolatilityLayout.Charts.Count(c => c.Cell >= VolatilityLayout.Rows * VolatilityLayout.Columns);
            return hidden > 0 ? $"Ukryte wykresy poza siatką: {hidden} – powiększ siatkę, żeby je zobaczyć" : string.Empty;
        }
    }

    /// <summary>Tekst nowej formuły (pole w panelu).</summary>
    public string NewFormulaText
    {
        get => _newFormulaText;
        set
        {
            if (SetProperty(ref _newFormulaText, value))
            {
                NewFormulaError = string.Empty;
            }
        }
    }

    /// <summary>Błąd ostatnio dodawanej formuły (pusty – bez błędu).</summary>
    public string NewFormulaError
    {
        get => _newFormulaError;
        private set => SetProperty(ref _newFormulaError, value);
    }

    private ICommand? _addFormulaCommand;
    private ICommand? _removeFormulaCommand;

    public ICommand AddFormulaCommand => _addFormulaCommand ??= new RelayCommand(AddFormula);

    public ICommand RemoveFormulaCommand => _removeFormulaCommand ??= new RelayCommand(p =>
    {
        if (p is VolatilitySeriesOption { IsFormula: true } option)
        {
            VolatilityLayout.Formulas.RemoveAll(f => f == option.Expression);
            VolatilitySeriesOptions.Remove(option);
            SaveVolatilityLayout();
        }
    });

    private VolatilityLayout InitVolatilityLayout()
    {
        var layout = VolatilityLayoutStore.Load();
        foreach (var index in Instrument.AnalysisIndices)
        {
            VolatilitySeriesOptions.Add(new VolatilitySeriesOption(index.Instrument.Symbol,
                $"{index.Instrument.Description} – {(index.Intraday ? "D i 30 min" : "D")}", false));
        }

        foreach (var formula in layout.Formulas)
        {
            VolatilitySeriesOptions.Add(new VolatilitySeriesOption(formula, "Formuła", true));
        }

        _volatilityLayout = layout;
        RebuildVolatilityCells();
        return layout;
    }

    private void AddFormula()
    {
        var formula = SeriesFormula.TryParse(NewFormulaText, out var error);
        if (formula is null)
        {
            NewFormulaError = error ?? "Niepoprawna formuła";
            return;
        }

        if (VolatilitySeriesOptions.Any(o => string.Equals(o.Expression, formula.Text, StringComparison.OrdinalIgnoreCase)))
        {
            NewFormulaError = "Ta seria jest już na liście";
            return;
        }

        VolatilityLayout.Formulas.Add(formula.Text);
        VolatilitySeriesOptions.Add(new VolatilitySeriesOption(formula.Text, "Formuła", true));
        SaveVolatilityLayout();
        NewFormulaText = string.Empty;
    }

    /// <summary>Zakładka na ekranie: świeże dane z bazy dla wszystkich wykresów.</summary>
    private void OnVolatilityTabShown()
    {
        _ = VolatilityLayout;
        ReloadVolatilityCharts();
    }

    /// <summary>Koniec przebiegu pobierania w tle – nowe świece w tabelach analitycznych.</summary>
    private void OnVolatilityBackgroundPass()
    {
        if (IsTabShown(VolatilityTab))
        {
            ReloadVolatilityCharts();
        }
    }

    private void ReloadVolatilityCharts()
    {
        lock (_volatilityData)
        {
            _volatilityData.Clear();
        }

        foreach (var cell in VolatilityCells)
        {
            if (cell.Chart is { } chart)
            {
                RunSafely(chart.ReloadAsync(), "Analizy");
            }
        }
    }

    /// <summary>Dane symboli z tabel analitycznych (w tle, z pamięcią podręczną do następnego odświeżenia).</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>> LoadVolatilityDataAsync(IReadOnlySet<string> symbols,
        BarInterval interval)
    {
        await _volatilityDataLock.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var store = _indexBarsStore ??= new IndexBarsStore(GetStore().FilePath);
                var result = new Dictionary<string, IReadOnlyList<SeriesPoint>>(StringComparer.OrdinalIgnoreCase);
                foreach (var symbol in symbols)
                {
                    IReadOnlyList<SeriesPoint>? points;
                    lock (_volatilityData)
                    {
                        _volatilityData.TryGetValue((symbol, interval), out points);
                    }

                    if (points is null && Instrument.AnalysisIndices.FirstOrDefault(i => i.Instrument.Symbol == symbol) is { } index)
                    {
                        points = store.Read(index, interval);
                        lock (_volatilityData)
                        {
                            _volatilityData[(symbol, interval)] = points;
                        }
                    }

                    result[symbol] = points ?? [];
                }

                return (IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>)result;
            });
        }
        finally
        {
            _volatilityDataLock.Release();
        }
    }

    private VolatilityChartViewModel CreateVolatilityChart(VolatilityChartConfig config) =>
        new(config, LoadVolatilityDataAsync, SaveVolatilityLayout, RemoveVolatilityChart,
            () => VolatilitySeriesOptions.Select(o => o.Expression));

    /// <summary>Pola siatki od nowa (po zmianie układu albo przeniesieniu wykresu); wykresy poza siatką zostają w układzie.</summary>
    private void RebuildVolatilityCells()
    {
        var layout = _volatilityLayout!;
        var count = layout.Rows * layout.Columns;
        var existing = VolatilityCells.Where(c => c.Chart is not null).ToDictionary(c => c.Chart!.Config, c => c.Chart!);
        VolatilityCells.Clear();
        for (var i = 0; i < count; i++)
        {
            var cell = new VolatilityCellViewModel(i);
            if (layout.Charts.FirstOrDefault(c => c.Cell == i) is { } config)
            {
                if (!existing.TryGetValue(config, out var chart))
                {
                    chart = CreateVolatilityChart(config);
                    RunSafely(chart.ReloadAsync(), "Analizy");
                }

                cell.Chart = chart;
            }

            VolatilityCells.Add(cell);
        }

        OnPropertyChanged(nameof(VolatilityRows));
        OnPropertyChanged(nameof(VolatilityColumns));
        OnPropertyChanged(nameof(VolatilityGrid));
        OnPropertyChanged(nameof(VolatilityHiddenInfo));
    }

    private void SaveVolatilityLayout()
    {
        if (_volatilityLayout is { } layout)
        {
            VolatilityLayoutStore.Save(layout);
        }
    }

    private void RemoveVolatilityChart(VolatilityChartViewModel chart)
    {
        VolatilityLayout.Charts.Remove(chart.Config);
        if (VolatilityCells.FirstOrDefault(c => ReferenceEquals(c.Chart, chart)) is { } cell)
        {
            cell.Chart = null;
        }

        SaveVolatilityLayout();
    }

    // =====================================================================
    // Przeciąganie (wywoływane z widoku)
    // =====================================================================

    /// <summary>Nowy, pusty wykres na polu (zajęte pole – bez zmian).</summary>
    public void DropNewVolatilityChart(int cellIndex)
    {
        if (CellAt(cellIndex) is not { IsEmpty: true } cell)
        {
            return;
        }

        var config = new VolatilityChartConfig { Cell = cellIndex, Title = $"Wykres {cellIndex + 1}" };
        VolatilityLayout.Charts.Add(config);
        var chart = CreateVolatilityChart(config);
        cell.Chart = chart;
        SaveVolatilityLayout();
        RunSafely(chart.ReloadAsync(), "Analizy");
    }

    /// <summary>Seria na polu: puste pole – nowy wykres z tą serią, pole z wykresem – seria dodana do wykresu.</summary>
    public void DropVolatilitySeries(int cellIndex, string expression)
    {
        if (CellAt(cellIndex) is not { } cell)
        {
            return;
        }

        if (cell.Chart is null)
        {
            var config = new VolatilityChartConfig { Cell = cellIndex, Title = expression };
            VolatilityLayout.Charts.Add(config);
            cell.Chart = CreateVolatilityChart(config);
        }

        cell.Chart.AddSeries(expression); // zapis i wczytanie danych
    }

    /// <summary>Przeniesienie wykresu na inne pole (zajęte – wykresy zamieniają się miejscami).</summary>
    public void MoveVolatilityChart(int fromCell, int toCell)
    {
        if (fromCell == toCell || CellAt(fromCell) is not { Chart: { } chart } from || CellAt(toCell) is not { } to)
        {
            return;
        }

        var other = to.Chart;
        chart.Config.Cell = toCell;
        if (other is not null)
        {
            other.Config.Cell = fromCell;
        }

        from.Chart = other;
        to.Chart = chart;
        SaveVolatilityLayout();
    }

    private VolatilityCellViewModel? CellAt(int index) => index >= 0 && index < VolatilityCells.Count ? VolatilityCells[index] : null;
}
