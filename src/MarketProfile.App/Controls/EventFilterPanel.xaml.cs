using System.Windows;
using System.Windows.Controls;

namespace MarketProfile.App.Controls;

/// <summary>Zawartość filtra wydarzeń wykresu (waga, rodzaj, źródło) – DataContext: ChartEventFilterViewModel.</summary>
public partial class EventFilterPanel : UserControl
{
    public static readonly DependencyProperty ShowTitleProperty = DependencyProperty.Register(
        nameof(ShowTitle), typeof(bool), typeof(EventFilterPanel), new PropertyMetadata(true));

    /// <summary>Nagłówek „Wydarzenia – wykres …” (w panelu „Wyświetlanie” niepotrzebny).</summary>
    public bool ShowTitle
    {
        get => (bool)GetValue(ShowTitleProperty);
        set => SetValue(ShowTitleProperty, value);
    }

    public EventFilterPanel() => InitializeComponent();
}
