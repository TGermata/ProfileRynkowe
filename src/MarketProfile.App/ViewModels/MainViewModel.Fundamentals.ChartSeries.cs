using System.Windows.Input;
using System.Windows.Media;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core.Fundamentals;
using MarketProfile.Core.Volatility;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty” → „Spółki”: jeden wykres z prawej. Pokazuje wskaźnik kliknięty w tabeli „Wskaźniki” (cała
/// historia z <see cref="FundamentalSeries"/>) albo kolumnę kliknięta w nagłówku tabeli „Kwartały”; domyślnie przychody
/// i zysk netto. Wybór dotyczy każdej spółki i jest zapamiętany w ustawieniach.
/// </summary>
public sealed partial class MainViewModel
{
    private const string RatioKeyPrefix = "ratio:";
    private const string QuarterKeyPrefix = "quarter:";
    private const double Billion = 1e9;

    private static readonly Color ChartBlue = Color.FromRgb(0x4F, 0x9D, 0xE0);
    private static readonly Color ChartGreen = Color.FromRgb(0x30, 0xC0, 0x70);

    /// <summary>Kolumny tabeli „Kwartały” (klucz = nazwa właściwości wiersza) → nazwa serii i wartość (skala jak w tabeli).</summary>
    private static readonly Dictionary<string, (string Name, Func<QuarterRow, double?> Value)> QuarterSeries = new()
    {
        ["Revenue"] = ("Przychody (kw., mld USD)", q => q.Revenue / Billion),
        ["RevenueYoY"] = ("Przychody r/r (%)", q => q.RevenueYoY * 100),
        ["GrossMargin"] = ("Marża brutto kwartału (%)", q => q.GrossMargin * 100),
        ["OperatingMargin"] = ("Marża operacyjna kwartału (%)", q => q.OperatingMargin * 100),
        ["NetMargin"] = ("Marża netto kwartału (%)", q => q.NetMargin * 100),
        ["NetIncome"] = ("Zysk netto (kw., mld USD)", q => q.NetIncome / Billion),
        ["Eps"] = ("EPS (kw., USD)", q => q.Eps),
        ["EpsYoY"] = ("EPS r/r (%)", q => q.EpsYoY * 100),
        ["EpsTtm"] = ("EPS TTM (USD)", q => q.EpsTtm),
        ["FreeCashFlow"] = ("FCF (kw., mld USD)", q => q.FreeCashFlow / Billion),
        ["Price"] = ("Cena (koniec kwartału, USD)", q => q.Price),
        ["Pe"] = ("P/E", q => q.Pe),
    };

    private string _fundamentalsChartTitle = "Przychody i zysk netto";
    private string _fundamentalsChartEmptyText = string.Empty;
    private FundamentalsRatioView? _selectedFundamentalsRatio;
    private ICommand? _selectFundamentalsChartSeriesCommand;
    private ICommand? _resetFundamentalsChartCommand;

    /// <summary>Nazwa serii na wykresie z prawej.</summary>
    public string FundamentalsChartTitle
    {
        get => _fundamentalsChartTitle;
        private set => SetProperty(ref _fundamentalsChartTitle, value);
    }

    public string FundamentalsChartEmptyText
    {
        get => _fundamentalsChartEmptyText;
        private set => SetProperty(ref _fundamentalsChartEmptyText, value);
    }

    /// <summary>Wybrano serię inną niż domyślna (przycisk „↺”).</summary>
    public bool IsFundamentalsChartCustom => _settings.Fundamentals.ChartSeries.Length > 0;

    /// <summary>Zaznaczony wiersz tabeli „Wskaźniki” – kliknięcie pokazuje wskaźnik na wykresie.</summary>
    public FundamentalsRatioView? SelectedFundamentalsRatio
    {
        get => _selectedFundamentalsRatio;
        set
        {
            if (SetProperty(ref _selectedFundamentalsRatio, value) && value is not null)
            {
                SelectFundamentalsChartSeries(RatioKeyPrefix + value.Symbol);
            }
        }
    }

    /// <summary>Pokazuje serię o kluczu „ratio:SYMBOL” albo „quarter:Właściwość” (np. z nagłówka kolumny kwartałów).</summary>
    public ICommand SelectFundamentalsChartSeriesCommand => _selectFundamentalsChartSeriesCommand ??=
        new RelayCommand(p => SelectFundamentalsChartSeries(p as string ?? string.Empty));

    public ICommand ResetFundamentalsChartCommand => _resetFundamentalsChartCommand ??= new RelayCommand(() =>
    {
        _selectedFundamentalsRatio = null;
        OnPropertyChanged(nameof(SelectedFundamentalsRatio));
        SelectFundamentalsChartSeries(string.Empty);
    });

    /// <summary>Kolumna tabeli kwartałów (nazwa właściwości) – czy można ją pokazać na wykresie.</summary>
    public static bool IsQuarterChartColumn(string property) => QuarterSeries.ContainsKey(property);

    private void SelectFundamentalsChartSeries(string key)
    {
        if (key != _settings.Fundamentals.ChartSeries)
        {
            SaveFundamentalsSettings(_settings.Fundamentals with { ChartSeries = key });
            OnPropertyChanged(nameof(IsFundamentalsChartCustom));
        }

        if (!key.StartsWith(RatioKeyPrefix, StringComparison.Ordinal) && _selectedFundamentalsRatio is not null)
        {
            _selectedFundamentalsRatio = null;
            OnPropertyChanged(nameof(SelectedFundamentalsRatio));
        }

        FundamentalsPriceChart = false; // z widoku ceny – na wykres serii
        UpdateFundamentalsChart();
    }

    /// <summary>Linie wykresu z prawej dla wybranej spółki i serii.</summary>
    private void UpdateFundamentalsChart()
    {
        var key = _settings.Fundamentals.ChartSeries;
        var row = _selectedFundamentalsCompany;

        if (key.StartsWith(RatioKeyPrefix, StringComparison.Ordinal) &&
            FundamentalSeries.Find(key[RatioKeyPrefix.Length..]) is { } definition)
        {
            FundamentalsChartTitle = definition.Name;
            FundamentalsLines = row is null
                ? []
                : [new SeriesLine(definition.Name, ChartBlue, FundamentalSeries.Points(definition, row.Series, row.PriceAt))];
            FundamentalsChartEmptyText = $"Brak danych dla „{definition.Name}” – spółka nie podaje w raportach potrzebnych pozycji";
            ReselectRatioRow(definition.Symbol);
            return;
        }

        if (key.StartsWith(QuarterKeyPrefix, StringComparison.Ordinal) &&
            QuarterSeries.TryGetValue(key[QuarterKeyPrefix.Length..], out var column))
        {
            FundamentalsChartTitle = column.Name;
            FundamentalsLines = row is null ? [] : [new SeriesLine(column.Name, ChartBlue, QuarterPoints(row, column.Value))];
            FundamentalsChartEmptyText = $"Brak danych dla „{column.Name}”";
            return;
        }

        FundamentalsChartTitle = "Przychody i zysk netto";
        FundamentalsChartEmptyText = "Brak danych kwartalnych – dodaj spółkę i kliknij „Odśwież”";
        FundamentalsLines = row is null
            ? []
            :
            [
                new SeriesLine("Przychody (mld USD)", ChartBlue, QuarterPoints(row, q => q.Revenue / Billion)),
                new SeriesLine("Zysk netto (mld USD)", ChartGreen, QuarterPoints(row, q => q.NetIncome / Billion)),
            ];
    }

    /// <summary>Punkty z całej historii kwartałów spółki (od najstarszego), z datą końca kwartału obrachunkowego.</summary>
    private static IReadOnlyList<SeriesPoint> QuarterPoints(FundamentalsCompanyRow row, Func<QuarterRow, double?> value) =>
    [
        .. FundamentalAnalysis.Quarters(row.Series, row.PriceAt, count: int.MaxValue)
            .Reverse()
            .Select(q => (q.End, Value: value(q)))
            .Where(v => v.Value is { } x && double.IsFinite(x))
            .Select(v => new SeriesPoint(new DateTimeOffset(v.End.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), v.Value!.Value)),
    ];

    /// <summary>Po zmianie spółki tabela wskaźników jest nowa – zaznacz wiersz pokazanego wskaźnika.</summary>
    private void ReselectRatioRow(string symbol)
    {
        if (_selectedFundamentalsRatio?.Symbol == symbol && FundamentalsRatios.Contains(_selectedFundamentalsRatio))
        {
            return;
        }

        _selectedFundamentalsRatio = FundamentalsRatios.FirstOrDefault(r => r.Symbol == symbol);
        OnPropertyChanged(nameof(SelectedFundamentalsRatio));
    }
}
