using System.Windows;
using System.Windows.Controls;

namespace MarketProfile.App;

/// <summary>Małe okno modułu handlu: wybór jednej z nazwanych odpowiedzi albo wpisanie nazwy.</summary>
public partial class PromptWindow : Window
{
    private int _choice = -1;

    private PromptWindow(Window owner, string title)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
    }

    /// <summary>Numer wybranej odpowiedzi; −1 – Anuluj, Esc albo zamknięcie okna.</summary>
    public static int Choose(Window owner, string title, string text, string[] options)
    {
        var window = new PromptWindow(owner, title);
        window.MessageText.Text = text;
        window.ValueBox.Visibility = Visibility.Collapsed;
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            window.AddButton(options[i], () =>
            {
                window._choice = index;
                window.DialogResult = true;
            });
        }

        window.AddButton("Anuluj", null);
        window.ShowDialog();
        return window._choice;
    }

    /// <summary>Wpisany tekst; null – rezygnacja albo puste pole.</summary>
    public static string? Text(Window owner, string title, string value)
    {
        var window = new PromptWindow(owner, title);
        window.MessageText.Visibility = Visibility.Collapsed;
        window.ValueBox.Text = value;
        window.AddButton("Zapisz", () => window.DialogResult = true).IsDefault = true;
        window.AddButton("Anuluj", null);
        window.Loaded += (_, _) =>
        {
            window.ValueBox.Focus();
            window.ValueBox.SelectAll();
        };
        return window.ShowDialog() == true && window.ValueBox.Text.Trim() is { Length: > 0 } text ? text : null;
    }

    private Button AddButton(string text, Action? action)
    {
        var button = new Button
        {
            Content = text, Style = (Style)FindResource("TradeButton"), Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(6, 0, 0, 0),
            IsCancel = action is null,
        };
        if (action is not null)
        {
            button.Click += (_, _) => action();
        }

        Buttons.Children.Add(button);
        return button;
    }
}
