using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App;

/// <summary>
/// Zakładka „Zmienność” – przeciąganie: „Nowy wykres” i serie z panelu na pola siatki, wykres (uchwyt ⠿) na inne pole.
/// Logika upuszczenia jest w <see cref="MainViewModel"/> (DropNewVolatilityChart, DropVolatilitySeries, MoveVolatilityChart).
/// </summary>
public partial class MainWindow
{
    private const string VolNewChartFormat = "MarketProfile.Volatility.NewChart";
    private const string VolSeriesFormat = "MarketProfile.Volatility.Series";
    private const string VolChartFormat = Controls.VolatilityChartView.ChartDragFormat;

    private Point? _volDragStart;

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
