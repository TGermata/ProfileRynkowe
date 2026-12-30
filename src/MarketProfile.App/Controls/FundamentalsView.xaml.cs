using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>Wyjście z zakładki – pusta wyszukiwarka się zamyka (po powrocie nie zasłania tabeli).</summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && _model is { FundamentalsSearchText.Length: 0 })
        {
            _model.IsFundamentalsSearchOpen = false;
        }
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
            ApplyIndustrySplit(_model.FundamentalsIndustrySplit);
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

    /// <summary>
    /// Kliknięcie w pole otwiera wyniki (nie samo uzyskanie fokusu – po wejściu na zakładkę WPF ustawia fokus na tym polu,
    /// a wyszukiwarka ma się otwierać tylko na działanie użytkownika; wpisanie tekstu też ją otwiera).
    /// </summary>
    private void OnSearchBoxClicked(object sender, MouseButtonEventArgs e)
    {
        if (_model is not null)
        {
            _model.IsFundamentalsSearchOpen = true;
        }
    }

    /// <summary>Esc – zamknij wyniki; ↓ – przejdź do wyników (Enter działa przez komendę „Dodaj”).</summary>
    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (_model is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down when !_model.IsFundamentalsSearchOpen:
                _model.IsFundamentalsSearchOpen = true;
                e.Handled = true;
                break;
            case Key.Escape:
                _model.IsFundamentalsSearchOpen = false;
                e.Handled = true;
                break;
            case Key.Enter:
                _model.SearchEnterCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down when SearchResultsGrid.Items.Count > 0:
                SearchResultsGrid.SelectedIndex = Math.Max(0, SearchResultsGrid.SelectedIndex);
                SearchResultsGrid.UpdateLayout();
                SearchResultsGrid.ScrollIntoView(SearchResultsGrid.SelectedItem);
                (SearchResultsGrid.ItemContainerGenerator.ContainerFromIndex(SearchResultsGrid.SelectedIndex) as DataGridRow)?
                    .MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
                break;
        }
    }

    private void OnSearchResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (_model is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            _model.AddSearchResultCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _model.IsFundamentalsSearchOpen = false;
            e.Handled = true;
        }
    }

    private void OnSearchResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SearchResultsGrid, source) is DataGridRow row)
        {
            _model?.AddSearchResultCommand.Execute(row.Item);
        }
    }

    /// <summary>Klik w nagłówek kolumny „Kwartałów” – zamiast sortowania pokazuje kolumnę na wykresie z prawej.</summary>
    private void OnQuartersHeaderClick(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (_model is not null && e.Column.SortMemberPath is { Length: > 0 } property && MainViewModel.IsQuarterChartColumn(property))
        {
            _model.SelectFundamentalsChartSeriesCommand.Execute("quarter:" + property);
        }
    }

    /// <summary>Podział wysokości tabel w „Branży”: udział tabeli wskaźników (reszta – lista spółek).</summary>
    private void ApplyIndustrySplit(double share)
    {
        share = Math.Clamp(share, 0.1, 0.9);
        IndustryStatsRow.Height = new GridLength(share, GridUnitType.Star);
        IndustryPeersRow.Height = new GridLength(1 - share, GridUnitType.Star);
    }

    private void OnIndustrySplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var stats = IndustryStatsRow.ActualHeight;
        var peers = IndustryPeersRow.ActualHeight;
        if (_model is null || stats + peers <= 0)
        {
            return;
        }

        var share = stats / (stats + peers);
        ApplyIndustrySplit(share); // gwiazdki zamiast pikseli – podział rośnie razem z oknem
        _model.FundamentalsIndustrySplit = share;
    }
}
