using System.Collections.ObjectModel;
using System.Windows.Input;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core.Calendar;

namespace MarketProfile.App.ViewModels;

/// <summary>Pozycja listy filtra (rodzaj albo źródło) – pole wyboru „pokazuj”.</summary>
public sealed class FilterOption(string key, string label, bool isChecked, Action changed) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Key { get; } = key;
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                changed();
            }
        }
    }

    /// <summary>Zmiana bez powiadamiania właściciela (hurtowe zaznaczanie – jedno powiadomienie na końcu).</summary>
    internal void SetQuietly(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>
/// Filtr wydarzeń jednego wykresu (przycisk „▾ Filtr”): waga od, rodzaje i źródła. Każda zmiana – nowy
/// <see cref="ChartEventFilter"/> przekazany właścicielowi (zapis ustawień i przebudowa wykresu).
/// </summary>
public sealed class ChartEventFilterViewModel : ObservableObject
{
    private readonly Action<ChartEventFilter> _changed;
    private int _minImportance;
    private HashSet<string> _hiddenCategories;
    private HashSet<string> _hiddenSources;

    public ChartEventFilterViewModel(string chartName, ChartEventFilter filter, Action<ChartEventFilter> changed)
    {
        ChartName = chartName;
        _changed = changed;
        _minImportance = Math.Clamp(filter.MinImportance, 1, MarketEvent.SpecialImportance);
        _hiddenCategories = [.. filter.HiddenCategories];
        _hiddenSources = [.. filter.HiddenSources];
        Categories = [.. Enum.GetValues<MarketEventCategory>().Select(c =>
            new FilterOption(c.ToString(), c.DisplayName(), !_hiddenCategories.Contains(c.ToString()), OnListChanged))];

        AllCategoriesCommand = new AsyncRelayCommand(() => SetAll(Categories, true));
        NoCategoriesCommand = new AsyncRelayCommand(() => SetAll(Categories, false));
        AllSourcesCommand = new AsyncRelayCommand(() => SetAll(Sources, true));
        NoSourcesCommand = new AsyncRelayCommand(() => SetAll(Sources, false));
        ResetCommand = new AsyncRelayCommand(() =>
        {
            _minImportance = 1;
            foreach (var option in Categories.Concat(Sources))
            {
                option.SetQuietly(true);
            }

            OnPropertyChanged(nameof(IsMin1));
            OnPropertyChanged(nameof(IsMin2));
            OnPropertyChanged(nameof(IsMin3));
            OnPropertyChanged(nameof(IsMin4));
            OnListChanged();
            return Task.CompletedTask;
        });
    }

    /// <summary>Nazwa wykresu w nagłówku okienka filtra.</summary>
    public string ChartName { get; }

    public ObservableCollection<FilterOption> Categories { get; }
    public ObservableCollection<FilterOption> Sources { get; } = [];

    public ICommand AllCategoriesCommand { get; }
    public ICommand NoCategoriesCommand { get; }
    public ICommand AllSourcesCommand { get; }
    public ICommand NoSourcesCommand { get; }
    public ICommand ResetCommand { get; }

    public bool IsMin1 { get => _minImportance == 1; set { if (value) { SetMin(1); } } }
    public bool IsMin2 { get => _minImportance == 2; set { if (value) { SetMin(2); } } }
    public bool IsMin3 { get => _minImportance == 3; set { if (value) { SetMin(3); } } }

    /// <summary>Tylko szczególnie ważne (★★★★).</summary>
    public bool IsMin4 { get => _minImportance == MarketEvent.SpecialImportance; set { if (value) { SetMin(MarketEvent.SpecialImportance); } } }

    /// <summary>Filtr coś zawęża (przycisk wyróżniony).</summary>
    public bool IsActive => _minImportance > 1 || _hiddenCategories.Count > 0 || Sources.Any(s => !s.IsChecked);

    /// <summary>Opis do podpowiedzi przycisku, np. „★★ i więcej · bez: Wyniki, FRED”.</summary>
    public string Summary
    {
        get
        {
            var hidden = Categories.Concat(Sources).Where(o => !o.IsChecked).Select(o => o.Label).ToList();
            var parts = new List<string>
            {
                _minImportance switch { >= 4 => "tylko ★★★★", 3 => "★★★ i ★★★★", 2 => "★★ i więcej", _ => "każda waga" },
            };
            if (hidden.Count > 0)
            {
                parts.Add("bez: " + string.Join(", ", hidden));
            }

            return $"Filtr wydarzeń – {ChartName}: {string.Join(" · ", parts)}";
        }
    }

    /// <summary>Czy wydarzenie przechodzi filtr (waga, rodzaj, grupa źródła).</summary>
    public bool Accepts(MarketEvent e) =>
        e.Importance >= _minImportance &&
        !_hiddenCategories.Contains(e.Category.ToString()) &&
        !_hiddenSources.Contains(CalendarSync.SourceGroup(e.Source));

    /// <summary>Lista źródeł – z wydarzeń w kalendarzu i kalendarzy ICS z ustawień (zaznaczenie wg ukrytych).</summary>
    public void UpdateSources(IEnumerable<string> sourceGroups, CalendarSettings settings)
    {
        var keys = sourceGroups
            .Concat(settings.IcsSources.Select(s => IcsCalendar(s.Name)))
            .Concat(_hiddenSources) // ukryte źródło zostaje na liście, choćby chwilowo nie miało wydarzeń
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => SourceOrder(k))
            .ThenBy(k => k, StringComparer.CurrentCulture)
            .ToList();
        if (keys.SequenceEqual(Sources.Select(s => s.Key)))
        {
            return;
        }

        Sources.Clear();
        foreach (var key in keys)
        {
            Sources.Add(new FilterOption(key, SourceLabel(key, settings), !_hiddenSources.Contains(key), OnListChanged));
        }
    }

    private static string IcsCalendar(string? name) =>
        MarketProfile.DataFeed.Calendar.IcsCalendar.SourceFor(string.IsNullOrWhiteSpace(name) ? "Kalendarz" : name);

    private static int SourceOrder(string key) => key switch
    {
        UsMarketCalendar.RulesSource => 0,
        "fred" => 1,
        CalendarSync.WshSource => 3,
        CalendarSync.SecSourceGroup => 3,
        MarketEvent.UserSource => 4,
        _ => 2, // kalendarze ICS
    };

    private static string SourceLabel(string key, CalendarSettings settings) =>
        key == "fred" ? "FRED" : CalendarSync.SourceDisplayName(key, settings);

    private void SetMin(int value)
    {
        if (_minImportance == value)
        {
            return;
        }

        _minImportance = value;
        OnPropertyChanged(nameof(IsMin1));
        OnPropertyChanged(nameof(IsMin2));
        OnPropertyChanged(nameof(IsMin3));
        OnPropertyChanged(nameof(IsMin4));
        Publish();
    }

    private Task SetAll(IEnumerable<FilterOption> options, bool value)
    {
        foreach (var option in options)
        {
            option.SetQuietly(value);
        }

        OnListChanged();
        return Task.CompletedTask;
    }

    private void OnListChanged()
    {
        _hiddenCategories = [.. Categories.Where(o => !o.IsChecked).Select(o => o.Key)];
        _hiddenSources = [.. Sources.Where(o => !o.IsChecked).Select(o => o.Key)];
        Publish();
    }

    private void Publish()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(Summary));
        _changed(new ChartEventFilter
        {
            MinImportance = _minImportance,
            HiddenCategories = [.. _hiddenCategories.Order(StringComparer.Ordinal)],
            HiddenSources = [.. _hiddenSources.Order(StringComparer.Ordinal)],
        });
    }
}
