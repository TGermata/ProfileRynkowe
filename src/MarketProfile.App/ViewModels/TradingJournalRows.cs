using MarketProfile.App.Controls;
using MarketProfile.Core;
using MarketProfile.Core.Trading;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.ViewModels;

/// <summary>Sesja na liście wyboru w dzienniku; <paramref name="Id"/> null – bieżąca, jeszcze bez transakcji.</summary>
public sealed record JournalSession(long? Id, string Name, decimal InitialCapital, bool IsCurrent)
{
    public string Title => IsCurrent ? $"{Name} (bieżąca)" : Name;
}

/// <summary>Jednostka i strefa, w których pokazujemy liczby dziennika.</summary>
public sealed record JournalFormat(TradingRules Rules, bool InCurrency, TimeZoneInfo Zone)
{
    public string Price(decimal value) => value.ToString(PriceFormat.PatternFor(Rules.TickSize), TradeText.Numbers);

    public string Money(decimal value) => $"{TradeText.Signed(value, "#,0.00")} {Rules.Currency}";

    public string Points(decimal value) => $"{TradeText.Signed(value, "0.00")} pkt";

    public DateTime Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Zone).DateTime;
}

/// <summary>Wiersz listy transakcji: gotowe teksty i liczby do sortowania.</summary>
public sealed record JournalRow
{
    public JournalRow(JournalTrade source, JournalFormat format)
    {
        Source = source;
        var t = source.Trade;
        Opened = format.Local(t.OpenedAt);
        OpenedText = Opened.ToString("dd.MM.yyyy HH:mm");
        Entry = format.Price(t.EntryPrice);
        Exit = format.Price(t.ExitPrice);
        ResultValue = format.InCurrency ? t.NetProfit : TradingStatistics.PointsPerContract(t);
        Result = format.InCurrency ? format.Money(t.NetProfit) : format.Points(ResultValue);
        ProfitSign = Math.Sign(t.NetProfit);
        RValue = TradingStatistics.ResultInR(t);
        R = RValue is { } r ? $"{TradeText.Signed(r, "0.00")} R" : "–";
        if (source.Excursion is { } x)
        {
            var scale = format.InCurrency ? format.Rules.PointValue * t.Quantity : 1;
            var approximate = x.IsApproximate ? "≈ " : string.Empty;
            string Text(decimal points) => approximate + (points * scale).ToString(format.InCurrency ? "#,0" : "0.00", TradeText.Numbers);
            MaeValue = x.Adverse * scale;
            MfeValue = x.Favorable * scale;
            Mae = Text(x.Adverse);
            Mfe = Text(x.Favorable);
        }
    }

    public JournalTrade Source { get; }
    public long Id => Source.Id;
    public int Number => Source.Trade.Id;
    public bool IsLong => Source.Trade.Direction > 0;
    public string Side => IsLong ? "LONG" : "SHORT";
    public int Quantity => Source.Trade.Quantity;
    public DateTime Opened { get; }
    public string OpenedText { get; }
    public string Entry { get; }
    public string Exit { get; }
    public decimal ResultValue { get; }
    public string Result { get; }
    public int ProfitSign { get; }
    public decimal? RValue { get; }
    public string R { get; }
    public decimal? MaeValue { get; }
    public decimal? MfeValue { get; }
    public string Mae { get; } = "–";
    public string Mfe { get; } = "–";
    public string Letter => Source.Context?.Letter.ToString() ?? "–";
    public string VsValue => JournalText.Location(Source.Context?.EntryVsValue);
    public string VsPreviousValue => JournalText.Location(Source.Context?.EntryVsPreviousValue);
    public string Setup => Source.Note.Setup;
}

/// <summary>Liczba z opisem nad listą transakcji.</summary>
public sealed record JournalTile(string Label, string Value, string Detail, int Sign = 0, string ToolTip = "");

/// <summary>Statystyki jednej grupy transakcji.</summary>
public sealed record JournalGroup(string Name, int Count, string WinRate, string ProfitFactor, string Expectancy, string Net, string AverageR, string Warning, int Sign);

/// <summary>Wiersz „etykieta – wartość” w szczegółach transakcji.</summary>
public sealed record JournalDetail(string Label, string Value);

/// <summary>Sposób grupowania statystyk.</summary>
public sealed record JournalGrouping(string Name, Func<JournalTrade, string> Key)
{
    private const string None = "– brak –";

    public static IReadOnlyList<JournalGrouping> All { get; } =
    [
        new("setup", t => t.Note.Setup is { Length: > 0 } setup ? setup : None),
        new("wejście wzgl. VA", t => JournalText.Location(t.Context?.EntryVsValue)),
        new("wejście wzgl. VA poprz. dnia", t => JournalText.Location(t.Context?.EntryVsPreviousValue)),
        new("typ otwarcia", t => JournalText.Open(t.Context)),
        new("litera", t => t.Context?.Letter.ToString() ?? "–"),
        new("strona", t => t.Trade.Direction > 0 ? "LONG" : "SHORT"),
        new("zgodność z planem", t => t.Note.FollowedPlan switch { true => "zgodnie", false => "niezgodnie", _ => "nie oceniono" }),
    ];
}

internal static class JournalText
{
    public static string Location(ValueLocation? location) => location switch
    {
        ValueLocation.AboveRange => "nad zakresem",
        ValueLocation.AboveValue => "nad VA",
        ValueLocation.InValue => "w VA",
        ValueLocation.BelowValue => "pod VA",
        ValueLocation.BelowRange => "pod zakresem",
        _ => "–",
    };

    public static string Open(TradeContext? context) => context?.OpenType switch
    {
        OpenType.OpenDrive => "Open-Drive" + Arrow(context),
        OpenType.OpenTestDrive => "Open-Test-Drive" + Arrow(context),
        OpenType.OpenRejectionReverse => "Open-Rejection-Reverse" + Arrow(context),
        OpenType.OpenAuction => "Open-Auction",
        _ => "–",
    };

    private static string Arrow(TradeContext context) => context.OpenDirection > 0 ? " ↑" : context.OpenDirection < 0 ? " ↓" : string.Empty;
}
