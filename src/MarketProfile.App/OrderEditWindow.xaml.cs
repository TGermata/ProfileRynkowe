using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MarketProfile.App.Controls;
using MarketProfile.Core;
using MarketProfile.Core.Trading;

namespace MarketProfile.App;

/// <summary>Zmiana ceny i ilości zlecenia z klawiatury. Odrzucona zmiana zostawia okno otwarte z powodem.</summary>
public partial class OrderEditWindow : Window
{
    private readonly Func<decimal, int?, TradingResult> _apply;
    private readonly decimal _tick;
    private readonly bool _hasQuantity;

    public OrderEditWindow(string name, decimal price, int? quantity, decimal tick, Func<decimal, int?, TradingResult> apply)
    {
        InitializeComponent();
        _apply = apply;
        _tick = tick;
        _hasQuantity = quantity is not null;
        Title = $"Zmień: {name}";
        PriceBox.Text = PriceFormat.Format(price, tick);
        QuantityBox.Text = quantity?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        QuantityBox.Visibility = QuantityLabel.Visibility = _hasQuantity ? Visibility.Visible : Visibility.Collapsed;
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnSpinClick));
        Loaded += (_, _) => PriceBox.SelectAll();
    }

    private void OnSpinClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RepeatButton { TemplatedParent: TextBox box, Tag: string step } && TryParse(box.Text, out var value))
        {
            var sign = step == "1" ? 1 : -1;
            box.Text = box == PriceBox
                ? PriceFormat.Format(Math.Max(_tick, value + sign * _tick), _tick)
                : Math.Max(1, value + sign).ToString("0", CultureInfo.InvariantCulture);
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        if (!TryParse(PriceBox.Text, out var price) || price <= 0)
        {
            ErrorText.Text = "Nieprawidłowa cena";
            return;
        }

        int? quantity = null;
        if (_hasQuantity)
        {
            if (!TryParse(QuantityBox.Text, out var number) || number < 1 || number > 100_000 || number != Math.Floor(number))
            {
                ErrorText.Text = "Ilość musi być liczbą całkowitą od 1";
                return;
            }

            quantity = (int)number;
        }

        var result = _apply(price, quantity);
        if (result.Ok)
        {
            DialogResult = true;
        }
        else
        {
            ErrorText.Text = result.Error;
        }
    }

    private static bool TryParse(string text, out decimal value) => decimal.TryParse(
        string.Concat(text.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
}
