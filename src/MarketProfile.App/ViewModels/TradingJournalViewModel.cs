using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>To, czego dziennik potrzebuje od aplikacji.</summary>
public interface ITradingJournalHost
{
    string Symbol { get; }
    TradingStore Store { get; }

    /// <summary>Zasady rachunku instrumentu; null – nieznana wartość punktu.</summary>
    TradingRules? Rules { get; }
    TimeZoneInfo Zone { get; }
    bool InCurrency { get; }

    /// <summary>Bieżąca sesja: nazwa, kapitał i zapis w bazie (null – jeszcze bez zdarzeń).</summary>
    (string Name, decimal InitialCapital, long? Id)? Current { get; }

    /// <summary>Analiza na danych i ustawieniach z tej chwili; wynik wywołuje się poza wątkiem okna.</summary>
    Func<TradeAnalyzer> AnalyzerFactory();

    void ShowOnChart(JournalTrade trade, string sessionName);
}

/// <summary>
/// Podzakładka „Handel”: transakcje wybranej sesji, statystyki, krzywa kapitału i wpisy użytkownika. Tylko czyta konto – wybór innej sesji
/// do przejrzenia nie przełącza konta. Brakujące wyliczenia (kontekst TPO, MAE / MFE) powstają w tle i zostają w bazie.
/// </summary>
public sealed class TradingJournalViewModel : ObservableObject
{
    /// <summary>Poniżej tylu transakcji wynik grupy to głównie przypadek.</summary>
    private const int SmallGroup = 20;

    private readonly ITradingJournalHost _host;
    private readonly HashSet<long> _withoutData = []; // brak danych rynku – nie próbujemy w kółko
    private IReadOnlyList<JournalTrade> _trades = [];
    private IReadOnlyList<JournalSession> _sessions = [];
    private JournalSession? _selectedSession;
    private bool _followCurrent = true; // wybrana jest bieżąca sesja – po jej zmianie dziennik idzie za nią
    private bool _showArchived;
    private bool _loading;
    private bool _analyzing;
    private JournalRow? _selectedRow;
    private TradeNote _note = TradeNote.Empty;
    private JournalGrouping _grouping = JournalGrouping.All[0];

    public TradingJournalViewModel(ITradingJournalHost host)
    {
        _host = host;
        ShowOnChartCommand = new RelayCommand(() =>
        {
            if (SelectedRow is { } row && SelectedSession is { } session)
            {
                _host.ShowOnChart(row.Source, session.Name);
            }
        });
    }

    public ICommand ShowOnChartCommand { get; }

    public IReadOnlyList<JournalSession> Sessions { get => _sessions; private set => SetProperty(ref _sessions, value); }

    public JournalSession? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (!_loading && value is not null && value != _selectedSession)
            {
                _followCurrent = value.IsCurrent;
                _selectedSession = value;
                OnPropertyChanged();
                LoadTrades();
            }
        }
    }

    public bool ShowArchived
    {
        get => _showArchived;
        set
        {
            if (SetProperty(ref _showArchived, value))
            {
                Reload();
            }
        }
    }

    public ObservableCollection<JournalRow> Rows { get; } = [];
    public IReadOnlyList<JournalTile> Tiles { get; private set; } = [];
    public IReadOnlyList<JournalGroup> Groups { get; private set; } = [];
    public IReadOnlyList<EquityPoint> Curve { get; private set; } = [];
    public decimal InitialCapital => SelectedSession?.InitialCapital ?? 0;
    public string Currency => _host.Rules?.Currency ?? string.Empty;
    public TimeZoneInfo Zone => _host.Zone;
    public bool HasTrades => _trades.Count > 0;
    public string EmptyText => _host.Rules is null
        ? "Podaj wartość punktu tego kontraktu: Ustawienia → Instrumenty."
        : "Brak zamkniętych transakcji w tej sesji. Transakcje z symulatora pojawią się tu same.";

    /// <summary>Stan liczenia w tle albo braki danych.</summary>
    public string Status { get; private set; } = string.Empty;

    public IReadOnlyList<JournalGrouping> Groupings => JournalGrouping.All;

    public JournalGrouping Grouping
    {
        get => _grouping;
        set
        {
            if (value is not null && SetProperty(ref _grouping, value))
            {
                UpdateSummary();
            }
        }
    }

    // --- Wybrana transakcja i wpisy użytkownika ---

    public JournalRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_loading && !ReferenceEquals(value, _selectedRow))
            {
                Select(value);
            }
        }
    }

    public bool HasSelection => _selectedRow is not null;
    public string SelectedTitle => _selectedRow is { } r ? $"#{r.Number}  {r.Side} {r.Quantity}  ·  {r.OpenedText}" : string.Empty;
    public IReadOnlyList<JournalDetail> Details { get; private set; } = [];
    public IReadOnlyList<string> Setups { get; private set; } = [];

    public string Setup { get => _note.Setup; set => SaveNote(_note with { Setup = (value ?? string.Empty).Trim() }); }
    public string NoteText { get => _note.Text; set => SaveNote(_note with { Text = value ?? string.Empty }); }
    public bool PlanYes { get => _note.FollowedPlan == true; set { if (value) { SaveNote(_note with { FollowedPlan = true }); } } }
    public bool PlanNo { get => _note.FollowedPlan == false; set { if (value) { SaveNote(_note with { FollowedPlan = false }); } } }
    public bool PlanUnrated { get => _note.FollowedPlan is null; set { if (value) { SaveNote(_note with { FollowedPlan = null }); } } }

    private void SaveNote(TradeNote note)
    {
        if (_selectedRow is not { } row || note == _note)
        {
            return;
        }

        try
        {
            _host.Store.SaveNote(row.Id, note);
        }
        catch (Exception ex)
        {
            AppLog.Error("Handel", "nie udało się zapisać notatki transakcji", ex);
            SetStatus("Nie udało się zapisać wpisu – spróbuj ponownie (szczegóły w dzienniku)");
            NotifyNote();
            return;
        }

        _note = note;
        NotifyNote();
        LoadTrades();
    }

    private void NotifyNote()
    {
        foreach (var name in new[] { nameof(Setup), nameof(NoteText), nameof(PlanYes), nameof(PlanNo), nameof(PlanUnrated) })
        {
            OnPropertyChanged(name);
        }
    }

    private void Select(JournalRow? row)
    {
        var sameTrade = row?.Id == _selectedRow?.Id;
        _selectedRow = row;
        if (!sameTrade)
        {
            _note = row?.Source.Note ?? TradeNote.Empty;
            NotifyNote();
        }

        Details = row is null ? [] : DetailsOf(row.Source);
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(Details));
    }

    // --- Wczytanie ---

    /// <summary>Lista sesji i transakcje od nowa (pokazanie zakładki, zamknięta albo cofnięta transakcja, inna sesja lub instrument).</summary>
    public void Reload()
    {
        try
        {
            var current = _host.Current;
            var sessions = _host.Store.List(_host.Symbol)
                .Where(s => !s.IsArchived || ShowArchived || s.Id == current?.Id)
                .Select(s => new JournalSession(s.Id, s.Name, s.InitialCapital, s.Id == current?.Id))
                .ToList();
            if (current is { Id: null } fresh)
            {
                sessions.Insert(0, new JournalSession(null, fresh.Name, fresh.InitialCapital, true));
            }

            var selected = (_followCurrent ? null : sessions.Find(s => s.Id == _selectedSession?.Id && s.Id is not null))
                           ?? sessions.Find(s => s.IsCurrent) ?? sessions.FirstOrDefault();
            _followCurrent = selected?.IsCurrent ?? true;
            _loading = true; // lista sama zgłasza brak wyboru, gdy podmieniamy jej pozycje
            Sessions = sessions;
            _selectedSession = selected;
            _loading = false;
            OnPropertyChanged(nameof(SelectedSession));
            LoadTrades();
        }
        catch (Exception ex)
        {
            _loading = false;
            AppLog.Error("Handel", "nie udało się wczytać dziennika transakcji", ex);
            SetStatus("Nie udało się wczytać dziennika (szczegóły w dzienniku zdarzeń)");
        }
    }

    /// <summary>Zmiana jednostki (punkty / waluta) – te same dane, inne liczby.</summary>
    public void RefreshFormat() => ShowTrades();

    private void LoadTrades()
    {
        _trades = _selectedSession?.Id is { } id ? _host.Store.Trades(id) : [];
        Setups = _host.Store.Setups();
        OnPropertyChanged(nameof(Setups));
        ShowTrades();
        Analyze();
    }

    private void ShowTrades()
    {
        var format = Format();
        var rows = format is null ? [] : _trades.Select(t => new JournalRow(t, format)).ToList();
        var selected = _selectedRow?.Id;

        // Kolekcja zostaje ta sama, a podmieniamy tylko zmienione wiersze – sortowanie tabeli i zaznaczenie się nie gubią.
        _loading = true;
        if (rows.Select(r => r.Id).SequenceEqual(Rows.Select(r => r.Id)))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (Rows[i] != rows[i])
                {
                    Rows[i] = rows[i];
                }
            }
        }
        else
        {
            Rows.Clear();
            rows.ForEach(Rows.Add);
        }

        _loading = false;
        Select(Rows.FirstOrDefault(r => r.Id == selected));
        UpdateSummary();
    }

    private JournalFormat? Format() => _host.Rules is { } rules ? new JournalFormat(rules, _host.InCurrency, _host.Zone) : null;

    private void UpdateSummary()
    {
        if (Format() is { } format)
        {
            var closed = _trades.Select(t => t.Trade).ToList();
            Tiles = TilesOf(TradingStatistics.Of(closed), format);
            Curve = TradingStatistics.EquityCurve(closed, InitialCapital);
            Groups = [.. _trades.GroupBy(Grouping.Key).Select(g => GroupOf(g.Key, g.Select(t => t.Trade).ToList(), format))
                .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.CurrentCulture)];
        }

        foreach (var name in new[] { nameof(Tiles), nameof(InitialCapital), nameof(Currency), nameof(Zone), nameof(Curve), nameof(Groups), nameof(HasTrades), nameof(EmptyText) })
        {
            OnPropertyChanged(name);
        }
    }

    private static string Percent(decimal? value) => value is { } v ? $"{(v * 100).ToString("0", TradeText.Numbers)}%" : "–";

    private static string Number(decimal? value) => value is { } v ? v.ToString("0.00", TradeText.Numbers) : "–";

    private static string R(decimal? value) => value is { } v ? $"{TradeText.Signed(v, "0.00")} R" : "–";

    private static IReadOnlyList<JournalTile> TilesOf(TradingStatistics s, JournalFormat format)
    {
        string Value(decimal? money, decimal? points) =>
            (format.InCurrency ? money : points) is { } v ? format.InCurrency ? format.Money(v) : format.Points(v) : "–";

        return
        [
            new("Wynik netto", format.Money(s.NetProfit), $"prowizja {s.Commission.ToString("#,0.00", TradeText.Numbers)}", Math.Sign(s.NetProfit),
                "Suma zamkniętych transakcji po prowizji"),
            new("Transakcje", s.Count.ToString(CultureInfo.InvariantCulture), $"zyski {s.Wins} · straty {s.Losses}"),
            new("Skuteczność", Percent(s.WinRate), "udział zysków", ToolTip: "Ile transakcji skończyło się zyskiem po kosztach"),
            new("Profit factor", Number(s.ProfitFactor), s is { ProfitFactor: null, Count: > 0 } ? "brak strat" : "zyski ÷ straty", ToolTip: "Suma zysków podzielona przez sumę strat; powyżej 1 = na plusie"),
            new("Wartość oczekiwana", Value(s.Expectancy, s.ExpectancyPoints), "średnio na transakcję", Math.Sign((format.InCurrency ? s.Expectancy : s.ExpectancyPoints) ?? 0),
                "Średni wynik transakcji. W punktach – na kontrakt, przed prowizją."),
            new("Średni zysk", Value(s.AverageWin, s.AverageWinPoints), $"strata {Value(s.AverageLoss, s.AverageLossPoints)}"),
            new("Obsunięcie", format.Money(-s.MaxDrawdown), "od szczytu kapitału", ToolTip: "Największy spadek kapitału od wcześniejszego szczytu, po zamkniętych transakcjach (bez otwartych pozycji)"),
            new("Średnio w R", R(s.AverageR), $"z SL: {s.CountWithRisk} z {s.Count}", Math.Sign(s.AverageR ?? 0), "1 R = strata na pierwotnym stop lossie. Transakcje bez SL się nie liczą."),
        ];
    }

    private static JournalGroup GroupOf(string name, IReadOnlyCollection<ClosedTrade> trades, JournalFormat format)
    {
        var s = TradingStatistics.Of(trades);
        return new JournalGroup(name, s.Count, Percent(s.WinRate), Number(s.ProfitFactor),
            format.InCurrency ? format.Money(s.Expectancy ?? 0) : format.Points(s.ExpectancyPoints ?? 0), format.Money(s.NetProfit), R(s.AverageR),
            s.Count < SmallGroup ? "mało danych" : string.Empty, Math.Sign(s.NetProfit));
    }

    private IReadOnlyList<JournalDetail> DetailsOf(JournalTrade trade)
    {
        if (Format() is not { } format)
        {
            return [];
        }

        var t = trade.Trade;
        var result = new List<JournalDetail>
        {
            new("Wyjście", $"{format.Local(t.ClosedAt):dd.MM.yyyy HH:mm} po {format.Price(t.ExitPrice)}"),
            new("Wynik", $"{format.Money(t.NetProfit)} · {format.Points(TradingStatistics.PointsPerContract(t))} na kontrakt"),
            new("Ryzyko na SL", t.InitialRisk > 0 ? $"{t.InitialRisk.ToString("#,0.00", TradeText.Numbers)} {format.Rules.Currency}" : "wejście bez SL"),
        };
        if (t.IsUncertain)
        {
            result.Add(new("Uwaga", "SL i TP w tej samej minucie bez ticków – przyjęto SL"));
        }

        if (trade.Context is not { } c)
        {
            result.Add(new("Kontekst TPO", trade.Excursion is not null ? "wejście poza godzinami sesji"
                : _withoutData.Contains(trade.Id) ? "brak danych rynku w bazie" : "liczę…"));
            return result;
        }

        string Area(decimal? val, decimal? vah, decimal? poc) => val is { } l && vah is { } h && poc is { } p
            ? $"VA {format.Price(l)}–{format.Price(h)}, POC {format.Price(p)}" : "brak danych";
        result.Add(new("Sesja i litera", $"{c.Session} {c.TradingDate:dd.MM}, litera {c.Letter} ({c.TpoMinutes} min)"));
        result.Add(new("Bieżąca wartość", $"{JournalText.Location(c.EntryVsValue)} · {Area(c.ValueAreaLow, c.ValueAreaHigh, c.Poc)}"));
        result.Add(new("Poprzedni dzień", $"{JournalText.Location(c.EntryVsPreviousValue)} · {Area(c.PreviousValueAreaLow, c.PreviousValueAreaHigh, c.PreviousPoc)}"));
        if (c.OpenVsPreviousValue != ValueLocation.None)
        {
            result.Add(new("Otwarcie dnia", JournalText.Location(c.OpenVsPreviousValue)));
            result.Add(new("Typ otwarcia", c.OpenType == OpenType.None ? "nieznany przed końcem litery B" : JournalText.Open(c)));
        }

        if (c is { NearestLevel: { } level, NearestLevelPrice: { } price })
        {
            result.Add(new("Najbliższy poziom", $"{level} {format.Price(price)} ({format.Points(t.EntryPrice - price)})"));
        }

        return result;
    }

    // --- Wyliczenia w tle ---

    private async void Analyze()
    {
        if (_analyzing)
        {
            return; // trwające liczenie na końcu sprawdzi, czy czegoś jeszcze nie brakuje
        }

        _analyzing = true;
        try
        {
            while (_trades.Where(t => t.Excursion is null && !_withoutData.Contains(t.Id)).ToList() is { Count: > 0 } missing)
            {
                SetStatus($"Liczę kontekst TPO i MAE / MFE: {missing.Count}…");
                var create = _host.AnalyzerFactory();
                var store = _host.Store;
                var empty = await Task.Run(() =>
                {
                    var analyzer = create();
                    var without = new List<long>();
                    foreach (var trade in missing)
                    {
                        if (analyzer.Analyze(trade.Trade) is { } result)
                        {
                            store.SaveAnalysis(trade.Id, result.Context, result.Excursion);
                        }
                        else
                        {
                            without.Add(trade.Id);
                        }
                    }

                    return without;
                });
                _withoutData.UnionWith(empty);
                _trades = _selectedSession?.Id is { } id ? _host.Store.Trades(id) : [];
                ShowTrades();
            }

            var unknown = _trades.Count(t => t.Excursion is null);
            SetStatus(unknown > 0 ? $"Brak danych rynku w bazie dla {unknown} transakcji – bez kontekstu i MAE / MFE" : string.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Error("Handel", "nie udało się policzyć kontekstu transakcji", ex);
            SetStatus("Nie udało się policzyć kontekstu transakcji (szczegóły w dzienniku zdarzeń)");
        }
        finally
        {
            _analyzing = false;
        }
    }

    private void SetStatus(string text)
    {
        Status = text;
        OnPropertyChanged(nameof(Status));
    }

    // --- Eksport ---

    public string ExportName => $"transakcje_{_host.Symbol}_{SelectedSession?.Name}";

    /// <summary>Transakcje wybranej sesji ze szczegółami: średnik, kropka dziesiętna, czasy UTC.</summary>
    public string ToCsv() => ToCsv(_host.Symbol, SelectedSession?.Name ?? string.Empty, _trades);

    internal static string ToCsv(string symbol, string session, IEnumerable<JournalTrade> trades)
    {
        static string N(decimal? v) => v?.ToString("0.########", CultureInfo.InvariantCulture) ?? string.Empty;
        static string T(DateTimeOffset v) => v.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string B(bool? v) => v switch { true => "1", false => "0", _ => string.Empty };

        // Tekst użytkownika: cudzysłowy chronią średniki i nowe wiersze, a apostrof – przed potraktowaniem wpisu jak formuły w arkuszu.
        static string Q(string v) => v.Length == 0 ? v : $"\"{(v[0] is '=' or '+' or '-' or '@' ? "'" : string.Empty)}{v.Replace("\"", "\"\"")}\"";

        var csv = new StringBuilder();
        csv.AppendLine(string.Join(";", "symbol", "trading_session", "trade_no", "direction", "quantity", "opened_at", "closed_at", "entry_price", "exit_price",
            "points", "commission", "net_profit", "initial_risk", "result_R", "is_uncertain", "origin", "MAE", "MFE", "MAE_MFE_approximate",
            "session", "trading_date", "letter", "tpo_minutes", "POC", "VAH", "VAL", "entry_vs_VA", "prev_POC", "prev_VAH", "prev_VAL", "entry_vs_prev_VA",
            "open_vs_prev_VA", "open_type", "open_direction", "nearest_level", "nearest_price", "setup", "note", "followed_plan"));
        foreach (var trade in trades)
        {
            var (t, c, x) = (trade.Trade, trade.Context, trade.Excursion);
            csv.AppendLine(string.Join(";", symbol, Q(session), t.Id, t.Direction > 0 ? "LONG" : "SHORT", t.Quantity, T(t.OpenedAt), T(t.ClosedAt),
                N(t.EntryPrice), N(t.ExitPrice), N(t.Points), N(t.Commission), N(t.NetProfit), N(t.InitialRisk), N(TradingStatistics.ResultInR(t)), B(t.IsUncertain), t.Origin,
                N(x?.Adverse), N(x?.Favorable), B(x?.IsApproximate),
                c?.Session, c?.TradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), c?.Letter, c?.TpoMinutes, N(c?.Poc), N(c?.ValueAreaHigh), N(c?.ValueAreaLow),
                c?.EntryVsValue, N(c?.PreviousPoc), N(c?.PreviousValueAreaHigh), N(c?.PreviousValueAreaLow), c?.EntryVsPreviousValue, c?.OpenVsPreviousValue, c?.OpenType,
                c?.OpenDirection, c?.NearestLevel, N(c?.NearestLevelPrice), Q(trade.Note.Setup), Q(trade.Note.Text), B(trade.Note.FollowedPlan)));
        }

        return csv.ToString();
    }
}
