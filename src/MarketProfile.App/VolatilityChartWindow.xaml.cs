using System.Windows;
using System.Windows.Input;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App;

/// <summary>
/// Wykres zakładki „Zmienność” w osobnym oknie na cały ekran (na monitorze okna głównego) – ten sam model widoku co
/// w siatce, więc zmiany (zakres, %, kropki, notatki) widać w obu miejscach. Esc albo „Zamknij” zamyka okno;
/// usunięcie wykresu z siatki też je zamyka.
/// </summary>
public partial class VolatilityChartWindow : Window
{
    private static readonly Dictionary<VolatilityChartViewModel, VolatilityChartWindow> Open = [];

    private readonly VolatilityChartViewModel _chart;

    private VolatilityChartWindow(VolatilityChartViewModel chart)
    {
        InitializeComponent();
        _chart = chart;
        DataContext = chart;
        chart.Removed += OnChartRemoved;
        Closed += (_, _) =>
        {
            chart.Removed -= OnChartRemoved;
            Open.Remove(chart);
        };
    }

    /// <summary>Otwiera wykres na cały ekran (już otwarty – przywołuje jego okno).</summary>
    public static void Show(VolatilityChartViewModel chart, Window? owner)
    {
        if (Open.TryGetValue(chart, out var existing))
        {
            existing.Activate();
            return;
        }

        var window = new VolatilityChartWindow(chart);
        if (owner is not null)
        {
            // Maksymalizacja na monitorze, na którym jest okno główne.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = owner.Left + 40;
            window.Top = owner.Top + 40;
            window.Width = 800;
            window.Height = 600;
        }

        Open[chart] = window;
        window.Show();
        window.WindowState = WindowState.Maximized;
    }

    private void OnChartRemoved(object? sender, EventArgs e) => Close();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
