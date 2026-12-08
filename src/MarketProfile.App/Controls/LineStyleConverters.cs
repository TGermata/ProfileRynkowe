using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using MarketProfile.App.Settings;

namespace MarketProfile.App.Controls;

/// <summary>Krycie w % (10–100) → Opacity (0,1–1) – podgląd koloru linii w panelu linii.</summary>
public sealed class PercentToOpacityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double percent ? Math.Clamp(percent / 100, 0, 1) : 1.0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Rodzaj linii → wzór kreskowania (podgląd na przyciskach w panelu linii).</summary>
public sealed class LineStyleDashesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        VolatilityLineStyle.Dash => new DoubleCollection { 3, 2 },
        VolatilityLineStyle.Dot => new DoubleCollection { 1, 1.5 },
        VolatilityLineStyle.DashDot => new DoubleCollection { 3, 1.5, 1, 1.5 },
        _ => new DoubleCollection(),
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Rodzaj linii → nazwa (podpowiedź na przycisku).</summary>
public sealed class LineStyleNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        VolatilityLineStyle.Dash => "Kreskowana",
        VolatilityLineStyle.Dot => "Kropkowana",
        VolatilityLineStyle.DashDot => "Kreska-kropka",
        _ => "Ciągła",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Czy wszystkie wartości są równe (np. grubość przycisku == grubość linii) – wyróżnienie bieżącej opcji.</summary>
public sealed class EqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length >= 2 && values.All(v => Equals(v, values[0]));

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [];
}

/// <summary>Odwrócenie wartości logicznej (np. pole nieaktywne, gdy przełącznik włączony).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
