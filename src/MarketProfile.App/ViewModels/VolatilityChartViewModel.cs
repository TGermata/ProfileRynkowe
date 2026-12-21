using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>Pole siatki zakładki „Analizy”: puste albo z wykresem.</summary>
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

/// <summary>Wskaźnik na podwykresie (chip w drugim wierszu paska): rodzaj, seria/formuła, okres, kolor, styl.</summary>
public sealed class VolatilityIndicatorItem : ObservableObject
{
    private readonly VolatilityChartViewModel _chart;

    public VolatilityIndicatorItem(VolatilityIndicatorConfig config, VolatilityChartViewModel chart)
    {
        Config = config;
        _chart = chart;
        RemoveCommand = new RelayCommand(() => _chart.RemoveIndicator(this));
        SetColorCommand = new RelayCommand(p =>
        {
            if (p is string color && color != Config.Color)
            {
                Config.Color = color;
                OnPropertyChanged(nameof(Brush));
                _chart.OnIndicatorColorChanged();
            }
        });
    }

    public VolatilityIndicatorConfig Config { get; }

    /// <summary>Nazwa, np. „RSI(14) VIX” (także w legendzie podwykresu).</summary>
    public string Label => SeriesIndicators.Label(Config.Kind, Config.Expression, Config.Period) +
        (Config.Style == VolatilityIndicatorStyle.Area ? " ▨" : string.Empty);

    public Brush Brush => ColorUtil.ToBrush(Config.Color);

    public ICommand RemoveCommand { get; }
    public ICommand SetColorCommand { get; }
}

/// <summary>
/// Linia użytkownika (pionowa albo pozioma): kolor, grubość, rodzaj, krycie i notatka – zmiany zapisywane od razu.
/// Ten sam panel szczegółów obsługuje oba rodzaje.
/// </summary>
public abstract class VolatilityLineItem : ObservableObject
{
    private protected readonly VolatilityChartViewModel Chart;

    protected VolatilityLineItem(VolatilityLineConfig config, VolatilityChartViewModel chart)
    {
        LineConfig = config;
        Chart = chart;
        SetColorCommand = new RelayCommand(p =>
        {
            if (p is string color && color != LineConfig.Color)
            {
                LineConfig.Color = color;
                Changed(nameof(Brush));
            }
        });
        SetThicknessCommand = new RelayCommand(p =>
        {
            var thickness = p switch
            {
                int value => value,
                string text when int.TryParse(text, out var parsed) => parsed,
                _ => LineConfig.Thickness,
            };
            thickness = Math.Clamp(thickness, 1, 4);
            if (thickness != LineConfig.Thickness)
            {
                LineConfig.Thickness = thickness;
                Changed(nameof(Thickness));
            }
        });
        SetStyleCommand = new RelayCommand(p =>
        {
            var style = p switch
            {
                VolatilityLineStyle value => value,
                string text when Enum.TryParse<VolatilityLineStyle>(text, out var parsed) => parsed,
                _ => LineConfig.Style,
            };
            if (style != LineConfig.Style)
            {
                LineConfig.Style = style;
                Changed(nameof(Style));
            }
        });
        DeleteCommand = new RelayCommand(() => Chart.RemoveLine(this));
    }

    public VolatilityLineConfig LineConfig { get; }

    public Guid Id => LineConfig.Id;

    /// <summary>Notatka linii (widoczna po wybraniu linii).</summary>
    public string Note
    {
        get => LineConfig.Note;
        set
        {
            if (LineConfig.Note != value)
            {
                LineConfig.Note = value ?? string.Empty;
                OnPropertyChanged();
                Chart.OnLineChanged(redraw: false);
            }
        }
    }

    public int Thickness => LineConfig.Thickness;

    public VolatilityLineStyle Style => LineConfig.Style;

    /// <summary>Krycie w % (10–100) – suwak w panelu linii.</summary>
    public double Opacity
    {
        get => LineConfig.Opacity;
        set
        {
            var opacity = (int)Math.Clamp(Math.Round(value), 10, 100);
            if (opacity != LineConfig.Opacity)
            {
                LineConfig.Opacity = opacity;
                Changed(nameof(Opacity));
                OnPropertyChanged(nameof(OpacityText));
            }
        }
    }

    public string OpacityText => $"{LineConfig.Opacity} %";

    public Brush Brush => ColorUtil.ToBrush(LineConfig.Color);

    /// <summary>Opis w panelu: rodzaj i położenie linii.</summary>
    public abstract string Header { get; }

    public ICommand SetColorCommand { get; }
    public ICommand SetThicknessCommand { get; }
    public ICommand SetStyleCommand { get; }
    public ICommand DeleteCommand { get; }

    /// <summary>Kolor do rysowania – z kryciem w kanale alfa.</summary>
    protected Color DrawColor
    {
        get
        {
            var color = VolatilitySeriesItem.ParseColor(LineConfig.Color);
            return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(LineConfig.Opacity, 10, 100) / 100.0), color.R, color.G, color.B);
        }
    }

    private void Changed(string property)
    {
        OnPropertyChanged(property);
        Chart.OnLineChanged(redraw: true);
    }

    internal void RefreshHeader() => OnPropertyChanged(nameof(Header));
}

/// <summary>Pionowa linia (znacznik czasu).</summary>
public sealed class VolatilityTimeLineItem(VolatilityTimeLineConfig config, VolatilityChartViewModel chart) : VolatilityLineItem(config, chart)
{
    public VolatilityTimeLineConfig Config { get; } = config;

    /// <summary>Opis linii: data (godzina – dla linii z wykresu 30 min).</summary>
    public override string Header =>
        $"Linia pionowa · {CandleDateAxis.FormatDate(Config.Time, Config.Interval, Instrument.AnalysisIndices[0].Instrument.TimeZone)}";

    public ChartTimeLine ToChartTimeLine() => new(Config.Id, Config.Time, Config.Interval, DrawColor, Config.Thickness, Config.Style);
}

/// <summary>Pozioma linia na wykresie albo podwykresie.</summary>
public sealed class VolatilityPriceLineItem(VolatilityPriceLineConfig config, VolatilityChartViewModel chart) : VolatilityLineItem(config, chart)
{
    public VolatilityPriceLineConfig Config { get; } = config;

    public override string Header =>
        $"Linia pozioma · {Config.Value.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture)}" +
        (Config.Pane == VolatilityPane.Sub ? " (podwykres)" : Config.Mode == VolatilityAxisMode.Normalized ? " %" : string.Empty);

    public ChartPriceLine ToChartPriceLine() =>
        new(Config.Id, Config.Pane == VolatilityPane.Sub, Config.Value, DrawColor, Config.Thickness, Config.Style);
}

/// <summary>
/// Wykres zakładki „Analizy”: serie (formuły), interwał D / 30 min, zakres czasu i tryb osi (wspólna / %).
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
    private readonly Func<IEnumerable<string>> _expressionOptions;
    private IReadOnlyList<SeriesLine> _subLines = [];
    private IReadOnlyList<double> _subLevels = [];
    private IReadOnlyList<ChartTimeLine> _timeLineViews = [];
    private IReadOnlyList<ChartPriceLine> _priceLineViews = [];
    private VolatilityLineItem? _selectedLine;
    private IndicatorKind _newIndicatorKind = IndicatorKind.Rsi;
    private string _newIndicatorExpression = "VIX";
    private int _newIndicatorPeriod = 14;
    private bool _newIndicatorArea;
    private string? _newIndicatorError;

    public VolatilityChartViewModel(VolatilityChartConfig config,
        Func<IReadOnlySet<string>, BarInterval, Task<IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>>>> load,
        Action save, Action<VolatilityChartViewModel> remove, Func<IEnumerable<string>> expressionOptions)
    {
        Config = config;
        _load = load;
        _save = save;
        _expressionOptions = expressionOptions;
        Series = [.. config.Series.Select(s => new VolatilitySeriesItem(s, this))];
        Markers = [.. config.Markers.Select(m => new VolatilityMarkerItem(m, this))];
        _markerViews = [.. Markers.Select(m => m.ToChartMarker())];
        Indicators = [.. config.SubChart.Indicators.Select(i => new VolatilityIndicatorItem(i, this))];
        TimeLines = [.. config.TimeLines.Select(t => new VolatilityTimeLineItem(t, this))];
        PriceLines = [.. config.PriceLines.Select(p => new VolatilityPriceLineItem(p, this))];
        RefreshLineViews();
        _subLevels = ParseLevels(config.SubChart.Levels);
        ClearSelectionCommand = new RelayCommand(() =>
        {
            SelectedMarker = null;
            SelectedLine = null;
        });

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
    public bool CanIntraday => Series.Select(s => s.Expression).Concat(Indicators.Select(i => i.Config.Expression))
        .All(expression => SeriesFormula.TryParse(expression, out _) is { } f &&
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
                RefreshLineViews(); // linie poziome panelu głównego – tylko z bieżącego trybu osi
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
                if (value is not null)
                {
                    SelectedLine = null; // jeden panel szczegółów naraz
                }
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

    // =====================================================================
    // Linie użytkownika: pionowe (znaczniki czasu) i poziome (wykres / podwykres)
    // =====================================================================

    public ObservableCollection<VolatilityTimeLineItem> TimeLines { get; }

    public ObservableCollection<VolatilityPriceLineItem> PriceLines { get; }

    /// <summary>Linie pionowe dla kontrolki wykresu (nowa lista po każdej zmianie).</summary>
    public IReadOnlyList<ChartTimeLine> TimeLineViews
    {
        get => _timeLineViews;
        private set => SetProperty(ref _timeLineViews, value);
    }

    /// <summary>Linie poziome dla kontrolki: podwykres – wszystkie, wykres główny – tylko z bieżącego trybu osi.</summary>
    public IReadOnlyList<ChartPriceLine> PriceLineViews
    {
        get => _priceLineViews;
        private set => SetProperty(ref _priceLineViews, value);
    }

    /// <summary>Wybrana linia (pionowa albo pozioma) – jej panel szczegółów; null – panel ukryty.</summary>
    public VolatilityLineItem? SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (SetProperty(ref _selectedLine, value))
            {
                OnPropertyChanged(nameof(SelectedTimeLineId));
                OnPropertyChanged(nameof(SelectedPriceLineId));
                OnPropertyChanged(nameof(HasSelectedLine));
                if (value is not null)
                {
                    SelectedMarker = null;
                }
            }
        }
    }

    public Guid? SelectedTimeLineId => (_selectedLine as VolatilityTimeLineItem)?.Id;

    public Guid? SelectedPriceLineId => (_selectedLine as VolatilityPriceLineItem)?.Id;

    public bool HasSelectedLine => _selectedLine is not null;

    /// <summary>Grubości i rodzaje linii do przycisków w panelu linii.</summary>
    public static IReadOnlyList<int> LineThicknesses { get; } = [1, 2, 3, 4];

    public static IReadOnlyList<VolatilityLineStyle> LineStyles { get; } = Enum.GetValues<VolatilityLineStyle>();

    /// <summary>Nowa linia pionowa (wygląd jak ostatnio dodanej), od razu wybrana. Ta sama chwila drugi raz – wybór istniejącej.</summary>
    public void AddTimeLine(DateTimeOffset time, BarInterval interval)
    {
        if (TimeLines.FirstOrDefault(t => t.Config.Time == time && t.Config.Interval == interval) is { } existing)
        {
            SelectedLine = existing;
            return;
        }

        var config = new VolatilityTimeLineConfig { Time = time, Interval = interval };
        if (TimeLines.LastOrDefault() is { } last)
        {
            config.CopyAppearanceFrom(last.Config);
        }

        AddTimeLine(config);
    }

    private void AddTimeLine(VolatilityTimeLineConfig config)
    {
        Config.TimeLines.Add(config);
        var item = new VolatilityTimeLineItem(config, this);
        TimeLines.Add(item);
        SelectedLine = item;
        OnLineChanged(redraw: true);
    }

    /// <summary>Nowa linia pozioma na wartości (wygląd jak ostatnio dodanej), od razu wybrana.</summary>
    public void AddPriceLine(bool sub, double value)
    {
        var config = new VolatilityPriceLineConfig
        {
            Pane = sub ? VolatilityPane.Sub : VolatilityPane.Main,
            Value = value,
            Mode = sub ? SubMode : Config.Mode,
            Color = "#90A4AE",
        };
        if (PriceLines.LastOrDefault() is { } last)
        {
            config.CopyAppearanceFrom(last.Config);
        }

        AddPriceLine(config);
    }

    private void AddPriceLine(VolatilityPriceLineConfig config)
    {
        Config.PriceLines.Add(config);
        var item = new VolatilityPriceLineItem(config, this);
        PriceLines.Add(item);
        SelectedLine = item;
        OnLineChanged(redraw: true);
    }

    /// <summary>Przeciągnięcie linii: przesunięcie albo (Ctrl / menu „Kopiuj”) kopia z wyglądem oryginału, bez notatki.</summary>
    public void ChangeLine(ChartItemKind kind, Guid id, DateTimeOffset time, double value, bool copy)
    {
        if (kind == ChartItemKind.TimeLine && TimeLines.FirstOrDefault(t => t.Id == id) is { } timeLine)
        {
            if (copy)
            {
                var config = new VolatilityTimeLineConfig { Time = time, Interval = Config.Interval };
                config.CopyAppearanceFrom(timeLine.Config);
                AddTimeLine(config);
                return;
            }

            timeLine.Config.Time = time;
            timeLine.Config.Interval = Config.Interval;
            timeLine.RefreshHeader();
            SelectedLine = timeLine;
            OnLineChanged(redraw: true);
        }
        else if (kind == ChartItemKind.PriceLine && PriceLines.FirstOrDefault(p => p.Id == id) is { } priceLine)
        {
            if (copy)
            {
                var config = new VolatilityPriceLineConfig { Pane = priceLine.Config.Pane, Mode = priceLine.Config.Mode, Value = value };
                config.CopyAppearanceFrom(priceLine.Config);
                AddPriceLine(config);
                return;
            }

            priceLine.Config.Value = value;
            priceLine.RefreshHeader();
            SelectedLine = priceLine;
            OnLineChanged(redraw: true);
        }
    }

    public void SelectLine(ChartItemKind kind, Guid? id) => SelectedLine = id is not { } value ? null
        : kind == ChartItemKind.TimeLine ? TimeLines.FirstOrDefault(t => t.Id == value)
        : PriceLines.FirstOrDefault(p => p.Id == value);

    /// <summary>„Usuń” z menu podręcznego: kropka albo linia.</summary>
    public void Delete(ChartItemKind kind, Guid id)
    {
        switch (kind)
        {
            case ChartItemKind.Marker when Markers.FirstOrDefault(m => m.Id == id) is { } marker:
                RemoveMarker(marker);
                break;
            case ChartItemKind.TimeLine when TimeLines.FirstOrDefault(t => t.Id == id) is { } timeLine:
                RemoveLine(timeLine);
                break;
            case ChartItemKind.PriceLine when PriceLines.FirstOrDefault(p => p.Id == id) is { } priceLine:
                RemoveLine(priceLine);
                break;
        }
    }

    public void RemoveLine(VolatilityLineItem item)
    {
        switch (item)
        {
            case VolatilityTimeLineItem timeLine:
                Config.TimeLines.Remove(timeLine.Config);
                TimeLines.Remove(timeLine);
                break;
            case VolatilityPriceLineItem priceLine:
                Config.PriceLines.Remove(priceLine.Config);
                PriceLines.Remove(priceLine);
                break;
        }

        if (ReferenceEquals(SelectedLine, item))
        {
            SelectedLine = null;
        }

        OnLineChanged(redraw: true);
    }

    internal void OnLineChanged(bool redraw)
    {
        _save();
        if (redraw)
        {
            RefreshLineViews();
        }
    }

    private void RefreshLineViews()
    {
        TimeLineViews = [.. TimeLines.Select(t => t.ToChartTimeLine())];
        PriceLineViews = [.. PriceLines
            .Where(p => p.Config.Mode == (p.Config.Pane == VolatilityPane.Sub ? SubMode : Config.Mode))
            .Select(p => p.ToChartPriceLine())];
    }

    // =====================================================================
    // Podwykres ze wskaźnikami
    // =====================================================================

    /// <summary>Podwykres pod wykresem głównym (opcja wykresu).</summary>
    public bool ShowSubChart
    {
        get => Config.SubChart.Visible;
        set
        {
            if (Config.SubChart.Visible != value)
            {
                Config.SubChart.Visible = value;
                OnPropertyChanged();
                _save();
            }
        }
    }

    /// <summary>Podwykres w % zmiany od pierwszego widocznego punktu (przełącznik „%” w wierszu podwykresu).</summary>
    public bool IsSubNormalized
    {
        get => Config.SubChart.Normalized;
        set
        {
            if (Config.SubChart.Normalized != value)
            {
                Config.SubChart.Normalized = value;
                OnPropertyChanged();
                _save();
                RefreshLineViews(); // linie poziome podwykresu – tylko z bieżącego trybu osi podwykresu
            }
        }
    }

    private VolatilityAxisMode SubMode => Config.SubChart.Normalized ? VolatilityAxisMode.Normalized : VolatilityAxisMode.Common;

    /// <summary>Wysokość podwykresu w % (granica paneli przeciągana myszą).</summary>
    public double SubHeightPercent
    {
        get => Config.SubChart.HeightPercent;
        set
        {
            value = Math.Clamp(Math.Round(value), 15, 70);
            if (Config.SubChart.HeightPercent != value)
            {
                Config.SubChart.HeightPercent = value;
                OnPropertyChanged();
                _save();
            }
        }
    }

    /// <summary>Poziomy odniesienia jako tekst, np. „30; 70”.</summary>
    public string SubLevelsText
    {
        get => Config.SubChart.Levels;
        set
        {
            value ??= string.Empty;
            if (Config.SubChart.Levels != value)
            {
                Config.SubChart.Levels = value;
                OnPropertyChanged();
                SubLevels = ParseLevels(value);
                _save();
            }
        }
    }

    public IReadOnlyList<double> SubLevels
    {
        get => _subLevels;
        private set => SetProperty(ref _subLevels, value);
    }

    /// <summary>Liczby rozdzielone średnikiem albo spacją (przecinek – część dziesiętna); błędne pomijane.</summary>
    internal static IReadOnlyList<double> ParseLevels(string text) =>
        [.. text.Split([';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.TryParse(part.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : double.NaN)
            .Where(double.IsFinite)];

    public ObservableCollection<VolatilityIndicatorItem> Indicators { get; }

    public IReadOnlyList<SeriesLine> SubLines
    {
        get => _subLines;
        private set => SetProperty(ref _subLines, value);
    }

    /// <summary>Rodzaje wskaźników do wyboru (wartość – opis).</summary>
    public static IReadOnlyList<KeyValuePair<IndicatorKind, string>> IndicatorKinds { get; } =
    [
        new(IndicatorKind.Formula, "Seria / formuła (np. spread VIX3M-VIX)"),
        new(IndicatorKind.Sma, "SMA – średnia prosta"),
        new(IndicatorKind.Ema, "EMA – średnia wykładnicza"),
        new(IndicatorKind.ZScore, "Z-score – odchylenie od średniej w σ"),
        new(IndicatorKind.Percentile, "Percentyl z N okresów"),
        new(IndicatorKind.Rsi, "RSI"),
        new(IndicatorKind.Roc, "ROC – zmiana % z N okresów"),
    ];

    /// <summary>Serie do wyboru we wskaźniku: serie wykresu, indeksy i formuły z panelu (można też wpisać formułę).</summary>
    public IReadOnlyList<string> ExpressionOptions =>
        [.. Series.Select(s => s.Expression).Concat(_expressionOptions()).Distinct(StringComparer.OrdinalIgnoreCase)];

    public IndicatorKind NewIndicatorKind
    {
        get => _newIndicatorKind;
        set
        {
            if (SetProperty(ref _newIndicatorKind, value))
            {
                OnPropertyChanged(nameof(NewIndicatorHasPeriod));
            }
        }
    }

    public bool NewIndicatorHasPeriod => SeriesIndicators.HasPeriod(_newIndicatorKind);

    public string NewIndicatorExpression
    {
        get => _newIndicatorExpression;
        set => SetProperty(ref _newIndicatorExpression, value ?? string.Empty);
    }

    public int NewIndicatorPeriod
    {
        get => _newIndicatorPeriod;
        set => SetProperty(ref _newIndicatorPeriod, Math.Clamp(value, 1, 1000));
    }

    /// <summary>Styl „obszar od 0” (zielone powyżej, czerwone poniżej).</summary>
    public bool NewIndicatorArea
    {
        get => _newIndicatorArea;
        set => SetProperty(ref _newIndicatorArea, value);
    }

    public string? NewIndicatorError
    {
        get => _newIndicatorError;
        private set => SetProperty(ref _newIndicatorError, value);
    }

    /// <summary>
    /// Przed otwarciem okna „Dodaj wskaźnik” (stan otwarcia ma widok – ten sam wykres bywa w siatce i na całym ekranie):
    /// czyści błąd, odświeża listę serii, opcjonalnie wpisuje serię (upuszczoną na podwykres).
    /// </summary>
    public void PrepareIndicatorPopup(string? expression = null)
    {
        NewIndicatorError = null;
        OnPropertyChanged(nameof(ExpressionOptions));
        if (!string.IsNullOrWhiteSpace(expression))
        {
            NewIndicatorExpression = expression;
        }
    }

    /// <summary>Dodaje wskaźnik z pól okna; false – błąd formuły (w <see cref="NewIndicatorError"/>), okno zostaje.</summary>
    public bool TryAddIndicatorFromPopup()
    {
        if (SeriesFormula.TryParse(NewIndicatorExpression, out var error) is not { } formula)
        {
            NewIndicatorError = error;
            return false;
        }

        AddIndicator(NewIndicatorKind, formula.Text, NewIndicatorPeriod,
            NewIndicatorArea ? VolatilityIndicatorStyle.Area : VolatilityIndicatorStyle.Line);
        NewIndicatorError = null;
        return true;
    }

    /// <summary>Seria z listy upuszczona na podwykres – od razu wskaźnik „Seria” (bez okna; pola okna bez zmian).</summary>
    public void AddSeriesIndicator(string expression)
    {
        if (SeriesFormula.TryParse(expression, out _) is { } formula)
        {
            AddIndicator(IndicatorKind.Formula, formula.Text, NewIndicatorPeriod, VolatilityIndicatorStyle.Line);
        }
    }

    /// <summary>Nowy wskaźnik na podwykresie (włącza podwykres; puste poziomy – domyślne dla rodzaju).</summary>
    public void AddIndicator(IndicatorKind kind, string expression, int period, VolatilityIndicatorStyle style)
    {
        var used = Indicators.Select(i => i.Config.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var palette = VolatilitySeriesItem.Palette;
        var config = new VolatilityIndicatorConfig
        {
            Kind = kind,
            Expression = expression,
            Period = SeriesIndicators.HasPeriod(kind) ? period : 0,
            Style = style,
            Color = palette.FirstOrDefault(c => !used.Contains(c)) ?? palette[Indicators.Count % palette.Count],
        };
        Config.SubChart.Indicators.Add(config);
        Indicators.Add(new VolatilityIndicatorItem(config, this));
        if (string.IsNullOrWhiteSpace(SubLevelsText))
        {
            IReadOnlyList<double> levels = style == VolatilityIndicatorStyle.Area ? [0] : SeriesIndicators.DefaultLevels(kind);
            SubLevelsText = string.Join("; ", levels.Select(l => l.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        }

        ShowSubChart = true;
        AfterSeriesChanged();
    }

    public void RemoveIndicator(VolatilityIndicatorItem item)
    {
        Config.SubChart.Indicators.Remove(item.Config);
        Indicators.Remove(item);
        AfterSeriesChanged();
    }

    internal void OnIndicatorColorChanged()
    {
        _save();
        SubLines = [.. _subLines.Select((l, i) => i < Indicators.Count ? l with { Color = VolatilitySeriesItem.ParseColor(Indicators[i].Config.Color) } : l)];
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
        var indicators = Indicators.Select(i => i.Config).ToList();
        if (items.Count == 0)
        {
            Lines = [];
            SubLines = [];
            EmptyText = "Przeciągnij tu serię z listy po lewej (indeks albo formułę)";
            return;
        }

        var formulas = items.Select(s => (Item: s, Formula: SeriesFormula.TryParse(s.Expression, out var error), Error: error)).ToList();
        var indicatorFormulas = indicators.Select(i => (Config: i, Formula: SeriesFormula.TryParse(i.Expression, out _))).ToList();
        var symbols = formulas.Where(f => f.Formula is not null).SelectMany(f => f.Formula!.Symbols)
            .Concat(indicatorFormulas.Where(f => f.Formula is not null).SelectMany(f => f.Formula!.Symbols))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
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
                SubLines = [];
                EmptyText = $"Błąd odczytu danych: {ex.Message}";
            }

            return;
        }

        var (lines, subLines) = await Task.Run(() =>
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
            var main = evaluated
                .Select(e => new SeriesLine(e.Item.Expression, VolatilitySeriesItem.ParseColor(e.Item.Color),
                    [.. e.Points.Where(p => p.Time >= from)]))
                .ToList();

            // Wskaźnik liczony na pełnej historii (rozgrzanie okresu), potem przycięty do zakresu wykresu.
            var sub = indicatorFormulas
                .Select(f =>
                {
                    var points = SeriesIndicators.Compute(f.Config.Kind, f.Formula?.Evaluate(data) ?? [], f.Config.Period);
                    return new SeriesLine(SeriesIndicators.Label(f.Config.Kind, f.Config.Expression, f.Config.Period),
                        VolatilitySeriesItem.ParseColor(f.Config.Color), [.. points.Where(p => p.Time >= from)],
                        f.Config.Style == VolatilityIndicatorStyle.Area);
                })
                .ToList();
            return (main, sub);
        });

        if (version != _loadVersion)
        {
            return;
        }

        var missing = symbols.Where(s => !data.TryGetValue(s, out var points) || points.Count == 0).Order().ToList();
        Lines = lines;
        SubLines = subLines;
        EmptyText = missing.Count > 0
            ? $"Brak danych {string.Join(", ", missing)} ({interval.DisplayName()}) – pobierają się w tle po połączeniu z IB"
            : "Brak wspólnych dat serii";
    }
}
