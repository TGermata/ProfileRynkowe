using System.ComponentModel;
using System.Windows;
using MarketProfile.App.ViewModels;
using MarketProfile.Core;

namespace MarketProfile.App;

/// <summary>
/// Główne okno aplikacji. Kod okna jest minimalny – cała logika jest w <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        // Akcje z wykresu przekazujemy do modelu widoku (okna dialogowe otwieramy tutaj, bo to część widoku).
        Chart.AddLineRequested += price => EditLine(_viewModel.CreateLineTemplate(price), isNew: true);
        Chart.AddProfileLinesRequested += _viewModel.AddProfileLines;
        Chart.AddAlertRequested += price => EditLine(_viewModel.CreateAlertTemplate(price), isNew: true);
        Chart.ConvertToAlertRequested += line => EditLine(_viewModel.ToAlert(line), isNew: false);
        Chart.RearmAlertRequested += _viewModel.RearmAlert;
        Chart.ToggleAlertRequested += _viewModel.ToggleAlert;
        Chart.EditLineRequested += line => EditLine(line, isNew: false);
        Chart.DeleteLineRequested += _viewModel.DeleteLine;
        Chart.DeleteAllLinesRequested += ConfirmDeleteAllLines;
        Chart.DeleteCrossedLinesRequested += ConfirmDeleteCrossedLines;
        Chart.LineMoved += _viewModel.MoveLine;
        _viewModel.FocusTrade = mark =>
        {
            ShowView("tpo");
            return Chart.ShowTrade(mark);
        };
        _viewModel.AskChoice = (title, text, options) => PromptWindow.Choose(this, title, text, options);
        _viewModel.AskText = (title, value) => PromptWindow.Text(this, title, value);
        Chart.EditTradeLineRequested += (line, name, price, quantity) => new OrderEditWindow(name, price, quantity,
            _viewModel.Settings.Instrument.TickSize, (p, q) => _viewModel.TradingPanel.MoveLine(line, p, q)) { Owner = this }.ShowDialog();
        Chart.VixRangeMoved += _viewModel.MoveVixRange;
        Chart.LineCopied += _viewModel.AddLine;
        Chart.SplitRequested += _viewModel.SplitProfile;
        Chart.MergeRequested += _viewModel.MergeProfile;
        Chart.SimulateBackToRequested += async time => await _viewModel.SimulateBackToAsync(time); // błąd → globalna obsługa w App
        _viewModel.SimulationStartFocusRequested += () => Chart.FocusSimulationStart();
        Chart.ToggleExpandRequested += _viewModel.ToggleExpanded;
        Chart.ExpandAllRequested += _viewModel.ExpandAllProfiles;
        Chart.CollapseAllRequested += _viewModel.CollapseAllProfiles;
        Chart.MuteEventSoundRequested += _viewModel.MuteEventSound;
        Chart.ToggleLockRequested += _viewModel.ToggleLineLock;
        Chart.LockAllRequested += _viewModel.SetAllLinesLocked;
        Chart.SettleRequested += (date, close) => SettleWindow.Edit(this, _viewModel, date, close);

        // Widać początek najstarszego profilu – doczytujemy starszą historię.
        Chart.OlderHistoryRequested += async () => await _viewModel.LoadOlderHistoryAsync();

        // Po zmianie instrumentu (i po pierwszym wczytaniu danych) – dopasowanie wykresu do ekranu.
        _viewModel.FitRequested += Chart.FitAndPinLatest; // „Dopasuj” po starcie, po zmianie instrumentu i po zmianie czasu symulacji
        _viewModel.PinLatestRequested += () =>
        {
            Chart.PinLatest();
            CandleChart.ShowLatest(); // „Wykres D/W/M” i „Szeroki rynek” idą za czasem symulacji także po przesunięciu myszą
            BroadChart.ShowLatest();
        };

        // Panel narzędzi nad wykresem TPO – w miejscu z ostatniego uruchomienia; po przesunięciu zapamiętujemy położenie.
        ToolPanel.MoveTo(_viewModel.Settings.ToolPanelLeft, _viewModel.Settings.ToolPanelTop);
        ToolPanel.PositionCommitted += _viewModel.SaveToolPanelPosition;
        DisplayPanel.MoveTo(_viewModel.Settings.DisplayPanelLeft, _viewModel.Settings.DisplayPanelTop);
        DisplayPanel.PositionCommitted += _viewModel.SaveDisplayPanelPosition;
        OpeningPanel.MoveTo(_viewModel.Settings.OpeningPanelLeft, _viewModel.Settings.OpeningPanelTop);
        OpeningPanel.PositionCommitted += _viewModel.SaveOpeningPanelPosition;
        TradingFloat.MoveTo(_viewModel.Settings.Trading.PanelLeft, _viewModel.Settings.Trading.PanelTop);
        TradingFloat.PositionCommitted += _viewModel.SaveTradingPanelPosition;

        // Zakładki w osobnych oknach (kilka monitorów): obsługa nagłówków i układ okien z ostatniego uruchomienia.
        InitializeDetachableTabs();
        RestoreMainWindowLayout();

        // Dane od brokera (na żywo lub opóźnione) łączą się same po otwarciu okna – bez przycisku Start.
        // Parametr --autostart uruchamia od razu także generator.
        Loaded += async (_, _) =>
        {
            RestoreDetachedTabs();
            RestoreSelectedTab();

            if (Environment.GetCommandLineArgs().Contains("--autostart"))
            {
                await _viewModel.StartAsync();
            }
            else if (_viewModel.Settings.StartInSimulation)
            {
                // Program zamknięto w symulacji – wraca do niej od zapamiętanego czasu (w pauzie).
                _viewModel.IsSimulationMode = true;
            }
            else
            {
                await _viewModel.AutoStartBrokerAsync();
            }
        };
    }

    // --- Pole godziny symulacji: w trakcie edycji zegar go nie nadpisuje; Enter / wyjście z pola = przejście do tej godziny. ---

    private void OnSimTimeGotFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) =>
        _viewModel.BeginEditSimTime();

    private async void OnSimTimeLostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) =>
        await _viewModel.EndEditSimTimeAsync(confirmed: _simTimeEntered);

    private bool _simTimeEntered; // pole godziny traci fokus przez Enter

    private void OnSimTimeKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            _simTimeEntered = true;
            Chart.Focus(); // utrata fokusu pola zatwierdza godzinę
            System.Windows.Input.Keyboard.ClearFocus();
            _simTimeEntered = false;
        }
    }

    /// <summary>Pole godziny końca symulacji: Enter zatwierdza wpisaną godzinę (tak jak wyjście z pola).</summary>
    private void OnSimEndTimeKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && sender is System.Windows.Controls.TextBox box)
        {
            e.Handled = true;
            box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        }
    }

    private ProfileStatsWindow? _profileStatsWindow;

    /// <summary>Menu wykresu „Usuń wszystkie poziomy cenowe” – najpierw pytanie, czy na pewno.</summary>
    private void ConfirmDeleteAllLines()
    {
        var lines = _viewModel.Lines;
        if (lines.Count == 0)
        {
            return;
        }

        var alerts = lines.Count(l => l.IsAlert);
        var answer = MessageBox.Show(this,
            $"Czy na pewno chcesz usunąć wszystkie poziomy cenowe {_viewModel.Settings.InstrumentSymbol}?\n\n" +
            $"Linie: {lines.Count - alerts}, poziomy alarmowe: {alerts}.\n\n" +
            "Usunięcie można cofnąć klawiszami Ctrl+Z.",
            "Usuwanie poziomów cenowych", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            _viewModel.DeleteAllLines();
        }
    }

    /// <summary>Menu wykresu „Usuń poziomy cenowe przecięte przez nowszy profil” – lista linii i pytanie, czy na pewno.</summary>
    private void ConfirmDeleteCrossedLines()
    {
        const string title = "Usuwanie przeciętych poziomów";
        const int maxListed = 10;

        var result = _viewModel.FindCrossedLines();
        var crossed = result.Crossed;
        var rows = _viewModel.Settings.ProfileLevelLines.CrossMarginRows;
        var info = $"Margines przecięcia: {(rows == 0 ? "1 tick" : $"{rows} × wiersz TPO")} (Ustawienia → Profile → Linie i znaczniki).\n" +
                   $"Pominięte: linie bez daty profilu w opisie: {result.Undated}, poziomy alarmowe: {result.Alerts}.";
        if (crossed.Count == 0)
        {
            MessageBox.Show(this, $"Żaden poziom cenowy {_viewModel.Settings.InstrumentSymbol} nie jest przecięty przez nowszy profil sesji kasowej.\n\n{info}",
                title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var list = string.Join("\n", crossed.Take(maxListed).Select(l => $"• {l.Label} – {l.Price}{(l.IsLocked ? " 🔒" : string.Empty)}"));
        if (crossed.Count > maxListed)
        {
            list += $"\n… i {crossed.Count - maxListed} innych";
        }

        var answer = MessageBox.Show(this,
            $"Usunąć poziomy cenowe {_viewModel.Settings.InstrumentSymbol} przecięte przez nowszy profil sesji kasowej ({crossed.Count})?\n\n" +
            $"{list}\n\n{info}\n\nUsunięcie można cofnąć klawiszami Ctrl+Z.",
            title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            _viewModel.DeleteLines(crossed.Select(l => l.Id).ToHashSet());
        }
    }

    /// <summary>„Analiza wstecz” słabych poziomów (menu „Wyświetlanie”).</summary>
    private void OnWeakLevelsBackClick(object sender, RoutedEventArgs e)
    {
        var summary = _viewModel.AnalyzeWeakLevelsBack();
        MessageBox.Show(this, summary, "Słabe poziomy – analiza wstecz", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Symulacja: dopisanie linii i słabych poziomów sesji na żywo.</summary>
    private void OnCopyLiveLevelsClick(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, _viewModel.CopyLiveLevelsToSimulation(), "Symulacja – kopiowanie z sesji na żywo",
            MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>Symulacja: usunięcie wszystkich linii i słabych poziomów – po potwierdzeniu.</summary>
    private void OnClearSimulationLevelsClick(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            $"Czy na pewno chcesz usunąć z symulacji wszystkie linie i słabe poziomy {_viewModel.Settings.InstrumentSymbol}?\n\n" +
            "Sesja na żywo pozostanie bez zmian. Linie można przywrócić klawiszami Ctrl+Z; " +
            "słabe poziomy symulacji wykryje ponownie „Analiza wstecz”.",
            "Symulacja – czyszczenie", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            MessageBox.Show(this, _viewModel.ClearSimulationLevels(), "Symulacja – czyszczenie",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>✕ na karcie „Otwarcie”.</summary>
    private void OnCloseOpeningCardClick(object sender, RoutedEventArgs e) => _viewModel.CloseOpeningCard();

    /// <summary>Pomoc – opis parametrów profili (EN wg Daltona i PL).</summary>
    private void OnHelpClick(object sender, RoutedEventArgs e) => HelpWindow.ShowHelp(this);

    /// <summary>Otwiera dzisiejszy plik dziennika (domyślnym edytorem tekstu); bez pliku – folder dziennika.</summary>
    private void OnLogClick(object sender, RoutedEventArgs e)
    {
        AppLog.Flush(TimeSpan.FromSeconds(1)); // ostatnie wpisy już w pliku
        var file = AppLog.CurrentFile;
        var directory = AppLog.Directory ?? Settings.AppSettings.DefaultLogDirectory;
        var target = file is not null && System.IO.File.Exists(file) ? file : directory;
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Nie udało się otworzyć dziennika:\n{target}\n\n{ex.Message}", "Dziennik",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// F1 – pomoc; Ctrl+1…4 – moduły (Profil TPO, Kalendarz, Analizy, Fundamenty); Ctrl+, – ustawienia;
    /// Ctrl+Z – cofnięcie ostatniej operacji na liniach (w polu tekstowym Ctrl+Z cofa pisanie).
    /// </summary>
    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control;
        if (e.Key == System.Windows.Input.Key.F1)
        {
            HelpWindow.ShowHelp(this);
            e.Handled = true;
        }
        else if (ctrl && ModuleShortcut(e.Key) is { } module)
        {
            ShowView(module);
            e.Handled = true;
        }
        else if (ctrl && e.Key == System.Windows.Input.Key.OemComma)
        {
            OnSettingsClick(this, e);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Z
                 && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control
                 && System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            _viewModel.UndoLines();
            e.Handled = true;
        }
    }

    private static string? ModuleShortcut(System.Windows.Input.Key key) => key switch
    {
        System.Windows.Input.Key.D1 or System.Windows.Input.Key.NumPad1 => "tpo-module",
        System.Windows.Input.Key.D2 or System.Windows.Input.Key.NumPad2 => "calendar",
        System.Windows.Input.Key.D3 or System.Windows.Input.Key.NumPad3 => "volatility",
        System.Windows.Input.Key.D4 or System.Windows.Input.Key.NumPad4 => "fundamentals",
        _ => null,
    };

    // --- Menu aplikacji ---

    /// <summary>Widok → moduł, Profil TPO → podzakładka (Tag pozycji = klucz zakładki).</summary>
    private void OnViewMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem { Tag: string key })
        {
            ShowView(key);
        }
    }

    /// <summary>Zaznaczenie ✓ przy widoku na ekranie okna głównego.</summary>
    private void OnViewMenuOpened(object sender, RoutedEventArgs e)
    {
        var current = CurrentViewKey();
        var module = (ModuleTabs.SelectedItem as System.Windows.Controls.TabItem)?.Tag as string;
        foreach (var item in ((System.Windows.Controls.MenuItem)sender).Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (item.Tag is string key)
            {
                item.IsChecked = key == current || key == module;
            }
        }
    }

    private void OnLiveModeMenuClick(object sender, RoutedEventArgs e) => _viewModel.IsLiveMode = true;

    private void OnSimulationModeMenuClick(object sender, RoutedEventArgs e) => _viewModel.IsSimulationMode = true;

    /// <summary>Plik → Zakończ – jak zamknięcie okna (z pytaniem o potwierdzenie).</summary>
    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>Otwiera (albo przywołuje) okno „Parametry profili” – okno niemodalne, wykres działa dalej.</summary>
    private void OnProfileStatsClick(object sender, RoutedEventArgs e)
    {
        if (_profileStatsWindow is { IsLoaded: true })
        {
            _profileStatsWindow.Activate();
            return;
        }

        _profileStatsWindow = new ProfileStatsWindow(_viewModel, Chart.ShowProfile, Chart.ClearHighlight) { Owner = this };
        _profileStatsWindow.Closed += (_, _) => _profileStatsWindow = null;
        _profileStatsWindow.Show();
    }

    /// <summary>Otwiera okno ustawień; po zatwierdzeniu przekazuje nowe ustawienia do modelu widoku.</summary>
    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_viewModel.Settings, _viewModel.GetStore()) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } newSettings)
        {
            await _viewModel.ApplySettingsAsync(newSettings);
        }
    }

    // Przyciski powiększania na pasku narzędzi.
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => Chart.ZoomOut();

    private void OnZoomInClick(object sender, RoutedEventArgs e) => Chart.ZoomIn();

    private void OnZoomFitClick(object sender, RoutedEventArgs e) => Chart.FitAndPinLatest();

    private void OnCandleFitClick(object sender, RoutedEventArgs e) => CandleChart.FitLatest();

    private int _lastScrolledVolumeIndex = -1;

    /// <summary>Kalendarz: eksport wydarzeń z listy do pliku .ics (import w Google Calendar, Outlooku, Apple).</summary>
    private void OnExportCalendarClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Eksport kalendarza",
            Filter = "Kalendarz iCalendar (*.ics)|*.ics",
            FileName = $"kalendarz-rynku-{DateTime.Now:yyyy-MM-dd}.ics",
        };
        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ExportCalendar(dialog.FileName);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Nie udało się zapisać pliku: {ex.Message}", "Eksport kalendarza", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>
    /// Zaznaczony okres (np. kliknięty na wykresie wolumenu) – przewinięcie tabeli do jego wiersza. Tylko przy zmianie
    /// okresu: tabela co sekundę dostaje nowe wiersze z tym samym zaznaczeniem i nie może wtedy przeskakiwać.
    /// </summary>
    private void OnVolumeGridSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var index = VolumeGrid.SelectedIndex;
        if (index >= 0 && index != _lastScrolledVolumeIndex && VolumeGrid.SelectedItem is { } item)
        {
            VolumeGrid.ScrollIntoView(item);
        }

        if (index >= 0 || e.RemovedItems.Count > 0 && e.AddedItems.Count == 0 && _viewModel.VolumeSelectedIndex < 0)
        {
            _lastScrolledVolumeIndex = index;
        }
    }

    private void OnCandleZoomInClick(object sender, RoutedEventArgs e) => CandleChart.ZoomIn();

    private void OnCandleZoomOutClick(object sender, RoutedEventArgs e) => CandleChart.ZoomOut();

    private void OnCandleAutoScaleClick(object sender, RoutedEventArgs e) => CandleChart.AutoScale();

    private void OnBroadZoomInClick(object sender, RoutedEventArgs e) => BroadChart.ZoomIn();

    private void OnBroadZoomOutClick(object sender, RoutedEventArgs e) => BroadChart.ZoomOut();

    private void OnBroadAutoScaleClick(object sender, RoutedEventArgs e) => BroadChart.AutoScale();

    private void OnBroadFitClick(object sender, RoutedEventArgs e) => BroadChart.FitLatest();

    /// <summary>Otwiera okno edycji linii; po zatwierdzeniu dodaje nową linię lub zapisuje zmiany.</summary>
    private void EditLine(PriceLine line, bool isNew)
    {
        var dialog = new PriceLineWindow(line, _viewModel.Settings.Instrument.TickSize) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } result)
        {
            return;
        }

        if (isNew)
        {
            _viewModel.AddLine(result);
        }
        else
        {
            _viewModel.UpdateLine(result);
        }
    }

    /// <summary>Stan zamykania: po potwierdzeniu trwa sprzątanie, po nim okno zamyka się naprawdę.</summary>
    private bool _closingConfirmed;
    private bool _readyToClose;

    /// <summary>
    /// Przy zamykaniu okna pytamy, czy na pewno wyjść z aplikacji.
    /// Po potwierdzeniu zatrzymujemy pobieranie danych (rejestrator zapisuje ostatnie ticki do bazy)
    /// i dopiero po zakończeniu tego zamykamy okno – inaczej proces kończyłby się przed zapisem bufora.
    /// </summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_readyToClose)
        {
            base.OnClosing(e);
            return;
        }

        // Sprzątanie już trwa (ponowne kliknięcie „X”) – czekamy na nie.
        if (_closingConfirmed)
        {
            e.Cancel = true;
            return;
        }

        var answer = MessageBox.Show(this,
            "Czy na pewno chcesz wyjść z aplikacji?",
            "Zamykanie aplikacji",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
        {
            e.Cancel = true; // użytkownik się rozmyślił – okno zostaje otwarte
            return;
        }

        // Układ okien na następne uruchomienie; okna zakładek zamykają się razem z aplikacją.
        SaveWindowLayout();
        try
        {
            JournalView.CommitEdits(); // notatka w trakcie pisania
            _viewModel.SaveSessionOnExit(); // tryb pracy i czas symulacji – start od tego miejsca
        }
        catch (Exception)
        {
            // Zapis ustawień nie może zablokować zamknięcia aplikacji.
        }

        foreach (var window in _detachedWindows.ToList())
        {
            window.CloseWithApplication();
        }

        // Okno zostaje otwarte, dopóki dane nie zostaną zapisane i źródło rozłączone.
        e.Cancel = true;
        _closingConfirmed = true;
        IsEnabled = false;
        try
        {
            await _viewModel.DisposeAsync();
        }
        catch (Exception)
        {
            // Błąd przy sprzątaniu nie może zablokować zamknięcia aplikacji.
        }
        finally
        {
            _readyToClose = true;
            // Close() dopiero po wyjściu z obsługi zdarzenia Closing – gdy sprzątanie skończyło się synchronicznie
            // (np. TWS niepołączony), wywołanie wprost, jeszcze w trakcie zamykania, rzuca InvalidOperationException.
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}
