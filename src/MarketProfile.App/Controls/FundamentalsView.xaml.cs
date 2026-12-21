using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>Zakładka „Fundamenty” – widok (logika w MainViewModel.Fundamentals*.cs).</summary>
public partial class FundamentalsView : UserControl
{
    private MainViewModel? _model;

    public FundamentalsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>Nagłówki kolumn wskaźników („Teraz” i daty kwartałów) – DataGrid nie wiąże nagłówków kolumn, więc z kodu.</summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelPropertyChanged;
        }

        _model = DataContext as MainViewModel;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelPropertyChanged;
            UpdateRatioHeaders();
        }
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.FundamentalsRatioHeaders))
        {
            UpdateRatioHeaders();
        }
    }

    private void UpdateRatioHeaders()
    {
        var headers = _model?.FundamentalsRatioHeaders ?? [];
        for (var i = 1; i < RatiosGrid.Columns.Count; i++)
        {
            var header = headers.ElementAtOrDefault(i - 1);
            RatiosGrid.Columns[i].Header = header;
            RatiosGrid.Columns[i].Visibility = header is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
