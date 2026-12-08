using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App;

/// <summary>
/// Zakładka „Analizy” – przeciąganie: „Nowy wykres” i serie z panelu na pola siatki, wykres (uchwyt ⠿) na inne pole.
/// Logika upuszczenia jest w <see cref="MainViewModel"/> (DropNewVolatilityChart, DropVolatilitySeries, MoveVolatilityChart).
/// </summary>
public partial class MainWindow
{
    private const string VolNewChartFormat = "MarketProfile.Volatility.NewChart";
    private const string VolSeriesFormat = Controls.VolatilityChartView.SeriesDragFormat;
    private const string VolChartFormat = Controls.VolatilityChartView.ChartDragFormat;

    private Point? _volDragStart;
    private bool _volGridRebuildPending;

    private const double VolSplitterSize = 6;

    // =====================================================================
    // Siatka pól z uchwytami (GridSplitter) – wielkości wierszy i kolumn zapisywane z układem
    // =====================================================================

    private void InitializeVolatilityGrid()
    {
        _viewModel.VolatilityCells.CollectionChanged += (_, _) => ScheduleVolGridRebuild();
        RebuildVolGrid();
    }

    /// <summary>Przebudowa raz po serii zmian kolekcji pól (Clear + Add…).</summary>
    private void ScheduleVolGridRebuild()
    {
        if (_volGridRebuildPending)
        {
            return;
        }

        _volGridRebuildPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _volGridRebuildPending = false;
            RebuildVolGrid();
        });
    }

    /// <summary>
    /// Wiersze i kolumny pól (wagi „gwiazdkowe” z układu) przeplatane pasami 6 px z uchwytami: poziomy – przez całą
    /// szerokość, pionowy – przez całą wysokość. Pole = ContentControl z szablonem VolCellTemplate.
    /// </summary>
    private void RebuildVolGrid()
    {
        var rows = _viewModel.VolatilityRowSizes;
        var columns = _viewModel.VolatilityColumnSizes;
        var cells = _viewModel.VolatilityCells;
        var template = (DataTemplate)VolGrid.FindResource("VolCellTemplate");

        VolGrid.Children.Clear();
        VolGrid.RowDefinitions.Clear();
        VolGrid.ColumnDefinitions.Clear();
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                VolGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(VolSplitterSize) });
            }

            VolGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rows[r], GridUnitType.Star), MinHeight = 80 });
        }

        for (var c = 0; c < columns.Count; c++)
        {
            if (c > 0)
            {
                VolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VolSplitterSize) });
            }

            VolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columns[c], GridUnitType.Star), MinWidth = 120 });
        }

        for (var i = 0; i < cells.Count && i < rows.Count * columns.Count; i++)
        {
            var presenter = new ContentControl { Content = cells[i], ContentTemplate = template, Focusable = false };
            Grid.SetRow(presenter, i / columns.Count * 2);
            Grid.SetColumn(presenter, i % columns.Count * 2);
            VolGrid.Children.Add(presenter);
        }

        for (var r = 1; r < rows.Count; r++)
        {
            var splitter = CreateVolSplitter(horizontal: true);
            Grid.SetRow(splitter, r * 2 - 1);
            Grid.SetColumnSpan(splitter, Math.Max(1, VolGrid.ColumnDefinitions.Count));
            VolGrid.Children.Add(splitter);
        }

        for (var c = 1; c < columns.Count; c++)
        {
            var splitter = CreateVolSplitter(horizontal: false);
            Grid.SetColumn(splitter, c * 2 - 1);
            Grid.SetRowSpan(splitter, Math.Max(1, VolGrid.RowDefinitions.Count));
            VolGrid.Children.Add(splitter);
        }
    }

    private GridSplitter CreateVolSplitter(bool horizontal)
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
        splitter.DragCompleted += (_, _) => SaveVolGridSizes();
        splitter.MouseDoubleClick += (_, e) =>
        {
            var definitions = horizontal
                ? VolGrid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(d => (DefinitionBase)d)
                : VolGrid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(d => (DefinitionBase)d);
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
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SaveVolGridSizes);
        };
        return splitter;
    }

    /// <summary>Wagi = bieżące wysokości wierszy i szerokości kolumn pól (bez pasów uchwytów).</summary>
    private void SaveVolGridSizes()
    {
        double[] rows = [.. VolGrid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(d => Math.Max(1, d.ActualHeight))];
        double[] columns = [.. VolGrid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(d => Math.Max(1, d.ActualWidth))];
        if (rows.Length > 0 && columns.Length > 0)
        {
            _viewModel.SetVolatilityGridSizes(rows, columns);
        }
    }

    private void OnVolDragSourceDown(object sender, MouseButtonEventArgs e) => _volDragStart = e.GetPosition(this);

    private void OnVolNewChartDragMove(object sender, MouseEventArgs e) =>
        StartVolDrag(sender, e, () => new DataObject(VolNewChartFormat, true));

    private void OnVolSeriesDragMove(object sender, MouseEventArgs e) =>
        StartVolDrag(sender, e, () => (sender as FrameworkElement)?.Tag is string expression ? new DataObject(VolSeriesFormat, expression) : null);

    /// <summary>Przeciąganie rusza po przesunięciu myszy o próg systemowy z wciśniętym lewym przyciskiem.</summary>
    private void StartVolDrag(object sender, MouseEventArgs e, Func<DataObject?> data)
    {
        if (_volDragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            _volDragStart = null;
            return;
        }

        var offset = e.GetPosition(this) - start;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _volDragStart = null;
        if (data() is { } payload && sender is DependencyObject source)
        {
            DragDrop.DoDragDrop(source, payload, DragDropEffects.Copy | DragDropEffects.Move);
        }

        ClearVolDropTargets();
    }

    private static VolatilityCellViewModel? VolCell(object sender) => (sender as FrameworkElement)?.DataContext as VolatilityCellViewModel;

    /// <summary>Czy upuszczenie na pole ma sens: nowy wykres – tylko na puste pole; seria i przeniesienie wykresu – na każde.</summary>
    private static DragDropEffects VolDropEffect(VolatilityCellViewModel cell, IDataObject data) =>
        data.GetDataPresent(VolNewChartFormat) ? (cell.IsEmpty ? DragDropEffects.Copy : DragDropEffects.None)
        : data.GetDataPresent(VolSeriesFormat) ? DragDropEffects.Copy
        : data.GetDataPresent(VolChartFormat) && data.GetData(VolChartFormat) is int from && from != cell.Index ? DragDropEffects.Move
        : DragDropEffects.None;

    private void OnVolCellDragOver(object sender, DragEventArgs e)
    {
        if (VolCell(sender) is not { } cell)
        {
            return;
        }

        e.Effects = VolDropEffect(cell, e.Data);
        cell.IsDropTarget = e.Effects != DragDropEffects.None;
        e.Handled = true;
    }

    private void OnVolCellDragLeave(object sender, DragEventArgs e)
    {
        if (VolCell(sender) is { } cell)
        {
            cell.IsDropTarget = false;
        }
    }

    private void OnVolCellDrop(object sender, DragEventArgs e)
    {
        ClearVolDropTargets();
        if (VolCell(sender) is not { } cell || VolDropEffect(cell, e.Data) == DragDropEffects.None)
        {
            return;
        }

        e.Handled = true;
        if (e.Data.GetDataPresent(VolNewChartFormat))
        {
            _viewModel.DropNewVolatilityChart(cell.Index);
        }
        else if (e.Data.GetData(VolSeriesFormat) is string expression)
        {
            _viewModel.DropVolatilitySeries(cell.Index, expression);
        }
        else if (e.Data.GetData(VolChartFormat) is int from)
        {
            _viewModel.MoveVolatilityChart(from, cell.Index);
        }
    }

    private void ClearVolDropTargets()
    {
        foreach (var cell in _viewModel.VolatilityCells)
        {
            cell.IsDropTarget = false;
        }
    }
}
