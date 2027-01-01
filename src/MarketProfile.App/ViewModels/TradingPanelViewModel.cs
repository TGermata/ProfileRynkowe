using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using MarketProfile.App.Controls;
using MarketProfile.App.Infrastructure;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>Dane i ustawienia, których potrzebuje panel „Handel”.</summary>
public interface ITradingPanelHost
{
    /// <summary>Konto wybranego instrumentu (null = brak symulacji albo nieznana wartość punktu).</summary>
    TradingSession? Session { get; }
    Instrument Instrument { get; }

    /// <summary>Czy symulacja jest wczytana – bez niej zlecenia nie mają się na czym realizować.</summary>
    bool IsLoaded { get; }
    bool IsPlaying { get; }

    /// <summary>Strefa czasu wykresu (miejsce wejść i wyjść na profilach).</summary>
    TimeZoneInfo Zone { get; }
    TradingSettings Settings { get; set; }

    /// <summary>Panel jest widoczny – tylko wtedy działają skróty klawiszowe (widać, co zostanie wysłane).</summary>
    bool IsPanelVisible { get; }

    // --- Sesje tradingowe wybranego instrumentu ---
    string SessionName { get; }

    /// <summary>Identyfikator zapisanej sesji (null – jeszcze bez zdarzeń).</summary>
    long? SessionId { get; }
    IReadOnlyList<StoredTradingSession> Sessions();
    void NewSession();
    void OpenSession(StoredTradingSession session);
    void RenameSession();
    void ArchiveSession();
}

/// <summary>Pola liczbowe panelu (strzałki w polu, kółko myszy i strzałki zmieniają wartość o krok).</summary>
public enum TradingField
{
    Price,
    Size,
    StopLoss,
    TakeProfit,
    TakeProfit2,
    TakeProfit3,
    Share,
    Share2,
}

/// <summary>
/// Panel „Handel”: składanie zleceń i prowadzenie pozycji. Odległości SL / TP są trzymane w tickach, a pokazywane i wpisywane
/// w punktach albo w walucie całej pozycji – zależnie od przełącznika.
/// </summary>
public sealed partial class TradingPanelViewModel : ObservableObject
{
    private static NumberFormatInfo Numbers => TradeText.Numbers;

    private readonly ITradingPanelHost _host;
    private TradingSnapshot? _view;
    private OrderType _orderType = OrderType.Market;
    private decimal? _orderPrice;
    private string _message = string.Empty;
    private bool _isError;
    private string _symbol = string.Empty;

    public TradingPanelViewModel(ITradingPanelHost host)
    {
        _host = host;
        BuyCommand = new RelayCommand(() => Send(OrderSide.Buy));
        SellCommand = new RelayCommand(() => Send(OrderSide.Sell));
        AddTargetCommand = new RelayCommand(AddTarget);
        RemoveTargetCommand = new RelayCommand(() => SetTargetCount(TargetCount - 1));
        CloseAllCommand = new RelayCommand(() => CloseAll());
        PlaceBuyCommand = new RelayCommand(() => TogglePlacing(OrderSide.Buy));
        PlaceSellCommand = new RelayCommand(() => TogglePlacing(OrderSide.Sell));
        BreakEvenLongCommand = new RelayCommand(() => MoveToBreakEven(1));
        BreakEvenShortCommand = new RelayCommand(() => MoveToBreakEven(-1));
        CancelPendingCommand = new RelayCommand(() => Run(s =>
        {
            s.CancelEntries();
            return TradingResult.Success();
        }));
        Refresh();
    }

    public ICommand BuyCommand { get; }
    public ICommand SellCommand { get; }
    public ICommand AddTargetCommand { get; }
    public ICommand RemoveTargetCommand { get; }
    public ICommand CloseAllCommand { get; }

    /// <summary>Zlecenie oczekujące wskazywane myszą na wykresie (ponowne kliknięcie – rezygnacja).</summary>
    public ICommand PlaceBuyCommand { get; }
    public ICommand PlaceSellCommand { get; }
    public ICommand BreakEvenLongCommand { get; }
    public ICommand BreakEvenShortCommand { get; }
    public ICommand CancelPendingCommand { get; }

    private TradingSettings Settings
    {
        get => _host.Settings;
        set => _host.Settings = value;
    }

    private decimal TickSize => _host.Instrument.TickSize;

    // =====================================================================
    // Nagłówek i komunikat
    // =====================================================================

    public string Title => $"⠿ Handel · {_host.Instrument.Symbol}";
    public string Currency => _host.Instrument.Currency;

    /// <summary>Jednostka wyników oraz SL / TP: waluta.</summary>
    public bool InCurrency
    {
        get => Settings.InCurrency;
        set
        {
            if (value != Settings.InCurrency)
            {
                Settings = Settings with { InCurrency = value };
                Refresh();
                NotifyAll();
            }
        }
    }

    public bool InPoints
    {
        get => !InCurrency;
        set => InCurrency = !value;
    }

    /// <summary>Dane i polecenia sesji – menu na panelu.</summary>
    public ITradingPanelHost Host => _host;
    public string SessionName => _host.SessionName;

    /// <summary>Wstrzymanie symulacji po realizacji zlecenia (wejście, SL, TP, zamknięcie).</summary>
    public bool PauseAfterFill
    {
        get => Settings.PauseAfterFill;
        set
        {
            Settings = Settings with { PauseAfterFill = value };
            OnPropertyChanged();
        }
    }

    /// <summary>Ukrywa na wykresie zamknięte transakcje; otwarte pozycje i zlecenia zostają.</summary>
    public bool HideHistory
    {
        get => Settings.HideHistory;
        set
        {
            Settings = Settings with { HideHistory = value };
            Refresh();
            OnPropertyChanged();
        }
    }

    /// <summary>Jeden wiersz komunikatu; błąd zostaje do następnej akcji, stan (np. „czeka na ▶”) wynika z konta.</summary>
    public string Message => _message.Length > 0 ? _message : Status();
    public bool IsError => _isError && _message.Length > 0;

    private string Status()
    {
        if (_host.Session is null)
        {
            return "Podaj wartość punktu: Ustawienia → Instrumenty";
        }

        if (!_host.IsLoaded)
        {
            return "Naciśnij ▶, aby wczytać symulację";
        }

        if (PlacingSide is not null)
        {
            return "Kliknij cenę na wykresie · Esc – rezygnacja";
        }

        // Tylko sesja zapisana starszą wersją: teraz zlecenie rynkowe realizuje się od razu.
        return !_host.IsPlaying && _view?.State.Orders.Any(o => o.Type == OrderType.Market) == true ? "Zlecenie czeka na ▶" : string.Empty;
    }

    private void SetMessage(string text, bool error)
    {
        _message = text;
        _isError = error;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(IsError));
    }

    // =====================================================================
    // Nowe zlecenie
    // =====================================================================

    public bool IsMarket
    {
        get => _orderType == OrderType.Market;
        set => SetOrderType(value, OrderType.Market);
    }

    public bool IsLimit
    {
        get => _orderType == OrderType.Limit;
        set => SetOrderType(value, OrderType.Limit);
    }

    public bool IsStop
    {
        get => _orderType == OrderType.Stop;
        set => SetOrderType(value, OrderType.Stop);
    }

    public bool NeedsPrice => _orderType != OrderType.Market;

    private void SetOrderType(bool selected, OrderType type)
    {
        if (!selected || type == _orderType)
        {
            return;
        }

        _orderType = type;
        _orderPrice ??= _view?.LastPrice;
        SetMessage(string.Empty, false);
        NotifyAll();
    }

    public string PriceText
    {
        get => _orderPrice is { } p ? Price(p) : string.Empty;
        set
        {
            if (TryParse(value, out var price) && price > 0)
            {
                _orderPrice = RoundToTick(price);
                SetMessage(string.Empty, false);
            }
            else
            {
                SetMessage("Nieprawidłowa cena", true);
            }

            NotifyAll();
        }
    }

    public bool SizeFromRisk
    {
        get => Settings.SizeFromRisk;
        set
        {
            if (value != Settings.SizeFromRisk)
            {
                Settings = Settings with { SizeFromRisk = value };
                SetMessage(string.Empty, false);
                NotifyAll();
            }
        }
    }

    public bool SizeFromQuantity
    {
        get => !SizeFromRisk;
        set => SizeFromRisk = !value;
    }

    /// <summary>Liczba kontraktów albo kwota ryzyka.</summary>
    public string SizeText
    {
        get => SizeFromRisk ? Amount(Settings.Risk) : Settings.Quantity.ToString(CultureInfo.InvariantCulture);
        set
        {
            var ok = TryParse(value, out var number) && number > 0 && number <= 10_000_000;
            if (ok && SizeFromRisk)
            {
                Settings = Settings with { Risk = number };
            }
            else if (ok && number == Math.Floor(number) && number <= 100_000)
            {
                Settings = Settings with { Quantity = (int)number };
            }
            else
            {
                ok = false;
            }

            SetMessage(ok ? string.Empty : SizeFromRisk ? "Nieprawidłowa kwota ryzyka" : "Ilość musi być liczbą całkowitą od 1", !ok);
            NotifyAll();
        }
    }

    public string SizeUnit => SizeFromRisk ? Currency : string.Empty;

    /// <summary>Jednostka ilości albo – przy wielkości z ryzyka – ile kontraktów wychodzi.</summary>
    public string SizeHint => !SizeFromRisk ? Contracts(Quantity) : StopLossEnabled ? $"= {Quantity} {Contracts(Quantity)}" : "wymaga SL";

    /// <summary>Liczba kontraktów zlecenia: wpisana albo policzona z ryzyka i odległości SL (0 = nie mieści się ani jeden).</summary>
    private int Quantity => !SizeFromRisk ? Settings.Quantity
        : StopLossEnabled && _view is { } v ? PositionSizer.Contracts(v.Rules, Settings.Risk, Settings.StopLossTicks * TickSize) : 0;

    public bool StopLossEnabled
    {
        get => Settings.StopLossEnabled;
        set
        {
            Settings = Settings with { StopLossEnabled = value };
            NotifyAll();
        }
    }

    public bool TakeProfitEnabled
    {
        get => Settings.TakeProfitEnabled;
        set
        {
            Settings = Settings with { TakeProfitEnabled = value };
            NotifyAll();
        }
    }

    public string StopLossText
    {
        get => Distance(Settings.StopLossTicks, StopLossInCurrency);
        set => SetDistance(value, StopLossInCurrency, t => Settings = Settings with { StopLossTicks = t });
    }

    public string TakeProfitText
    {
        get => Distance(Settings.TakeProfitTicks, InCurrency, TargetQuantity(0));
        set => SetDistance(value, InCurrency, t => Settings = Settings with { TakeProfitTicks = t }, TargetQuantity(0));
    }

    // --- Kilka TP: każdy zamyka część pozycji, ostatni – resztę ---

    private const int MaxTargets = 3;

    private int TargetCount => Math.Clamp(Settings.TakeProfitCount, 1, MaxTargets);
    private int[] TargetTicks => [.. new[] { Settings.TakeProfitTicks, Settings.TakeProfit2Ticks, Settings.TakeProfit3Ticks }.Take(TargetCount)];

    /// <summary>Udziały TP w procentach – zawsze razem 100.</summary>
    private int[] TargetShares
    {
        get
        {
            var first = Math.Clamp(Settings.TakeProfitShare, 1, 101 - TargetCount);
            var second = Math.Clamp(Settings.TakeProfit2Share, 1, Math.Max(1, 99 - first));
            return TargetCount switch
            {
                1 => [100],
                2 => [first, 100 - first],
                _ => [first, second, 100 - first - second],
            };
        }
    }

    private int TargetQuantity(int index) => index < TargetCount ? PositionSizer.Split(Quantity, TargetShares)[index] : 0;

    public bool HasSecondTarget => TakeProfitEnabled && TargetCount > 1;
    public bool HasThirdTarget => TakeProfitEnabled && TargetCount > 2;
    public bool HasOneTarget => TakeProfitEnabled && TargetCount == 1;
    public bool CanAddTarget => TakeProfitEnabled && TargetCount < MaxTargets;

    public string TargetName => HasSecondTarget ? TargetLabel(0) : "Take profit";
    public string Target2Name => TargetLabel(1);
    public string Target3Name => TargetLabel(2);

    public string TakeProfit2Text
    {
        get => Distance(Settings.TakeProfit2Ticks, InCurrency, TargetQuantity(1));
        set => SetDistance(value, InCurrency, t => Settings = Settings with { TakeProfit2Ticks = t }, TargetQuantity(1));
    }

    public string TakeProfit3Text
    {
        get => Distance(Settings.TakeProfit3Ticks, InCurrency, TargetQuantity(2));
        set => SetDistance(value, InCurrency, t => Settings = Settings with { TakeProfit3Ticks = t }, TargetQuantity(2));
    }

    public string ShareText
    {
        get => $"{TargetShares[0]}%";
        set => SetShare(value, 101 - TargetCount, v => Settings = Settings with { TakeProfitShare = v });
    }

    /// <summary>Udział drugiego TP; przy dwóch TP to reszta i nie da się go wpisać.</summary>
    public string Share2Text
    {
        get => HasSecondTarget ? $"{TargetShares[1]}%" : string.Empty;
        set => SetShare(value, 99 - TargetShares[0], v => Settings = Settings with { TakeProfit2Share = v });
    }

    public string Share3Text => HasThirdTarget ? $"{TargetShares[2]}%" : string.Empty;

    private string TargetLabel(int index) => $"TP {index + 1} · {TargetQuantity(index)} szt.";

    private void SetShare(string text, int max, Action<int> save)
    {
        var ok = TryParse(text.Replace("%", string.Empty), out var value) && value >= 1 && value <= max && value == Math.Floor(value);
        if (ok)
        {
            save((int)value);
        }

        SetMessage(ok ? string.Empty : $"Udział TP: od 1 do {max}%", !ok);
        NotifyAll();
    }

    /// <summary>Kolejny TP: dalej o odległość pierwszego, a podział wraca do równego.</summary>
    private void AddTarget()
    {
        if (!CanAddTarget)
        {
            return;
        }

        var next = TargetTicks[^1] + Settings.TakeProfitTicks;
        Settings = TargetCount == 1 ? Settings with { TakeProfit2Ticks = next } : Settings with { TakeProfit3Ticks = next };
        SetTargetCount(TargetCount + 1);
    }

    private void SetTargetCount(int count)
    {
        count = Math.Clamp(count, 1, MaxTargets);
        Settings = Settings with { TakeProfitCount = count, TakeProfitShare = count == 3 ? 34 : 50, TakeProfit2Share = 33 };
        SetMessage(string.Empty, false);
        NotifyAll();
    }

    /// <summary>Przy wielkości z ryzyka SL podaje się w punktach – kwota zależałaby od szukanej liczby kontraktów.</summary>
    private bool StopLossInCurrency => InCurrency && !SizeFromRisk;

    public string StopLossUnit => StopLossInCurrency ? Currency : "pkt";
    public string TakeProfitUnit => InCurrency ? Currency : "pkt";
    public string StopLossHint => OtherUnit(Settings.StopLossTicks, StopLossInCurrency);
    public string TakeProfitHint => OtherUnit(Settings.TakeProfitTicks, InCurrency);

    /// <summary>Ryzyko w procentach kapitału, ze spodziewanym poślizgiem i prowizją.</summary>
    public string RiskText
    {
        get
        {
            if (!StopLossEnabled)
            {
                return "Bez stop lossa";
            }

            if (_view is not { Equity: > 0 } v || Quantity == 0)
            {
                return "Ryzyko –";
            }

            var loss = PositionSizer.LossPerContract(v.Rules, Settings.StopLossTicks * TickSize) * Quantity;
            return $"Ryzyko {(loss / v.Equity * 100).ToString("0.0", Numbers)}% kapitału";
        }
    }

    public string RewardText => StopLossEnabled && TakeProfitEnabled
        ? $"Zysk/ryzyko {(AverageTarget() / Settings.StopLossTicks).ToString("0.0#", Numbers)}"
        : string.Empty;

    /// <summary>Średnia odległość TP w tickach, ważona liczbą kontraktów.</summary>
    private decimal AverageTarget() => Quantity == 0
        ? Settings.TakeProfitTicks
        : (decimal)TargetTicks.Select((ticks, i) => ticks * TargetQuantity(i)).Sum() / Quantity;

    /// <summary>Cena na przyciskach Kup i Sprzedaj: rynkowa albo wpisana.</summary>
    public string OrderPriceText => (NeedsPrice ? _orderPrice : _view?.LastPrice) is { } p ? Price(p) : "–";

    public bool CanTrade => _host.IsLoaded && _view?.LastPrice is not null;

    /// <param name="quantity">Kontrakty, których dotyczy kwota; null – całe zlecenie.</param>
    private void SetDistance(string text, bool money, Action<int> save, int? quantity = null)
    {
        if (!TryParse(text, out var value) || value <= 0 || _view is not { } v)
        {
            SetMessage("Podaj odległość większą od 0", true);
            NotifyAll();
            return;
        }

        var points = money ? PositionSizer.ToPoints(v.Rules, value, Math.Max(1, quantity ?? Quantity)) : value;
        var ticks = (int)Math.Clamp(Math.Round(points / TickSize, MidpointRounding.AwayFromZero), 1, 1_000_000);
        save(ticks);
        SetMessage(string.Empty, false);
        NotifyAll();
    }

    /// <summary>Kółko myszy albo strzałka nad polem.</summary>
    public void Nudge(TradingField field, int steps)
    {
        switch (field)
        {
            case TradingField.Price when (_orderPrice ?? _view?.LastPrice) is { } price:
                _orderPrice = Math.Max(TickSize, price + steps * TickSize);
                break;
            case TradingField.Size when SizeFromRisk:
                Settings = Settings with { Risk = Math.Max(50, Settings.Risk + steps * 50) };
                break;
            case TradingField.Size:
                Settings = Settings with { Quantity = Math.Clamp(Settings.Quantity + steps, 1, 100_000) };
                break;
            case TradingField.StopLoss:
                Settings = Settings with { StopLossTicks = Math.Max(1, Settings.StopLossTicks + steps) };
                break;
            case TradingField.TakeProfit:
                Settings = Settings with { TakeProfitTicks = Math.Max(1, Settings.TakeProfitTicks + steps) };
                break;
            case TradingField.TakeProfit2:
                Settings = Settings with { TakeProfit2Ticks = Math.Max(1, Settings.TakeProfit2Ticks + steps) };
                break;
            case TradingField.TakeProfit3:
                Settings = Settings with { TakeProfit3Ticks = Math.Max(1, Settings.TakeProfit3Ticks + steps) };
                break;
            case TradingField.Share:
                Settings = Settings with { TakeProfitShare = Math.Clamp(TargetShares[0] + steps * 5, 1, 101 - TargetCount) };
                break;
            case TradingField.Share2 when HasThirdTarget:
                Settings = Settings with { TakeProfit2Share = Math.Clamp(TargetShares[1] + steps * 5, 1, 99 - TargetShares[0]) };
                break;
        }

        SetMessage(string.Empty, false);
        NotifyAll();
    }

    /// <summary>SL i TP z panelu dla zlecenia na <paramref name="quantity"/> kontraktów; TP bez kontraktów odpadają.</summary>
    private Bracket BracketFor(int quantity)
    {
        var parts = PositionSizer.Split(quantity, TargetShares);
        var legs = TargetTicks.Select((ticks, i) => new TakeProfitLeg(ProtectiveLevel.Points(ticks * TickSize), parts[i])).Where(l => l.Quantity > 0);
        return new Bracket(StopLossEnabled ? ProtectiveLevel.Points(Settings.StopLossTicks * TickSize) : null, TakeProfitEnabled ? [.. legs] : []);
    }

    private void Send(OrderSide side) => Send(side, _orderType, NeedsPrice ? _orderPrice : null);

    private TradingResult Send(OrderSide side, OrderType type, decimal? price)
    {
        var quantity = Quantity;
        if (SizeFromRisk && quantity == 0)
        {
            var error = StopLossEnabled ? "Ryzyko za małe na 1 kontrakt" : "Wielkość z ryzyka wymaga stop lossa";
            SetMessage(error, true);
            return TradingResult.Fail(error);
        }

        return Run(s => s.Place(side, type, quantity, price, BracketFor(quantity)));
    }

    private TradingResult Run(Func<TradingSession, TradingResult> action)
    {
        if (!_host.IsLoaded || _host.Session is not { } session)
        {
            SetMessage(string.Empty, false); // powód podaje stan
            return TradingResult.Fail(Status());
        }

        var result = action(session);
        SetMessage(result.Error ?? string.Empty, !result.Ok);
        Refresh();
        return result;
    }

    // =====================================================================
    // Pozycje i konto
    // =====================================================================

    /// <summary>Otwarte pozycje – od najstarszej, każda z własnym wynikiem.</summary>
    public ObservableCollection<TradingPositionRow> Positions { get; } = [];
    public bool HasPositions => Positions.Count > 0;
    public string PositionsText => $"Pozycje: {Positions.Count}";

    /// <summary>Łączny wynik otwartych pozycji w wybranej jednostce.</summary>
    public string ProfitText => _view is { } v ? Result(v, v.OpenProfit, "#,0.##", PointsFormat) : string.Empty;

    /// <summary>Kwota albo – w trybie punktów – suma punktów × kontrakty, czyli kwota podzielona przez wartość punktu.</summary>
    private string Result(TradingSnapshot view, decimal money, string moneyFormat, string pointsFormat) => InCurrency || view.Rules.PointValue <= 0
        ? $"{Signed(money, moneyFormat)} {Currency}"
        : $"{Signed(Math.Round(money / view.Rules.PointValue, 2), pointsFormat)} pkt";

    /// <summary>−1 strata, 0 zero, 1 zysk – kolor wyniku.</summary>
    public int ProfitSign => Math.Sign(_view?.OpenProfit ?? 0);

    public bool HasLongs => _view?.BreakEvenLong is not null;
    public bool HasShorts => _view?.BreakEvenShort is not null;
    public bool CanBreakEvenLong => CanBreakEven(1);
    public bool CanBreakEvenShort => CanBreakEven(-1);
    public string BreakEvenLongText => BreakEvenText(1);
    public string BreakEvenShortText => BreakEvenText(-1);
    public bool CanCloseAll => CanTrade && HasPositions;

    private bool CanBreakEven(int direction) => CanTrade && _view?.BreakEven(direction) is { IsSet: false, Missing: 0 };

    private string BreakEvenText(int direction)
    {
        var name = $"Break even {(direction > 0 ? "LONG" : "SHORT")}";
        return _view?.BreakEven(direction) switch
        {
            null => name,
            { IsSet: true } => $"{name} ustawiony",
            { Missing: > 0 } b => $"{name}: brakuje {b.Missing.ToString(PointsFormat, Numbers)} pkt",
            var b => $"{name}  {Price(b.Price)}",
        };
    }

    /// <summary>Wiersze są aktualizowane w miejscu – odświeżanie co 100 ms nie przerywa kliknięcia.</summary>
    private void UpdatePositions()
    {
        var positions = _view?.State.Positions ?? [];
        for (var i = Positions.Count - 1; i >= 0; i--)
        {
            if (!positions.Exists(p => p.Id == Positions[i].Id && p.Sign > 0 == Positions[i].IsLong && $"#{p.Number}" == Positions[i].Number))
            {
                Positions.RemoveAt(i);
            }
        }

        for (var i = 0; i < positions.Count; i++)
        {
            var position = positions[i];
            var id = position.Id;
            if (i == Positions.Count || Positions[i].Id != id)
            {
                Positions.Insert(i, new TradingPositionRow(id,
                    new RelayCommand(() => ClosePosition(id)),
                    new RelayCommand(() => ClosePosition(id, (FindPosition(id)?.Size ?? 0) / 2)),
                    new RelayCommand(() => ReversePosition(id)))
                {
                    Number = $"#{position.Number}", IsLong = position.Sign > 0,
                });
            }

            var row = Positions[i];
            var points = _view!.LastPrice is { } last ? position.PointsAt(last) : 0;
            row.Name = $"{(row.IsLong ? "LONG" : "SHORT")} {position.Size}";
            row.Entry = Price(position.EntryPrice);
            row.Profit = TradeText.Profit(_view.Rules, InCurrency, points, position.Size);
            row.ProfitSign = Math.Sign(points);
            row.Levels = $"SL {Levels(id, OrderRole.StopLoss)}   TP {Levels(id, OrderRole.TakeProfit)}";
            row.CanCloseHalf = CanTrade && position.Size > 1;
        }
    }

    private string Levels(int positionId, OrderRole role)
    {
        var prices = _view!.State.Orders.Where(o => o.Role == role && o.Group == positionId).Select(o => o.Price).Distinct().ToList();
        return prices.Count switch
        {
            0 => "brak",
            1 => Price(prices[0]),
            var n => $"{n} poziomy",
        };
    }

    public int PendingCount => _view?.State.Orders.Count(o => o is { Role: OrderRole.Entry, Type: not OrderType.Market }) ?? 0;
    public bool HasPending => PendingCount > 0;
    public string PendingText => $"Zlecenia oczekujące: {PendingCount}";

    public string EquityText => _view is { } v ? $"{v.Equity.ToString("#,0.00", Numbers)} {Currency}" : "–";
    public string DayText => _view is { } v ? Result(v, v.DayProfit, "#,0.00", "#,0.00") : "–";
    public int DaySign => Math.Sign(_view?.DayProfit ?? 0);

    // =====================================================================
    // Odświeżanie
    // =====================================================================

    /// <summary>Nowy stan konta (co 100 ms i po każdym poleceniu).</summary>
    public void Refresh()
    {
        if (_host.Instrument.Symbol != _symbol)
        {
            _symbol = _host.Instrument.Symbol;
            _orderPrice = null;
            _orderType = OrderType.Market;
            _message = string.Empty;
            PlacingSide = null;
        }

        _view = _host.Session?.Snapshot();
        PlacingSide = CanTrade ? PlacingSide : null;
        UpdatePositions();
        Overlay = _view is { } view ? new TradingOverlay(view, InCurrency, HideHistory, _host.Zone, this) : null;
        NotifyView();
    }

    /// <summary>Zmieniono ustawienia poza panelem.</summary>
    public void Reload()
    {
        Refresh();
        NotifyAll();
    }

    private void NotifyAll() => OnPropertyChanged(string.Empty);

    /// <summary>Tylko to, co zależy od rynku i konta – pola tekstowe nie są nadpisywane w trakcie pisania.</summary>
    private void NotifyView()
    {
        foreach (var name in ViewProperties)
        {
            OnPropertyChanged(name);
        }
    }

    private static readonly string[] ViewProperties =
    [
        nameof(Title), nameof(SessionName), nameof(Currency), nameof(Message), nameof(IsError), nameof(OrderPriceText), nameof(CanTrade), nameof(IsPlacingBuy), nameof(IsPlacingSell), nameof(SizeHint), nameof(RiskText),
        nameof(TargetName), nameof(Target2Name), nameof(Target3Name),
        nameof(HasPositions), nameof(PositionsText), nameof(ProfitText), nameof(ProfitSign), nameof(HasLongs), nameof(HasShorts),
        nameof(CanBreakEvenLong), nameof(CanBreakEvenShort), nameof(BreakEvenLongText), nameof(BreakEvenShortText), nameof(CanCloseAll),
        nameof(HasPending), nameof(PendingText), nameof(EquityText), nameof(DayText), nameof(DaySign),
        nameof(IsMarket), nameof(IsLimit), nameof(IsStop), nameof(NeedsPrice),
    ];

    // =====================================================================
    // Liczby
    // =====================================================================

    private string PointsFormat => PriceFormat.PatternFor(TickSize);

    private string Price(decimal price) => price.ToString("#,0." + new string('0', PriceFormat.DecimalsFor(TickSize)), Numbers);

    private static string Amount(decimal value) => value.ToString("#,0.##", Numbers);

    private static string Signed(decimal value, string format) => TradeText.Signed(value, format);

    private string Distance(int ticks, bool money, int? quantity = null)
    {
        var points = ticks * TickSize;
        return money && _view is { } v ? Amount(PositionSizer.ToMoney(v.Rules, points, Math.Max(1, quantity ?? Quantity))) : points.ToString(PointsFormat, Numbers);
    }

    private string OtherUnit(int ticks, bool money) => _view is null ? string.Empty
        : $"{Distance(ticks, !money)} {(money ? "pkt" : Currency)}";

    private static string Contracts(int n) => n switch
    {
        1 => "kontrakt",
        _ when n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 => "kontrakty",
        _ => "kontraktów",
    };

    private decimal RoundToTick(decimal price) => Math.Round(price / TickSize, MidpointRounding.AwayFromZero) * TickSize;

    /// <summary>Liczba z kropką albo przecinkiem, ze spacjami między tysiącami.</summary>
    private static bool TryParse(string? text, out decimal value)
    {
        var clean = string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }
}
