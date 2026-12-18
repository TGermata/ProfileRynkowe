using System.Collections.ObjectModel;
using System.Globalization;
using MarketProfile.App.Infrastructure;
using MarketProfile.Core;
using MarketProfile.Core.Calendar;
using MarketProfile.Core.Fundamentals;
using MarketProfile.DataFeed.Fundamentals;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Zakładka „Fundamenty”, etap 2 – szczegóły wybranej spółki: wskaźniki (8 kwartałów), transakcje insiderów (formularz 4),
/// daty wyników (8-K 2.02, także do kalendarza aplikacji). Pobieranie raportów z SEC – <see cref="RefreshFilingsAsync"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Indeks podzakładki „Branża” w szczegółach spółki (kolejność jak w FundamentalsView.xaml).</summary>
    private const int FundamentalsIndustryDetailTab = 2;

    /// <summary>Najwięcej formularzy 4 pobieranych za jednym odświeżeniem (reszta przy kolejnym).</summary>
    private const int MaxForm4PerRefresh = 150;

    private int _fundamentalsDetailTab;
    private bool _insidersOpenMarketOnly = true;
    private IReadOnlyList<string> _fundamentalsRatioHeaders = [];
    private string _fundamentalsNextEarnings = string.Empty;

    /// <summary>Wybrana podzakładka szczegółów (Kwartały, Wskaźniki, Branża, Insiderzy, Daty wyników, Wykresy).</summary>
    public int FundamentalsDetailTab
    {
        get => _fundamentalsDetailTab;
        set
        {
            if (!SetProperty(ref _fundamentalsDetailTab, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsIndustryChartShown));
            OnPropertyChanged(nameof(IsSeriesPanelShown));
            if (value == FundamentalsIndustryDetailTab && _selectedFundamentalsCompany is { } row)
            {
                RunSafely(LoadIndustryAsync(row), "Fundamenty – branża");
            }
        }
    }

    /// <summary>Wskaźniki: wiersz = wskaźnik, kolumny = „Teraz” i 8 ostatnich kwartałów.</summary>
    public ObservableCollection<FundamentalsRatioView> FundamentalsRatios { get; } = [];

    /// <summary>Nagłówki kolumn wskaźników („Teraz”, daty końca kwartałów).</summary>
    public IReadOnlyList<string> FundamentalsRatioHeaders
    {
        get => _fundamentalsRatioHeaders;
        private set => SetProperty(ref _fundamentalsRatioHeaders, value);
    }

    /// <summary>Podsumowanie kupna i sprzedaży insiderów za 3, 6 i 12 miesięcy.</summary>
    public ObservableCollection<InsiderSummaryView> FundamentalsInsiderSummary { get; } = [];

    /// <summary>Transakcje insiderów wybranej spółki (od najnowszej).</summary>
    public ObservableCollection<InsiderTradeView> FundamentalsInsiderTrades { get; } = [];

    /// <summary>Tylko kupno i sprzedaż na rynku (kody P / S) – bez przyznań, opcji, podatku, darowizn.</summary>
    public bool InsidersOpenMarketOnly
    {
        get => _insidersOpenMarketOnly;
        set
        {
            if (SetProperty(ref _insidersOpenMarketOnly, value) && _selectedFundamentalsCompany is { } row)
            {
                ShowFundamentalsInsiders(row);
            }
        }
    }

    /// <summary>Publikacje wyników wybranej spółki (od najnowszej).</summary>
    public ObservableCollection<EarningsReleaseView> FundamentalsEarnings { get; } = [];

    /// <summary>Szacunek następnej publikacji wyników.</summary>
    public string FundamentalsNextEarnings
    {
        get => _fundamentalsNextEarnings;
        private set => SetProperty(ref _fundamentalsNextEarnings, value);
    }

    /// <summary>
    /// Raporty spółki z <c>submissions</c>: branża (SIC), daty wyników (8-K 2.02) i nowe formularze 4 z ostatnich
    /// <see cref="FundamentalsSettings.InsiderMonths"/> miesięcy. Zwraca błąd albo null.
    /// </summary>
    private async Task<string?> RefreshFilingsAsync(SecEdgarClient sec, string ticker, long cik)
    {
        var result = await sec.GetSubmissionsAsync(cik);
        if (result.Value is not { } submissions)
        {
            return $"raporty: {result.Error}";
        }

        var insiderFrom = DateOnly.FromDateTime(DateTime.Today).AddMonths(-Math.Max(1, _settings.Fundamentals.InsiderMonths));
        var keep = submissions.Filings
            .Where(f => EarningsReleases.IsEarnings(f) || (f.Form == "4" && f.FilingDate >= insiderFrom))
            .ToList();
        await Task.Run(() =>
        {
            FundamentalsStore.SaveCompanyInfo(ticker, submissions.Sic, submissions.SicDescription, submissions.FiscalYearEnd);
            FundamentalsStore.SaveFilings(ticker, keep);
        });

        var pending = FundamentalsStore.ReadFilings(ticker, "4", unprocessedOnly: true)
            .Where(f => f.FilingDate >= insiderFrom)
            .Take(MaxForm4PerRefresh)
            .ToList();
        var failed = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            FundamentalsStatus = $"SEC: {ticker} – formularze 4 ({i + 1}/{pending.Count})...";
            var trades = await sec.GetForm4Async(cik, pending[i]);
            if (trades.Value is { } list)
            {
                await Task.Run(() => FundamentalsStore.SaveInsiderTrades(ticker, pending[i].Accession, list));
            }
            else
            {
                failed++;
                AppLog.Warning("Fundamenty", $"{ticker}: formularz 4 {pending[i].Accession} – {trades.Error}");
            }
        }

        if (pending.Count > 0)
        {
            AppLog.Info("Fundamenty", $"{ticker}: odczytano {pending.Count - failed} formularzy 4");
        }

        return failed > 0 ? $"nie odczytano {failed} formularzy 4" : null;
    }

    /// <summary>Daty wyników obserwowanych spółek w kalendarzu aplikacji (bez dni, w które jest już wydarzenie WSH tej spółki).</summary>
    private void SyncFundamentalsCalendar(IReadOnlyList<FundamentalsCompanyRow> rows)
    {
        var store = GetCalendarStore();
        var from = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var to = DateTimeOffset.UtcNow.AddDays(1);
        var wsh = store.Read(from, DateTimeOffset.UtcNow.AddYears(1))
            .Where(e => e.Source == CalendarSync.WshSource && e.Symbol is not null)
            .Select(e => (e.Symbol!, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern).DateTime)))
            .ToHashSet();
        foreach (var row in rows)
        {
            var source = CalendarSync.SecSource(row.Ticker);
            if (!_settings.Fundamentals.EarningsToCalendar)
            {
                store.DeleteSource(source);
                continue;
            }

            var events = row.Releases
                .Where(r => !wsh.Contains((row.Ticker, r.Date)))
                .Select(r => EarningsEvent(row.Ticker, r))
                .ToList();
            store.ReplaceSource(source, events, from, to);
        }

        RebuildCalendarRows();
    }

    private MarketEvent EarningsEvent(string ticker, EarningsRelease release)
    {
        var allDay = release.TimeEt is null;
        var time = release.TimeEt ?? TimeOnly.MinValue;
        return new MarketEvent(MarketEvent.MakeId(CalendarSync.SecSource(ticker), release.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            CalendarSync.SecSource(ticker), $"{ticker} – wyniki ({EarningsReleaseView.TimingName(release.Timing)})",
            MarketEventCategory.Earnings, Math.Clamp(_settings.Calendar.EarningsImportance, 1, 3),
            UsMarketCalendar.AtEastern(release.Date, time.Hour, time.Minute), AllDay: allDay, Symbol: ticker);
    }

    /// <summary>Wskaźniki wybranej spółki: „Teraz” (ostatni kwartał, ostatnia cena) i 8 ostatnich kwartałów (cena z końca kwartału).</summary>
    private void ShowFundamentalsRatios(FundamentalsCompanyRow row)
    {
        FundamentalsRatios.Clear();
        var ends = FundamentalAnalysis.QuarterEnds(row.Series).Reverse().Take(8).ToList();
        if (ends.Count == 0)
        {
            FundamentalsRatioHeaders = [];
            return;
        }

        var columns = new List<IReadOnlyList<double?>> { FundamentalRatios.Compute(row.Series, ends[0], row.LastPrice) };
        columns.AddRange(ends.Select(end => FundamentalRatios.Compute(row.Series, end, row.PriceAt(end))));
        FundamentalsRatioHeaders = ["Teraz", .. ends.Select(e => e.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture))];
        for (var i = 0; i < FundamentalRatios.All.Count; i++)
        {
            var definition = FundamentalRatios.All[i];
            FundamentalsRatios.Add(new FundamentalsRatioView(definition.Name, definition.Symbol, definition.Formula, definition.Description,
                [.. columns.Select(c => FundamentalsFormat.Ratio(c[i], definition.Format))]));
        }
    }

    private void ShowFundamentalsInsiders(FundamentalsCompanyRow row)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        FundamentalsInsiderSummary.Clear();
        foreach (var months in new[] { 3, 6, 12 })
        {
            FundamentalsInsiderSummary.Add(new InsiderSummaryView(InsiderTrades.Summary(row.Trades, today, months)));
        }

        FundamentalsInsiderTrades.Clear();
        foreach (var trade in row.Trades.Where(t => !_insidersOpenMarketOnly || t.IsOpenMarket))
        {
            FundamentalsInsiderTrades.Add(new InsiderTradeView(trade));
        }
    }

    private void ShowFundamentalsEarnings(FundamentalsCompanyRow row)
    {
        FundamentalsEarnings.Clear();
        foreach (var release in row.Releases)
        {
            FundamentalsEarnings.Add(new EarningsReleaseView(release));
        }

        FundamentalsNextEarnings = row.NextEarningsDate is { } next
            ? $"Następne wyniki – szacunek: około {next:dd.MM.yyyy} (ostatnia publikacja + typowy odstęp)"
            : row.Releases.Count == 0 ? "Brak publikacji wyników w raportach 8-K – kliknij „Odśwież”" : string.Empty;
    }
}

/// <summary>Wiersz wskaźnika: nazwa, symbol serii (do wykresu), wzór i opis (podpowiedź) oraz wartości kolumn (tekst).</summary>
public sealed record FundamentalsRatioView(string Name, string Symbol, string Formula, string Description, IReadOnlyList<string> Values)
{
    public string V0 => Values.ElementAtOrDefault(0) ?? string.Empty;
    public string V1 => Values.ElementAtOrDefault(1) ?? string.Empty;
    public string V2 => Values.ElementAtOrDefault(2) ?? string.Empty;
    public string V3 => Values.ElementAtOrDefault(3) ?? string.Empty;
    public string V4 => Values.ElementAtOrDefault(4) ?? string.Empty;
    public string V5 => Values.ElementAtOrDefault(5) ?? string.Empty;
    public string V6 => Values.ElementAtOrDefault(6) ?? string.Empty;
    public string V7 => Values.ElementAtOrDefault(7) ?? string.Empty;
    public string V8 => Values.ElementAtOrDefault(8) ?? string.Empty;

    /// <summary>Brak wartości „Teraz” – w podpowiedzi wyjaśnienie, skąd puste pole.</summary>
    public bool IsMissingNow => V0 is "" or "—";
}

/// <summary>Podsumowanie insiderów za okres (tekst).</summary>
public sealed class InsiderSummaryView(InsiderSummary summary)
{
    public string Period { get; } = $"{summary.Months} mies.";
    public string Buys { get; } = $"{summary.BuyCount} ({FundamentalsFormat.Money(summary.BuyValue)})";
    public string Buyers { get; } = summary.Buyers.ToString(CultureInfo.InvariantCulture);
    public string Sells { get; } = $"{summary.SellCount} ({FundamentalsFormat.Money(summary.SellValue)})";
    public string Net { get; } = (summary.Net > 0 ? "+" : string.Empty) + FundamentalsFormat.Money(summary.Net);
    public int Sign { get; } = Math.Sign(summary.Net);
}

/// <summary>Transakcja insidera (tekst).</summary>
public sealed class InsiderTradeView(InsiderTrade trade)
{
    public string Date { get; } = trade.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    public string Owner { get; } = trade.Owner;
    public string Relation { get; } = trade.Relation;
    public string Kind { get; } = $"{trade.Code} – {InsiderTrades.CodeName(trade.Code)}";
    public string Shares { get; } = (trade.Acquired ? "+" : "−") + trade.Shares.ToString("#,0", CultureInfo.GetCultureInfo("pl-PL"));
    public string Price { get; } = FundamentalsFormat.Number(trade.Price, "0.00");
    public string Value { get; } = FundamentalsFormat.Money(trade.Value);
    public string OwnedAfter { get; } = FundamentalsFormat.Number(trade.OwnedAfter, "#,0");
    public string Plan { get; } = trade.Plan10b51 ? "tak" : string.Empty;

    /// <summary>1 = kupno na rynku, −1 = sprzedaż na rynku, 0 = pozostałe.</summary>
    public int Sign { get; } = trade.Code == "P" ? 1 : trade.Code == "S" ? -1 : 0;
}

/// <summary>Publikacja wyników (tekst).</summary>
public sealed class EarningsReleaseView(EarningsRelease release)
{
    public string Date { get; } = release.Date.ToString("dd.MM.yyyy (ddd)", CultureInfo.GetCultureInfo("pl-PL"));
    public string Time { get; } = release.TimeEt?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "—";
    public string Timing { get; } = TimingName(release.Timing);
    public string ReactionDay { get; } = release.ReactionDay?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "—";
    public string Reaction { get; } = FundamentalsFormat.Percent(release.ReactionPercent, signed: true);
    public int Sign { get; } = Math.Sign(release.ReactionPercent ?? 0);

    public static string TimingName(ReleaseTiming timing) => timing switch
    {
        ReleaseTiming.BeforeOpen => "przed otwarciem",
        ReleaseTiming.AfterClose => "po zamknięciu",
        ReleaseTiming.DuringSession => "w trakcie sesji",
        _ => "pora nieznana",
    };

    /// <summary>Krótka nazwa pory – opis na wykresie ceny.</summary>
    public static string ShortTimingName(ReleaseTiming timing) => timing switch
    {
        ReleaseTiming.BeforeOpen => "przed otw.",
        ReleaseTiming.AfterClose => "po zamkn.",
        ReleaseTiming.DuringSession => "w sesji",
        _ => "",
    };
}
