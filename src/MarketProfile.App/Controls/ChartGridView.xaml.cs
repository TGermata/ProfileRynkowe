using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>
/// Siatka wykresów z panelem serii (DataContext = <see cref="ChartGridViewModel"/>) – przeciąganie: „Nowy wykres” i serie
/// z panelu na pola siatki, wykres (uchwyt ⠿) na inne pole. Logika upuszczenia jest w modelu (DropNewChart, DropSeries, MoveChart).
/// </summary>
public partial class ChartGridView : UserControl
{
    private const string NewChartFormat = "MarketProfile.Volatility.NewChart";
    private const string SeriesFormat = VolatilityChartView.SeriesDragFormat;
    private const string ChartFormat = VolatilityChartView.ChartDragFormat;
    private const double SplitterSize = 6;

    private Point? _dragStart;
    private bool _rebuildPending;
    private ChartGridViewModel? _model;

    public ChartGridView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ChartGridViewModel);
    }

    private void Attach(ChartGridViewModel? model)
    {
        if (_model is not null)
        {
            _model.Cells.CollectionChanged -= OnCellsChanged;
        }

        _model = model;
        if (_model is not null)
        {
            _model.Cells.CollectionChanged += OnCellsChanged;
        }

        RebuildGrid();
    }

    private void OnCellsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleRebuild();

    // =====================================================================
    // Siatka pól z uchwytami (GridSplitter) – wielkości wierszy i kolumn zapisywane z układem
    // =====================================================================

    /// <summary>Przebudowa raz po serii zmian kolekcji pól (Clear + Add…).</summary>
    private void ScheduleRebuild()
    {
        if (_rebuildPending)
        {
            return;
        }

        _rebuildPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _rebuildPending = false;
            RebuildGrid();
        });
    }

    /// <summary>
    /// Wiersze i kolumny pól (wagi „gwiazdkowe” z układu) przeplatane pasami 6 px z uchwytami: poziomy – przez całą
    /// szerokość, pionowy – przez całą wysokość. Pole = ContentControl z szablonem CellTemplate.
    /// </summary>
    private void RebuildGrid()
    {
        CellGrid.Children.Clear();
        CellGrid.RowDefinitions.Clear();
        CellGrid.ColumnDefinitions.Clear();
        if (_model is not { } model)
        {
            return;
        }

        var rows = model.RowSizes;
        var columns = model.ColumnSizes;
        var cells = model.Cells;
        var template = (DataTemplate)CellGrid.FindResource("CellTemplate");
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                CellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(SplitterSize) });
            }

            CellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rows[r], GridUnitType.Star), MinHeight = 80 });
        }

        for (var c = 0; c < columns.Count; c++)
        {
            if (c > 0)
            {
                CellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SplitterSize) });
            }

            CellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columns[c], GridUnitType.Star), MinWidth = 120 });
        }

        for (var i = 0; i < cells.Count && i < rows.Count * columns.Count; i++)
        {
            var presenter = new ContentControl { Content = cells[i], ContentTemplate = template, Focusable = false };
            Grid.SetRow(presenter, i / columns.Count * 2);
            Grid.SetColumn(presenter, i % columns.Count * 2);
            CellGrid.Children.Add(presenter);
        }

        for (var r = 1; r < rows.Count; r++)
        {
            var splitter = CreateSplitter(horizontal: true);
            Grid.SetRow(splitter, r * 2 - 1);
            Grid.SetColumnSpan(splitter, Math.Max(1, CellGrid.ColumnDefinitions.Count));
            CellGrid.Children.Add(splitter);
        }

        for (var c = 1; c < columns.Count; c++)
        {
            var splitter = CreateSplitter(horizontal: false);
            Grid.SetColumn(splitter, c * 2 - 1);
            Grid.SetRowSpan(splitter, Math.Max(1, CellGrid.RowDefinitions.Count));
            CellGrid.Children.Add(splitter);
        }
    }

    private GridSplitter CreateSplitter(bool horizontal)
    {
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = horizontal ? GridResizeDirection.Rows : GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29)),
            Cursor = horizontal ? Cursors.SizeNS : Cursors.SizeWE,
            ShowsPreview = false,
            Focusable = false,
            ToolTip = "Przeciągnij – zmień wielkość pól; 2× klik – pola równe",
        };
        splitter.MouseEnter += (_, _) => splitter.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x4F, 0x6B));
        splitter.MouseLeave += (_, _) => splitter.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29));
        splitter.DragCompleted += (_, _) => SaveGridSizes();
        splitter.MouseDoubleClick += (_, e) =>
        {
            var definitions = horizontal
                ? CellGrid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(d => (DefinitionBase)d)
                : CellGrid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(d => (DefinitionBase)d);
            foreach (var definition in definitions)
            {
                if (definition is RowDefinition row)
                {
                    row.Height = new GridLength(1, GridUnitType.Star);
                }
                else if (definition is ColumnDefinition column)
                {
                    column.Width = new GridLength(1, GridUnitType.Star);
                }
            }

            e.Handled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SaveGridSizes);
        };
        return splitter;
    }

    /// <summary>Wagi = bieżące wysokości wierszy i szerokości kolumn pól (bez pasów uchwytów).</summary>
    private void SaveGridSizes()
    {
        double[] rows = [.. CellGrid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(d => Math.Max(1, d.ActualHeight))];
        double[] columns = [.. CellGrid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(d => Math.Max(1, d.ActualWidth))];
        if (rows.Length > 0 && columns.Length > 0)
        {
            _model?.SetGridSizes(rows, columns);
        }
    }

    // =====================================================================
    // Przeciąganie
    // =====================================================================

    private void OnVolDragSourceDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void OnVolNewChartDragMove(object sender, MouseEventArgs e) =>
        StartDrag(sender, e, () => new DataObject(NewChartFormat, true));

    private void OnVolSeriesDragMove(object sender, MouseEventArgs e) =>
        StartDrag(sender, e, () => (sender as FrameworkElement)?.DataContext is VolatilitySeriesOption option && _model is { } model
            ? new DataObject(SeriesFormat, model.DragExpression(option))
            : null);

    /// <summary>Przeciąganie rusza po przesunięciu myszy o próg systemowy z wciśniętym lewym przyciskiem.</summary>
    private void StartDrag(object sender, MouseEventArgs e, Func<DataObject?> data)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStart = null;
            return;
        }

        var offset = e.GetPosition(this) - start;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStart = null;
        if (data() is { } payload && sender is DependencyObject source)
        {
            DragDrop.DoDragDrop(source, payload, DragDropEffects.Copy | DragDropEffects.Move);
        }

        ClearDropTargets();
    }

    private static VolatilityCellViewModel? Cell(object sender) => (sender as FrameworkElement)?.DataContext as VolatilityCellViewModel;

    /// <summary>Pole wykresu przeciąganego uchwytem ⠿ – tylko wykres z tej siatki (null – z innej siatki albo brak).</summary>
    private int? DraggedChartCell(IDataObject data) =>
        data.GetData(ChartFormat) is VolatilityChartViewModel chart && _model?.Cells.FirstOrDefault(c => ReferenceEquals(c.Chart, chart)) is { } cell
            ? cell.Index
            : null;

    /// <summary>Seria przeciągana z panelu – tylko z symbolami tej siatki (np. nie indeks z „Analiz” na wykres „Fundamentów”).</summary>
    private string? DraggedSeries(IDataObject data) =>
        data.GetData(SeriesFormat) is string expression && _model?.Source.Parse(expression, out _) is not null ? expression : null;

    /// <summary>Czy upuszczenie na pole ma sens: nowy wykres – tylko na puste pole; seria i przeniesienie wykresu – na każde.</summary>
    private DragDropEffects DropEffect(VolatilityCellViewModel cell, IDataObject data) =>
        data.GetDataPresent(NewChartFormat) ? (cell.IsEmpty ? DragDropEffects.Copy : DragDropEffects.None)
        : DraggedSeries(data) is not null ? DragDropEffects.Copy
        : DraggedChartCell(data) is { } from && from != cell.Index ? DragDropEffects.Move
        : DragDropEffects.None;

    private void OnVolCellDragOver(object sender, DragEventArgs e)
    {
        if (Cell(sender) is not { } cell)
        {
            return;
        }

        e.Effects = DropEffect(cell, e.Data);
        cell.IsDropTarget = e.Effects != DragDropEffects.None;
        e.Handled = true;
    }

    private void OnVolCellDragLeave(object sender, DragEventArgs e)
    {
        if (Cell(sender) is { } cell)
        {
            cell.IsDropTarget = false;
        }
    }

    private void OnVolCellDrop(object sender, DragEventArgs e)
    {
        ClearDropTargets();
        if (_model is not { } model || Cell(sender) is not { } cell || DropEffect(cell, e.Data) == DragDropEffects.None)
        {
            return;
        }

        e.Handled = true;
        if (e.Data.GetDataPresent(NewChartFormat))
        {
            model.DropNewChart(cell.Index);
        }
        else if (DraggedSeries(e.Data) is { } expression)
        {
            model.DropSeries(cell.Index, expression);
        }
        else if (DraggedChartCell(e.Data) is { } from)
        {
            model.MoveChart(from, cell.Index);
        }
    }

    private void ClearDropTargets()
    {
        foreach (var cell in _model?.Cells ?? [])
        {
            cell.IsDropTarget = false;
        }
    }
}
