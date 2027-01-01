using System.Globalization;
using MarketProfile.Core;
using MarketProfile.Core.Trading;

namespace MarketProfile.App.Controls;

/// <summary>Co wskazuje linia handlu na wykresie.</summary>
public enum TradeLineKind
{
    /// <summary>Cena wejścia pozycji – nie da się jej przesunąć.</summary>
    Position,

    /// <summary>Zlecenie: wejście, SL albo TP pozycji.</summary>
    Order,

    /// <summary>SL oczekującego wejścia.</summary>
    EntryStop,

    /// <summary>TP oczekującego wejścia.</summary>
    EntryTarget,
}

/// <summary>Linia handlu na wykresie; dla pozycji <paramref name="OrderId"/> to jej identyfikator, a <paramref name="Leg"/> – numer TP oczekującego wejścia.</summary>
public readonly record struct TradeLineRef(TradeLineKind Kind, int OrderId = 0, int Leg = 0);

/// <summary>Polecenia z wykresu. Każde zwraca powód odrzucenia – wykres pokazuje go przy myszy.</summary>
public interface ITradingChartCommands
{
    /// <summary>Liczba kontraktów nowego zlecenia (z panelu).</summary>
    int OrderQuantity { get; }

    /// <summary>Nowe zlecenie na cenie, z ilością oraz SL / TP z panelu.</summary>
    TradingResult PlaceAt(OrderSide side, OrderType type, decimal price);

    /// <summary>Strona zlecenia oczekującego, którego cenę użytkownik właśnie wskazuje myszą; null – nic nie jest wstawiane.</summary>
    OrderSide? PlacingSide { get; }

    /// <summary>SL i TP z panelu dla nowego zlecenia (podgląd przy myszy).</summary>
    Bracket OrderBracket { get; }

    /// <summary>Koniec wskazywania ceny: zlecenie wstawione albo rezygnacja.</summary>
    void StopPlacing();

    TradingResult MoveLine(TradeLineRef line, decimal price, int? quantity = null);

    /// <summary>Usuwa zlecenie albo poziom; dla pozycji – zamyka ją po rynku.</summary>
    TradingResult RemoveLine(TradeLineRef line);

    /// <summary>Nowy SL / TP pozycji albo oczekującego wejścia; bez ceny – w odległości ustawionej w panelu.</summary>
    TradingResult AddLevel(TradeLineRef owner, OrderRole role, decimal? price);

    /// <summary>SL / TP pozycji na tę cenę: przesuwa istniejący (najbliższy) albo tworzy nowy.</summary>
    TradingResult SetProtection(int positionId, OrderRole role, decimal price);

    /// <summary>Skróty klawiszowe działają (panel handlu jest widoczny).</summary>
    bool ShortcutsEnabled { get; }

    TradingResult CloseAll();
    TradingResult BreakEvenAll();
    TradingResult ClosePosition(int positionId, int? quantity = null);
    TradingResult ReversePosition(int positionId);

    /// <summary>Break even wszystkich pozycji kierunku (+1 long, −1 short).</summary>
    TradingResult MoveToBreakEven(int direction);
}

/// <summary>Stan handlu do narysowania na wykresie.</summary>
public sealed record TradingOverlay(TradingSnapshot View, bool InCurrency, bool HideHistory, TimeZoneInfo Zone, ITradingChartCommands Commands);

/// <summary>Transakcja z dziennika wyróżniona na wykresie, niezależnie od stanu konta.</summary>
public sealed record TradeMark(ClosedTrade Trade, TimeZoneInfo Zone);

/// <summary>Zapis liczb w module handlu: kropka dziesiętna, twarda spacja między tysiącami, prawdziwy minus.</summary>
public static class TradeText
{
    public static NumberFormatInfo Numbers { get; } = new()
    {
        NumberDecimalSeparator = ".", NumberGroupSeparator = "\u00A0", NegativeSign = "−",
    };

    /// <summary>Liczba zawsze ze znakiem (poza zerem).</summary>
    public static string Signed(decimal value, string format)
    {
        var text = Math.Abs(value).ToString(format, Numbers);
        return value == 0 ? text : (value > 0 ? "+" : "−") + text;
    }

    /// <summary>Wynik w walucie (cała ilość) albo w punktach na kontrakt.</summary>
    public static string Profit(TradingRules rules, bool inCurrency, decimal points, int quantity) => inCurrency
        ? $"{Signed(PositionSizer.ToMoney(rules, points, quantity), "#,0.##")} {rules.Currency}"
        : $"{Signed(points, PriceFormat.PatternFor(rules.TickSize))} pkt";
}
