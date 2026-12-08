using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>
/// Wykres zakładki „Zmienność” z paskiem i panelem punktu – w polu siatki (z uchwytem przenoszenia, ⛶ i ✕)
/// albo w oknie na cały ekran (<see cref="ShowGridButtons"/> = false).
/// </summary>
public partial class VolatilityChartView : UserControl
{
    /// <summary>Format danych przeciągania wykresu (numer pola) – obsługa upuszczenia w MainWindow.</summary>
    public const string ChartDragFormat = "MarketProfile.Volatility.Chart";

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

    private VolatilityChartViewModel? Chart => DataContext as VolatilityChartViewModel;

    private void OnMarkerAddRequested(object? sender, MarkerAddEventArgs e) => Chart?.AddMarker(e.Expression, e.Time, e.Interval);

    private void OnMarkerSelected(object? sender, MarkerSelectEventArgs e) => Chart?.SelectMarker(e.Id);

    private void OnFullScreenClick(object sender, RoutedEventArgs e)
    {
        if (Chart is { } chart)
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
        if (_moveStart is not { } start || e.LeftButton != MouseButtonState.Pressed || Chart is not { } chart)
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
