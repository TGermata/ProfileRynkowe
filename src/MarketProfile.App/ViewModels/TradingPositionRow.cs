using System.Windows.Input;
using MarketProfile.App.Infrastructure;

namespace MarketProfile.App.ViewModels;

/// <summary>Jedna otwarta pozycja na liście w panelu „Handel”. Wiersz żyje tyle co pozycja – zmieniają się tylko wartości.</summary>
public sealed class TradingPositionRow(int id, ICommand close, ICommand closeHalf, ICommand reverse) : ObservableObject
{
    private string _name = string.Empty;
    private string _entry = string.Empty;
    private string _profit = string.Empty;
    private string _levels = string.Empty;
    private int _profitSign;
    private bool _canCloseHalf;

    public int Id { get; } = id;
    public ICommand CloseCommand { get; } = close;
    public ICommand CloseHalfCommand { get; } = closeHalf;
    public ICommand ReverseCommand { get; } = reverse;
    public string Number { get; init; } = string.Empty;
    public bool IsLong { get; init; }

    /// <summary>Kierunek i liczba kontraktów, np. „LONG 2”.</summary>
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Entry { get => _entry; set => SetProperty(ref _entry, value); }
    public string Profit { get => _profit; set => SetProperty(ref _profit, value); }
    public int ProfitSign { get => _profitSign; set => SetProperty(ref _profitSign, value); }

    /// <summary>SL i TP w jednym wierszu.</summary>
    public string Levels { get => _levels; set => SetProperty(ref _levels, value); }
    public bool CanCloseHalf { get => _canCloseHalf; set => SetProperty(ref _canCloseHalf, value); }
}
