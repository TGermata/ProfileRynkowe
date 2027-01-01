using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MarketProfile.App.ViewModels;

namespace MarketProfile.App.Controls;

/// <summary>Podzakładka „Handel”: dziennik transakcji z symulatora.</summary>
public partial class TradingJournalView : UserControl
{
    public TradingJournalView() => InitializeComponent();

    private TradingJournalViewModel? Journal => (DataContext as MainViewModel)?.Journal;

    /// <summary>Zapisuje tekst z pola, w którym stoi kursor (zamykanie okna nie zabiera polu fokusu).</summary>
    public void CommitEdits()
    {
        if (Journal is { HasSelection: true })
        {
            NoteBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            SetupBox.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        }
    }

    private void OnTradeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TradeGrid, (DependencyObject)e.OriginalSource) is DataGridRow)
        {
            Journal?.ShowOnChartCommand.Execute(null);
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (Journal is not { } journal)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Eksport transakcji",
            Filter = "Plik CSV (*.csv)|*.csv",
            FileName = string.Join("_", $"{journal.ExportName}_{DateTime.Now:yyyyMMdd}.csv".Split(Path.GetInvalidFileNameChars())),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, journal.ToCsv(), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Najczęściej: plik otwarty w Excelu.
            MessageBox.Show(Window.GetWindow(this)!, $"Nie udało się zapisać pliku: {ex.Message}", "Eksport transakcji", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
