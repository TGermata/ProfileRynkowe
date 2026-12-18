using System.Collections.ObjectModel;
using System.Windows.Input;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;

namespace MarketProfile.App.ViewModels;

/// <summary>Seria na liście panelu siatki: symbol ze źródła albo formuła użytkownika; <see cref="Details"/> – podpowiedź.</summary>
public sealed record VolatilitySeriesOption(string Expression, string Description, bool IsFormula, string? Details = null)
{
    public string ToolTipText => (Details is { Length: > 0 } ? Details + "\n\n" : string.Empty) +
        "Przeciągnij na pole: puste – nowy wykres z tą serią, z wykresem – dodaje serię do wykresu.";
}

/// <summary>
/// Siatka wykresów (domyślnie 2×2) z panelem serii i formuł – wspólna dla zakładek „Analizy” (indeksy) i „Fundamenty”
/// (wskaźniki spółek). Wykresy, serie i formuły przeciąga się z panelu na pola (<see cref="Controls.ChartGridView"/>);
/// dane – z <see cref="ISeriesSource"/>, układ – w pliku <see cref="VolatilityLayoutStore"/>.
/// </summary>
public sealed class ChartGridViewModel : ObservableObject
{
    private readonly string _layoutFile;
    private readonly Action<Task, string> _runSafely;
    private readonly string _logContext;
    private readonly Func<string, string, string>? _qualify;
    private readonly VolatilityLayout _layout;
    private string _newFormulaText = string.Empty;
    private string _newFormulaError = string.Empty;
    private string _selectedPrefix = string.Empty;

    /// <param name="source">Źródło serii wykresów.</param>
    /// <param name="layoutFile">Plik układu (<see cref="VolatilityLayoutStore.AnalysisFile"/> albo <see cref="VolatilityLayoutStore.FundamentalsFile"/>).</param>
    /// <param name="options">Stała lista serii panelu (formuły użytkownika dochodzą z układu).</param>
    /// <param name="formulaHint">Podpowiedź pola „Nowa formuła”.</param>
    /// <param name="runSafely">Uruchomienie zadania z zapisem błędu do dziennika.</param>
    /// <param name="logContext">Nazwa w dzienniku (np. „Analizy”).</param>
    /// <param name="qualify">Przedrostek serii (np. ticker): (przedrostek, symbol) → wyrażenie; null – bez wyboru przedrostka.</param>
    public ChartGridViewModel(ISeriesSource source, string layoutFile, IEnumerable<VolatilitySeriesOption> options, string formulaHint,
        Action<Task, string> runSafely, string logContext, Func<string, string, string>? qualify = null)
    {
        Source = source;
        _layoutFile = layoutFile;
        _runSafely = runSafely;
        _logContext = logContext;
        _qualify = qualify;
        FormulaHint = formulaHint;
        _layout = VolatilityLayoutStore.Load(layoutFile);
        foreach (var option in options)
        {
            SeriesOptions.Add(option);
        }

        foreach (var formula in _layout.Formulas)
        {
            SeriesOptions.Add(new VolatilitySeriesOption(formula, "Formuła", true));
        }

        AddFormulaCommand = new RelayCommand(AddFormula);
        RemoveFormulaCommand = new RelayCommand(p =>
        {
            if (p is VolatilitySeriesOption { IsFormula: true } option)
            {
                _layout.Formulas.RemoveAll(f => f == option.Expression);
                SeriesOptions.Remove(option);
                Save();
            }
        });
        RebuildCells();
    }

    public ISeriesSource Source { get; }

    /// <summary>Pola siatki (wierszami).</summary>
    public ObservableCollection<VolatilityCellViewModel> Cells { get; } = [];

    /// <summary>Serie i formuły do przeciągania na wykresy.</summary>
    public ObservableCollection<VolatilitySeriesOption> SeriesOptions { get; } = [];

    /// <summary>Dostępne układy siatki (wiersze × kolumny).</summary>
    public IReadOnlyList<string> GridOptions { get; } = ["1×1", "1×2", "2×1", "2×2", "2×3", "3×2", "3×3", "4×4"];

    public string FormulaHint { get; }

    public int Rows => _layout.Rows;

    public int Columns => _layout.Columns;

    /// <summary>Wagi wysokości wierszy siatki (długość = liczba wierszy; równe, gdy nie zapisano).</summary>
    public IReadOnlyList<double> RowSizes => GridWeights(_layout.RowSizes, _layout.Rows);

    /// <summary>Wagi szerokości kolumn siatki.</summary>
    public IReadOnlyList<double> ColumnSizes => GridWeights(_layout.ColumnSizes, _layout.Columns);

    private static double[] GridWeights(List<double> saved, int count) =>
        saved.Count == count && saved.All(w => double.IsFinite(w) && w > 0) ? [.. saved] : [.. Enumerable.Repeat(1.0, count)];

    /// <summary>Wielkości pól po przeciągnięciu uchwytu (wagi proporcjonalne) – zapis z układem.</summary>
    public void SetGridSizes(IReadOnlyList<double> rows, IReadOnlyList<double> columns)
    {
        _layout.RowSizes = [.. rows.Select(r => Math.Round(r, 1))];
        _layout.ColumnSizes = [.. columns.Select(c => Math.Round(c, 1))];
        Save();
    }

    /// <summary>Wybrany układ siatki, np. „2×2”.</summary>
    public string Grid
    {
        get => $"{_layout.Rows}×{_layout.Columns}";
        set
        {
            var parts = value?.Split('×');
            if (parts is not { Length: 2 } || !int.TryParse(parts[0], out var rows) || !int.TryParse(parts[1], out var columns) ||
                (rows == _layout.Rows && columns == _layout.Columns))
            {
                return;
            }

            _layout.Rows = rows;
            _layout.Columns = columns;
            _layout.RowSizes.Clear();      // nowy układ – pola równe
            _layout.ColumnSizes.Clear();
            Save();
            RebuildCells();
        }
    }

    /// <summary>Informacja o wykresach w polach poza bieżącą siatką (zostają zapisane i wracają po jej powiększeniu).</summary>
    public string HiddenInfo
    {
        get
        {
            var hidden = _layout.Charts.Count(c => c.Cell >= _layout.Rows * _layout.Columns);
            return hidden > 0 ? $"Ukryte wykresy poza siatką: {hidden} – powiększ siatkę, żeby je zobaczyć" : string.Empty;
        }
    }

    // =====================================================================
    // Przedrostek serii (np. spółka) – lista pusta: wybór ukryty
    // =====================================================================

    /// <summary>Przedrostki do wyboru (pierwszy – pusty: bez przedrostka).</summary>
    public ObservableCollection<string> PrefixOptions { get; } = [];

    public bool HasPrefixes => _qualify is not null;

    /// <summary>Wybrany przedrostek przeciąganych serii (pusty albo pierwsza pozycja listy – bez przedrostka).</summary>
    public string SelectedPrefix
    {
        get => _selectedPrefix;
        set => SetProperty(ref _selectedPrefix, value ?? string.Empty);
    }

    /// <summary>Lista przedrostków od nowa (pierwsza pozycja – opis „bez przedrostka”); wybór zostaje, jeśli jest na liście.</summary>
    public void SetPrefixes(string none, IEnumerable<string> prefixes)
    {
        var selected = _selectedPrefix;
        PrefixOptions.Clear();
        PrefixOptions.Add(none);
        foreach (var prefix in prefixes)
        {
            PrefixOptions.Add(prefix);
        }

        SelectedPrefix = PrefixOptions.Skip(1).Contains(selected) ? selected : none;
    }

    /// <summary>Wyrażenie przeciąganej serii: symbol z wybranym przedrostkiem (formuły – bez zmian).</summary>
    public string DragExpression(VolatilitySeriesOption option) =>
        _qualify is { } qualify && !option.IsFormula && PrefixOptions.IndexOf(_selectedPrefix) > 0
            ? qualify(_selectedPrefix, option.Expression)
            : option.Expression;

    // =====================================================================
    // Formuły
    // =====================================================================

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

    public ICommand AddFormulaCommand { get; }

    public ICommand RemoveFormulaCommand { get; }

    private void AddFormula()
    {
        var formula = Source.Parse(NewFormulaText, out var error);
        if (formula is null)
        {
            NewFormulaError = error ?? "Niepoprawna formuła";
            return;
        }

        if (SeriesOptions.Any(o => string.Equals(o.Expression, formula.Text, StringComparison.OrdinalIgnoreCase)))
        {
            NewFormulaError = "Ta seria jest już na liście";
            return;
        }

        _layout.Formulas.Add(formula.Text);
        SeriesOptions.Add(new VolatilitySeriesOption(formula.Text, "Formuła", true));
        Save();
        NewFormulaText = string.Empty;
    }

    // =====================================================================
    // Wykresy
    // =====================================================================

    /// <summary>Wszystkie wykresy od nowa z danych źródła (pamięć podręczną źródła czyści wywołujący).</summary>
    public void ReloadAll()
    {
        foreach (var cell in Cells)
        {
            if (cell.Chart is { } chart)
            {
                _runSafely(chart.ReloadAsync(), _logContext);
            }
        }
    }

    private VolatilityChartViewModel CreateChart(VolatilityChartConfig config) => new(config, Source, Save, RemoveChart);

    private VolatilityChartConfig NewConfig(int cell, string title) => new() { Cell = cell, Title = title, Range = Source.DefaultRange };

    /// <summary>Pola siatki od nowa (po zmianie układu albo przeniesieniu wykresu); wykresy poza siatką zostają w układzie.</summary>
    private void RebuildCells()
    {
        var count = _layout.Rows * _layout.Columns;
        var existing = Cells.Where(c => c.Chart is not null).ToDictionary(c => c.Chart!.Config, c => c.Chart!);
        Cells.Clear();
        for (var i = 0; i < count; i++)
        {
            var cell = new VolatilityCellViewModel(i);
            if (_layout.Charts.FirstOrDefault(c => c.Cell == i) is { } config)
            {
                if (!existing.TryGetValue(config, out var chart))
                {
                    chart = CreateChart(config);
                    _runSafely(chart.ReloadAsync(), _logContext);
                }

                cell.Chart = chart;
            }

            Cells.Add(cell);
        }

        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(Grid));
        OnPropertyChanged(nameof(HiddenInfo));
    }

    private void Save() => VolatilityLayoutStore.Save(_layout, _layoutFile);

    private void RemoveChart(VolatilityChartViewModel chart)
    {
        _layout.Charts.Remove(chart.Config);
        if (Cells.FirstOrDefault(c => ReferenceEquals(c.Chart, chart)) is { } cell)
        {
            cell.Chart = null;
        }

        Save();
    }

    /// <summary>Nowy, pusty wykres na polu (zajęte pole – bez zmian).</summary>
    public void DropNewChart(int cellIndex)
    {
        if (CellAt(cellIndex) is not { IsEmpty: true } cell)
        {
            return;
        }

        var config = NewConfig(cellIndex, $"Wykres {cellIndex + 1}");
        _layout.Charts.Add(config);
        var chart = CreateChart(config);
        cell.Chart = chart;
        Save();
        _runSafely(chart.ReloadAsync(), _logContext);
    }

    /// <summary>Seria na polu: puste pole – nowy wykres z tą serią, pole z wykresem – seria dodana do wykresu.</summary>
    public void DropSeries(int cellIndex, string expression)
    {
        if (CellAt(cellIndex) is not { } cell)
        {
            return;
        }

        if (cell.Chart is null)
        {
            var config = NewConfig(cellIndex, expression);
            _layout.Charts.Add(config);
            cell.Chart = CreateChart(config);
        }

        cell.Chart.AddSeries(expression); // zapis i wczytanie danych
    }

    /// <summary>Przeniesienie wykresu na inne pole (zajęte – wykresy zamieniają się miejscami).</summary>
    public void MoveChart(int fromCell, int toCell)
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
        Save();
    }

    private VolatilityCellViewModel? CellAt(int index) => index >= 0 && index < Cells.Count ? Cells[index] : null;
}
