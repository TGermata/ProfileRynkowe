using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>
/// Panel „Handel” (<see cref="TradingPanelViewModel"/>). Tutaj tylko obsługa pól: Enter zatwierdza (nigdy nie wysyła zlecenia),
/// strzałki ▲▼ w polu, kółko myszy i klawisze strzałek zmieniają wartość o krok, a kliknięcie przycisku najpierw zatwierdza wpisywaną wartość.
/// </summary>
public partial class TradingPanel : UserControl
{
    public TradingPanel() => InitializeComponent();

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox box && !ReferenceEquals(FieldAt(e.OriginalSource), box))
        {
            Commit(box);
        }
    }

    /// <summary>Strzałka ▲ / ▼ w polu (część szablonu pola, kierunek w Tag).</summary>
    private void OnSpinClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RepeatButton { TemplatedParent: TextBox box, Tag: string step })
        {
            Nudge(box, step == "1" ? 1 : -1);
            e.Handled = true;
        }
    }

    /// <summary>Menu sesji: wybór, nowa, nazwa, archiwum.</summary>
    private void OnSessionClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TradingPanelViewModel { Host: { SessionName.Length: > 0 } host })
        {
            return;
        }

        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }

        var sessions = host.Sessions();
        var current = host.SessionId;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Nowa sesja…", host.NewSession));
        menu.Items.Add(Item("Zmień nazwę…", host.RenameSession));
        menu.Items.Add(Item("Przenieś do archiwum", host.ArchiveSession, current is not null));
        var others = sessions.Where(s => !s.IsArchived).ToList();
        if (others.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var session in others)
            {
                var item = Item(session.Name, () => host.OpenSession(session), session.Id != current);
                item.IsChecked = session.Id == current;
                menu.Items.Add(item);
            }
        }

        var archived = sessions.Where(s => s.IsArchived).ToList();
        if (archived.Count > 0)
        {
            var archive = new MenuItem { Header = "Archiwum" };
            archived.ForEach(s => archive.Items.Add(Item(s.Name, () => host.OpenSession(s))));
            menu.Items.Add(new Separator());
            menu.Items.Add(archive);
        }

        menu.IsOpen = true;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (FieldAt(e.OriginalSource) is { IsEnabled: true } box)
        {
            Nudge(box, Math.Sign(e.Delta));
        }

        e.Handled = true; // wykres pod panelem się nie powiększa
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox box)
        {
            if (e.Key == Key.Escape && DataContext is TradingPanelViewModel { PlacingSide: not null } vm)
            {
                vm.StopPlacing();
                e.Handled = true;
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                Commit(box);
                box.SelectAll();
                e.Handled = true;
                break;
            case Key.Escape:
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget(); // rezygnacja z wpisywanej wartości
                box.SelectAll();
                e.Handled = true;
                break;
            case Key.Up or Key.Down:
                Nudge(box, e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
                break;
        }
    }

    private void Nudge(TextBox box, int step)
    {
        if (DataContext is TradingPanelViewModel vm && Enum.TryParse<TradingField>(box.Tag as string, out var field))
        {
            Commit(box);
            vm.Nudge(field, step);
        }
    }

    private static void Commit(TextBox box)
    {
        // Bez zmiany tekstu nic nie zapisujemy – pokazywana wartość bywa zaokrąglona (np. kwota z ticków).
        if (box.GetBindingExpression(TextBox.TextProperty) is { IsDirty: true } binding)
        {
            binding.UpdateSource();
        }
    }

    private static TextBox? FieldAt(object source)
    {
        for (var current = source as DependencyObject; current is Visual; current = VisualTreeHelper.GetParent(current))
        {
            if (current is TextBox box)
            {
                return box;
            }
        }

        return null;
    }
}
