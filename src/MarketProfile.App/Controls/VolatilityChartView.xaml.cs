using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>
/// Wykres zakładki „Analizy” z paskiem i panelem punktu – w polu siatki (z uchwytem przenoszenia, ⛶ i ✕)
/// albo w oknie na cały ekran (<see cref="ShowGridButtons"/> = false).
/// </summary>
public partial class VolatilityChartView : UserControl
{
    /// <summary>Format danych przeciągania wykresu (numer pola) – obsługa upuszczenia w MainWindow.</summary>
    public const string ChartDragFormat = "MarketProfile.Volatility.Chart";

    /// <summary>Format danych przeciągania serii z listy po lewej (wyrażenie: indeks albo formuła).</summary>
    public const string SeriesDragFormat = "MarketProfile.Volatility.Series";

    public static readonly DependencyProperty ShowGridButtonsProperty = DependencyProperty.Register(
        nameof(ShowGridButtons), typeof(bool), typeof(VolatilityChartView), new PropertyMetadata(true));

    /// <summary>Uchwyt przenoszenia, „⛶” i „✕” (tylko w siatce).</summary>
    public bool ShowGridButtons
    {
        get => (bool)GetValue(ShowGridButtonsProperty);
        set => SetValue(ShowGridButtonsProperty, value);
    }

    private Point? _moveStart;

    public VolatilityChartView() => InitializeComponent();

    private VolatilityChartViewModel? ChartModel => DataContext as VolatilityChartViewModel;

    // =====================================================================
    // Okno „Dodaj wskaźnik” – stan otwarcia tylko w tym widoku (wykres bywa też w oknie na cały ekran)
    // =====================================================================

    private void OpenIndicatorPopup(string? expression)
    {
        if (ChartModel is not { } chart)
        {
            return;
        }

        chart.PrepareIndicatorPopup(expression);
        IndicatorPopup.IsOpen = true;
    }

    private void OnAddIndicatorClick(object sender, RoutedEventArgs e) => OpenIndicatorPopup(null);

    private void OnIndicatorPopupAddClick(object sender, RoutedEventArgs e)
    {
        if (ChartModel?.TryAddIndicatorFromPopup() == true)
        {
            IndicatorPopup.IsOpen = false;
        }
    }

    // =====================================================================
    // Seria z listy upuszczona na podwykres (albo na wiersz „Podwykres:”) – okno wskaźnika z wpisaną serią.
    // Poza podwykresem zdarzenie idzie dalej do pola siatki (seria na wykres główny).
    // =====================================================================

    private static string? DraggedSeries(DragEventArgs e) => e.Data.GetData(SeriesDragFormat) as string;

    private void OnChartDragOver(object sender, DragEventArgs e)
    {
        var over = ChartModel is { ShowSubChart: true } && DraggedSeries(e) is not null && Chart.IsInSubChart(e.GetPosition(Chart));
        Chart.SubDropHighlight = over;
        if (over)
        {
            AcceptSubDrop(e);
        }
    }

    private void OnChartDragLeave(object sender, DragEventArgs e) => Chart.SubDropHighlight = false;

    private void OnChartDrop(object sender, DragEventArgs e)
    {
        var over = Chart.SubDropHighlight;
        Chart.SubDropHighlight = false;
        if (over && DraggedSeries(e) is { } expression)
        {
            e.Handled = true;
            OpenIndicatorPopup(expression);
        }
    }

    private void OnSubBarDragOver(object sender, DragEventArgs e)
    {
        if (DraggedSeries(e) is not null)
        {
            AcceptSubDrop(e);
        }
    }

    private void OnSubBarDrop(object sender, DragEventArgs e)
    {
        if (DraggedSeries(e) is { } expression)
        {
            e.Handled = true;
            OpenIndicatorPopup(expression);
        }
    }

    /// <summary>Upuszczenie przyjmuje podwykres: kopiowanie, bez podświetlenia pola siatki pod spodem.</summary>
    private void AcceptSubDrop(DragEventArgs e)
    {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        for (DependencyObject? current = this; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: VolatilityCellViewModel cell })
            {
                cell.IsDropTarget = false;
                break;
            }
        }
    }

    private void OnMarkerAddRequested(object? sender, MarkerAddEventArgs e) => ChartModel?.AddMarker(e.Expression, e.Time, e.Interval);

    private void OnMarkerSelected(object? sender, MarkerSelectEventArgs e) => ChartModel?.SelectMarker(e.Id);

    private void OnTimeLineAddRequested(object? sender, TimeLineAddEventArgs e) => ChartModel?.AddTimeLine(e.Time, e.Interval);

    private void OnPriceLineAddRequested(object? sender, PriceLineAddEventArgs e) => ChartModel?.AddPriceLine(e.Sub, e.Value);

    private void OnLineSelected(object? sender, ChartItemEventArgs e) => ChartModel?.SelectLine(e.Kind, e.Id);

    private void OnLineChanged(object? sender, LineChangeEventArgs e) => ChartModel?.ChangeLine(e.Kind, e.Id, e.Time, e.Value, e.Copy);

    private void OnDeleteRequested(object? sender, ChartItemEventArgs e)
    {
        if (e.Id is { } id)
        {
            ChartModel?.Delete(e.Kind, id);
        }
    }

    /// <summary>Enter w polu poziomów – zastosuj (aktualizacja źródła wiązania).</summary>
    private void OnLevelsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }

    private void OnFullScreenClick(object sender, RoutedEventArgs e)
    {
        if (ChartModel is { } chart)
        {
            VolatilityChartWindow.Show(chart, Window.GetWindow(this));
        }
    }

    /// <summary>Kolor z palety: dla serii (chip) albo dla wybranego punktu – element z DataContext palety.</summary>
    private void OnPaletteColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: string color } button)
        {
            return;
        }

        // DataContext elementu nad paletą (ItemsControl): seria w chipie albo punkt w panelu punktu.
        DependencyObject? current = button;
        ItemsControl? palette = null;
        while (current is not null)
        {
            if (current is ItemsControl items && items.ItemsSource == VolatilitySeriesItem.Palette)
            {
                palette = items;
            }

            if (current is Popup popup)
            {
                popup.IsOpen = false;
                break;
            }

            current = (current is Visual ? VisualTreeHelper.GetParent(current) : null) ?? LogicalTreeHelper.GetParent(current);
        }

        switch (palette?.DataContext)
        {
            case VolatilitySeriesItem series:
                series.Color = color;
                break;
            case VolatilityMarkerItem marker:
                marker.SetColorCommand.Execute(color);
                break;
            case VolatilityIndicatorItem indicator:
                indicator.SetColorCommand.Execute(color);
                break;
            case VolatilityLineItem line:
                line.SetColorCommand.Execute(color);
                break;
        }
    }

    /// <summary>Esc w notatce – koniec edycji (fokus na wykres), bez zamykania okna.</summary>
    private void OnNoteKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void OnMoveHandleDown(object sender, MouseButtonEventArgs e) => _moveStart = e.GetPosition(this);

    private void OnMoveHandleMove(object sender, MouseEventArgs e)
    {
        if (_moveStart is not { } start || e.LeftButton != MouseButtonState.Pressed || ChartModel is not { } chart)
        {
            _moveStart = null;
            return;
        }

        var offset = e.GetPosition(this) - start;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _moveStart = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(ChartDragFormat, chart.Config.Cell), DragDropEffects.Move);
    }
}
