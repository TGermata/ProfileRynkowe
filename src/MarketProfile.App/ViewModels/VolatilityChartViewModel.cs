using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>Pole siatki zakładki „Zmienność”: puste albo z wykresem.</summary>
public sealed class VolatilityCellViewModel(int index) : ObservableObject
{
    private VolatilityChartViewModel? _chart;
    private bool _isDropTarget;

    /// <summary>Numer pola (od 0, wierszami).</summary>
    public int Index { get; } = index;

    public VolatilityChartViewModel? Chart
    {
        get => _chart;
        set
        {
            if (SetProperty(ref _chart, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => _chart is null;

    /// <summary>Nad polem jest przeciągany wykres albo seria (podświetlenie).</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetProperty(ref _isDropTarget, value);
    }
}

/// <summary>Seria na wykresie (chip w pasku wykresu): formuła i kolor.</summary>
public sealed class VolatilitySeriesItem : ObservableObject
{
    private readonly VolatilitySeriesConfig _config;
    private readonly VolatilityChartViewModel _chart;

    public VolatilitySeriesItem(VolatilitySeriesConfig config, VolatilityChartViewModel chart)
    {
        _config = config;
        _chart = chart;
        RemoveCommand = new RelayCommand(() => _chart.RemoveSeries(this));
        SetColorCommand = new RelayCommand(color =>
        {
            if (color is string text)
            {
                Color = text;
            }
        });
    }

    public VolatilitySeriesConfig Config => _config;

    public string Expression => _config.Expression;

    /// <summary>Kolor linii (#RRGGBB).</summary>
    public string Color
    {
        get => _config.Color;
        set
        {
            if (_config.Color == value)
            {
                return;
            }

            _config.Color = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Brush));
            _chart.OnSeriesColorChanged();
        }
    }

    public Brush Brush => ColorUtil.ToBrush(_config.Color);

    public ICommand RemoveCommand { get; }
    public ICommand SetColorCommand { get; }

    /// <summary>Paleta kolorów serii (wybór w chipie i kolejne serie dodawane do wykresu).</summary>
    public static IReadOnlyList<string> Palette { get; } =
        ["#4FC3F7", "#FFB74D", "#81C784", "#E57373", "#BA68C8", "#FFF176", "#4DB6AC", "#F06292", "#90A4AE", "#FFFFFF"];

    internal static Color ParseColor(string text) => ColorUtil.TryParse(text, out var color) ? color : Colors.White;
}

/// <summary>Punkt (kropka) zaznaczony na wykresie: kolor, wielkość i notatka – zmiany zapisywane od razu.</summary>
public sealed class VolatilityMarkerItem : ObservableObject
{
    private readonly VolatilityChartViewModel _chart;

    public VolatilityMarkerItem(VolatilityMarkerConfig config, VolatilityChartViewModel chart)
    {
        Config = config;
        _chart = chart;
        SetColorCommand = new RelayCommand(p =>
        {
            if (p is string color && color != Config.Color)
            {
                Config.Color = color;
                OnPropertyChanged(nameof(Brush));
                _chart.OnMarkerChanged(redraw: true);
            }
        });
        SetSizeCommand = new RelayCommand(p =>
        {
            var size = p switch
            {
                VolatilityMarkerSize value => value,
                string text when Enum.TryParse<VolatilityMarkerSize>(text, out var parsed) => parsed,
                _ => Config.Size,
            };
            if (size != Config.Size)
            {
                Config.Size = size;
                OnPropertyChanged(nameof(Size));
                _chart.OnMarkerChanged(redraw: true);
            }
        });
        DeleteCommand = new RelayCommand(() => _chart.RemoveMarker(this));
    }

    public VolatilityMarkerConfig Config { get; }

    public Guid Id => Config.Id;

    /// <summary>Notatka punktu (widoczna po wybraniu punktu).</summary>
    public string Note
    {
        get => Config.Note;
        set
        {
            if (Config.Note != value)
            {
                Config.Note = value ?? string.Empty;
                OnPropertyChanged();
                _chart.OnMarkerChanged(redraw: false);
            }
        }
    }

    public VolatilityMarkerSize Size => Config.Size;

    public Brush Brush => ColorUtil.ToBrush(Config.Color);

    /// <summary>Opis punktu: seria i data (godzina – dla punktu z wykresu 30 min).</summary>
    public string Header =>
        $"{Config.Expression} · {CandleDateAxis.FormatDate(Config.Time, Config.Interval, Instrument.AnalysisIndices[0].Instrument.TimeZone)}";

    public ICommand SetColorCommand { get; }
    public ICommand SetSizeCommand { get; }
    public ICommand DeleteCommand { get; }

    /// <summary>Promień kropki (px).</summary>
    public double Radius => Config.Size switch
    {
        VolatilityMarkerSize.Small => 4,
        VolatilityMarkerSize.Large => 9,
        _ => 6,
    };

    public ChartMarker ToChartMarker() =>
        new(Config.Id, Config.Expression, Config.Time, Config.Interval, VolatilitySeriesItem.ParseColor(Config.Color), Radius);
}

/// <summary>
/// Wykres zakładki „Zmienność”: serie (formuły), interwał D / 30 min, zakres czasu i tryb osi (wspólna / %).
/// Konfiguracja jest częścią <see cref="VolatilityLayout"/> – każda zmiana jest zapisywana.
/// </summary>
public sealed class VolatilityChartViewModel : ObservableObject
{
    private readonly Func<IReadOnlySet<string>, BarInterval, Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>>> _load;
    private readonly Action _save;
    private IReadOnlyList<SeriesLine> _lines = [];
    private string _emptyText = "Wczytywanie...";
    private int _loadVersion;
    private IReadOnlyList<ChartMarker> _markerViews = [];
    private VolatilityMarkerItem? _selectedMarker;

    public VolatilityChartViewModel(VolatilityChartConfig config,
        Func<IReadOnlySet<string>, BarInterval, Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>>> load,
        Action save, Action<VolatilityChartViewModel> remove)
    {
        Config = config;
        _load = load;
        _save = save;
        Series = [.. config.Series.Select(s => new VolatilitySeriesItem(s, this))];
        Markers = [.. config.Markers.Select(m => new VolatilityMarkerItem(m, this))];
        _markerViews = [.. Markers.Select(m => m.ToChartMarker())];
        ClearSelectionCommand = new RelayCommand(() => SelectedMarker = null);
        RemoveCommand = new RelayCommand(() =>
        {
            remove(this);
            Removed?.Invoke(this, EventArgs.Empty);
        });
        if (!CanIntraday)
        {
            Config.Interval = BarInterval.Day;
        }
    }

    public VolatilityChartConfig Config { get; }

    public ObservableCollection<VolatilitySeriesItem> Series { get; }

    public string Title
    {
        get => Config.Title;
        set
        {
            if (Config.Title != value)
            {
                Config.Title = value;
                OnPropertyChanged();
                _save();
            }
        }
    }

    /// <summary>Świece 30 min (false – dzienne).</summary>
    public bool IsIntraday
    {
        get => Config.Interval == BarInterval.Minutes30;
        set
        {
            var interval = value && CanIntraday ? BarInterval.Minutes30 : BarInterval.Day;
            if (interval != Config.Interval)
            {
                Config.Interval = interval;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Interval));
                Changed(reload: true);
            }
        }
    }

    public BarInterval Interval => Config.Interval;

    /// <summary>30 min tylko, gdy wszystkie symbole serii mają świece 30 min (SPX, VIX, VVIX).</summary>
    public bool CanIntraday => Series.All(s => SeriesFormula.TryParse(s.Expression, out _) is { } f &&
        f.Symbols.All(symbol => Instrument.AnalysisIndices.Any(i => i.Instrument.Symbol == symbol && i.Intraday)));

    public bool IsNormalized
    {
        get => Config.Mode == VolatilityAxisMode.Normalized;
        set
        {
            var mode = value ? VolatilityAxisMode.Normalized : VolatilityAxisMode.Common;
            if (mode != Config.Mode)
            {
                Config.Mode = mode;
                OnPropertyChanged();
                Changed(reload: false);
            }
        }
    }

    /// <summary>Zakresy czasu do wyboru (wartość – opis).</summary>
    public static IReadOnlyList<KeyValuePair<VolatilityRange, string>> RangeOptions { get; } =
    [
        new(VolatilityRange.Month1, "1 mies."), new(VolatilityRange.Month3, "3 mies."), new(VolatilityRange.Month6, "6 mies."),
        new(VolatilityRange.Year1, "1 rok"), new(VolatilityRange.Year5, "5 lat"), new(VolatilityRange.All, "Całość"),
    ];

    /// <summary>Zakres czasu od najnowszego punktu wstecz.</summary>
    public VolatilityRange SelectedRange
    {
        get => Config.Range;
        set
        {
            if (value != Config.Range)
            {
                Config.Range = value;
                OnPropertyChanged();
                Changed(reload: true);
            }
        }
    }

    public IReadOnlyList<SeriesLine> Lines
    {
        get => _lines;
        private set => SetProperty(ref _lines, value);
    }

    public string EmptyText
    {
        get => _emptyText;
        private set => SetProperty(ref _emptyText, value);
    }

    public ICommand RemoveCommand { get; }

    /// <summary>Wykres usunięty z siatki (zamyka jego okno na cały ekran).</summary>
    public event EventHandler? Removed;

    /// <summary>Odznaczenie punktu (zamyka panel notatki).</summary>
    public ICommand ClearSelectionCommand { get; }

    /// <summary>Wielkości kropek (do przycisków w panelu punktu).</summary>
    public static IReadOnlyList<VolatilityMarkerSize> MarkerSizes { get; } = Enum.GetValues<VolatilityMarkerSize>();

    // =====================================================================
    // Punkty (kropki z notatkami)
    // =====================================================================

    public ObservableCollection<VolatilityMarkerItem> Markers { get; }

    /// <summary>Kropki dla kontrolki wykresu (nowa lista po każdej zmianie).</summary>
    public IReadOnlyList<ChartMarker> MarkerViews
    {
        get => _markerViews;
        private set => SetProperty(ref _markerViews, value);
    }

    /// <summary>Wybrany punkt – jego notatka w panelu na wykresie (null – panel ukryty).</summary>
    public VolatilityMarkerItem? SelectedMarker
    {
        get => _selectedMarker;
        set
        {
            if (SetProperty(ref _selectedMarker, value))
            {
                OnPropertyChanged(nameof(SelectedMarkerId));
                OnPropertyChanged(nameof(HasSelectedMarker));
            }
        }
    }

    public Guid? SelectedMarkerId => _selectedMarker?.Id;

    public bool HasSelectedMarker => _selectedMarker is not null;

    /// <summary>Nowa kropka (kolor i wielkość jak ostatnio dodana), od razu wybrana – do wpisania notatki.</summary>
    public void AddMarker(string expression, DateTimeOffset time, BarInterval interval)
    {
        var last = Markers.LastOrDefault()?.Config;
        var config = new VolatilityMarkerConfig
        {
            Expression = expression,
            Time = time,
            Interval = interval,
            Color = last?.Color ?? "#FFD54F",
            Size = last?.Size ?? VolatilityMarkerSize.Medium,
        };
        Config.Markers.Add(config);
        var item = new VolatilityMarkerItem(config, this);
        Markers.Add(item);
        SelectedMarker = item;
        OnMarkerChanged(redraw: true);
    }

    public void SelectMarker(Guid? id) => SelectedMarker = id is { } value ? Markers.FirstOrDefault(m => m.Id == value) : null;

    public void RemoveMarker(VolatilityMarkerItem item)
    {
        Config.Markers.Remove(item.Config);
        Markers.Remove(item);
        if (ReferenceEquals(SelectedMarker, item))
        {
            SelectedMarker = null;
        }

        OnMarkerChanged(redraw: true);
    }

    internal void OnMarkerChanged(bool redraw)
    {
        _save();
        if (redraw)
        {
            MarkerViews = [.. Markers.Select(m => m.ToChartMarker())];
        }
    }

    /// <summary>Dodaje serię (formułę), jeśli jeszcze jej nie ma na wykresie.</summary>
    public void AddSeries(string expression)
    {
        if (Series.Any(s => string.Equals(s.Expression, expression, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var used = Series.Select(s => s.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var color = VolatilitySeriesItem.Palette.FirstOrDefault(c => !used.Contains(c)) ?? VolatilitySeriesItem.Palette[Series.Count % VolatilitySeriesItem.Palette.Count];
        var config = new VolatilitySeriesConfig { Expression = expression, Color = color };
        Config.Series.Add(config);
        Series.Add(new VolatilitySeriesItem(config, this));
        AfterSeriesChanged();
    }

    public void RemoveSeries(VolatilitySeriesItem item)
    {
        Config.Series.Remove(item.Config);
        Series.Remove(item);
        AfterSeriesChanged();
    }

    private void AfterSeriesChanged()
    {
        OnPropertyChanged(nameof(CanIntraday));
        if (!CanIntraday && Config.Interval != BarInterval.Day)
        {
            Config.Interval = BarInterval.Day;
            OnPropertyChanged(nameof(IsIntraday));
            OnPropertyChanged(nameof(Interval));
        }

        Changed(reload: true);
    }

    internal void OnSeriesColorChanged() => Changed(reload: false);

    private void Changed(bool reload)
    {
        _save();
        if (reload)
        {
            _ = ReloadAsync();
        }
        else
        {
            Lines = [.. _lines.Select((l, i) => i < Series.Count ? l with { Color = VolatilitySeriesItem.ParseColor(Series[i].Color) } : l)];
        }
    }

    /// <summary>Wylicza serie z danych tabel analitycznych (w tle) i ogranicza je do zakresu czasu.</summary>
    public async Task ReloadAsync()
    {
        var version = ++_loadVersion;
        var items = Series.ToList();
        if (items.Count == 0)
        {
            Lines = [];
            EmptyText = "Przeciągnij tu serię z listy po lewej (indeks albo formułę)";
            return;
        }

        var formulas = items.Select(s => (Item: s, Formula: SeriesFormula.TryParse(s.Expression, out var error), Error: error)).ToList();
        var symbols = formulas.Where(f => f.Formula is not null).SelectMany(f => f.Formula!.Symbols).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var interval = Config.Interval;
        var range = Config.Range;

        IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>> data;
        try
        {
            data = await _load(symbols, interval);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                Lines = [];
                EmptyText = $"Błąd odczytu danych: {ex.Message}";
            }

            return;
        }

        var lines = await Task.Run(() =>
        {
            var evaluated = formulas
                .Select(f => (f.Item, Points: f.Formula?.Evaluate(data) ?? []))
                .ToList();
            var newest = evaluated.SelectMany(e => e.Points).Select(p => p.Time).DefaultIfEmpty().Max();
            var from = range switch
            {
                VolatilityRange.Month1 => newest.AddMonths(-1),
                VolatilityRange.Month3 => newest.AddMonths(-3),
                VolatilityRange.Month6 => newest.AddMonths(-6),
                VolatilityRange.Year1 => newest.AddYears(-1),
                VolatilityRange.Year5 => newest.AddYears(-5),
                _ => DateTimeOffset.MinValue,
            };
            return evaluated
                .Select(e => new SeriesLine(e.Item.Expression, VolatilitySeriesItem.ParseColor(e.Item.Color),
                    [.. e.Points.Where(p => p.Time >= from)]))
                .ToList();
        });

        if (version != _loadVersion)
        {
            return;
        }

        var missing = symbols.Where(s => !data.TryGetValue(s, out var points) || points.Count == 0).Order().ToList();
        Lines = lines;
        EmptyText = missing.Count > 0
            ? $"Brak danych {string.Join(", ", missing)} ({interval.DisplayName()}) – pobierają się w tle po połączeniu z IB"
            : "Brak wspólnych dat serii";
    }
}
