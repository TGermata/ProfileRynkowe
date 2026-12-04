using MarketProfile.Core.Calendar;
using MarketProfile.DataFeed.Calendar;

namespace MarketProfile.Core.Tests;

/// <summary>Kalendarz wydarzeń: święta i sesje skrócone USA, wygasania, FOMC, FRED, ICS i baza.</summary>
public sealed class CalendarTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Holidays2026_MatchNyseCalendar()
    {
        var dates = UsMarketCalendar.Holidays(2026).Select(h => h.Date).ToList();

        Assert.Equal(
        [
            D(2026, 1, 1), D(2026, 1, 19), D(2026, 2, 16), D(2026, 4, 3), D(2026, 5, 25), D(2026, 6, 19),
            D(2026, 7, 3),   // 4 lipca w sobotę – wolny piątek
            D(2026, 9, 7), D(2026, 11, 26), D(2026, 12, 25),
        ], dates);
    }

    [Fact]
    public void Holidays2027_ObservedRules()
    {
        var dates = UsMarketCalendar.Holidays(2027).Select(h => h.Date).ToList();

        Assert.Contains(D(2027, 3, 26), dates);  // Wielki Piątek
        Assert.Contains(D(2027, 6, 18), dates);  // Juneteenth w sobotę → piątek
        Assert.Contains(D(2027, 7, 5), dates);   // 4 lipca w niedzielę → poniedziałek
        Assert.Contains(D(2027, 12, 24), dates); // Boże Narodzenie w sobotę → piątek
        Assert.Equal(10, dates.Count);
    }

    [Fact]
    public void NewYearOnSaturday_NotMovedToFriday()
    {
        // 1.01.2028 to sobota – NYSE nie zamyka się w piątek 31.12.2027.
        Assert.DoesNotContain(UsMarketCalendar.Holidays(2028), h => h.Date == D(2027, 12, 31));
        Assert.DoesNotContain(UsMarketCalendar.Holidays(2027), h => h.Date == D(2027, 12, 31));
    }

    [Fact]
    public void EarlyCloses2026()
    {
        var dates = UsMarketCalendar.EarlyCloses(2026).Select(h => h.Date).ToList();

        // 3.07.2026 to święto (zastępcze) – bez sesji skróconej; piątek po Thanksgiving i Wigilia (czwartek).
        Assert.Equal([D(2026, 11, 27), D(2026, 12, 24)], dates);
    }

    [Fact]
    public void Expirations_ShiftOnHoliday()
    {
        Assert.Equal(D(2026, 12, 18), UsMarketCalendar.MonthlyExpiration(2026, 12));
        Assert.Equal(D(2026, 12, 10), UsMarketCalendar.EsRollDate(2026, 12));
        // Kwiecień 2025: 3. piątek 18.04 to Wielki Piątek – wygasanie w czwartek 17.04.
        Assert.Equal(D(2025, 4, 17), UsMarketCalendar.MonthlyExpiration(2025, 4));
    }

    [Fact]
    public void VixExpiration_30DaysBeforeNextMonthThirdFriday()
    {
        // 3. piątek stycznia 2027 = 15.01.2027 → środa 16.12.2026.
        Assert.Equal(D(2026, 12, 16), UsMarketCalendar.VixExpiration(2026, 12));
    }

    [Fact]
    public void NthTradingDay_SkipsHolidays()
    {
        Assert.Equal(D(2026, 1, 2), UsMarketCalendar.NthTradingDay(2026, 1, 1)); // 1.01 święto
        Assert.Equal(D(2026, 6, 3), UsMarketCalendar.NthTradingDay(2026, 6, 3));
    }

    [Fact]
    public void RuleEvents_IncludeFomcCpiStyleTimesInEastern()
    {
        var events = UsMarketCalendar.RuleEvents(D(2026, 12, 1), D(2026, 12, 31));

        var fomc = Assert.Single(events, e => e.Id == "rules:fomc-2026-12-09");
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero), fomc.Start); // 14:00 ET (EST, UTC−5)
        Assert.Contains(events, e => e.Category == MarketEventCategory.Holiday && e.AllDay);
        Assert.Contains(events, e => e.Id == "rules:opex-2026-12" && e.Importance == 3);
        Assert.All(events, e => Assert.InRange(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, UsMarketCalendar.Eastern).DateTime),
            D(2026, 12, 1), D(2026, 12, 31)));
    }

    [Fact]
    public void Fomc2027_FromFedCalendar()
    {
        var events = UsMarketCalendar.RuleEvents(D(2027, 1, 1), D(2027, 12, 31));
        var decisions = events.Where(e => e.Id.StartsWith("rules:fomc-2027", StringComparison.Ordinal)).Select(e => e.Id).ToList();

        Assert.Equal(8, decisions.Count);
        Assert.Contains("rules:fomc-2027-01-27", decisions);
        Assert.Contains("rules:fomc-2027-11-17", decisions);
    }

    [Theory]
    [InlineData("15, 5", new[] { 15, 5 })]
    [InlineData("5;15 15", new[] { 15, 5 })]
    [InlineData("0", new[] { 0 })]
    public void LeadTimes_Parse(string text, int[] expected)
    {
        Assert.True(CalendarLeadTimes.TryParse(text, out var minutes));
        Assert.Equal(expected, minutes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("300")]
    [InlineData("1,2,3,4,5,6")]
    public void LeadTimes_RejectInvalid(string text) => Assert.False(CalendarLeadTimes.TryParse(text, out _));

    [Fact]
    public void Fred_ParsesReleaseDates()
    {
        var result = FredCalendarClient.Parse("""
            {"realtime_start":"2026-11-01","realtime_end":"2027-03-01","count":2,
             "release_dates":[{"release_id":10,"date":"2026-12-10"},{"release_id":10,"date":"2027-01-13"}]}
            """);

        Assert.Null(result.Error);
        Assert.Equal([D(2026, 12, 10), D(2027, 1, 13)], result.Dates);
    }

    [Fact]
    public void Fred_ReportsApiError()
    {
        var result = FredCalendarClient.Parse("""{"error_code":400,"error_message":"Bad Request.  The value for variable api_key is not registered."}""");

        Assert.NotNull(result.Error);
        Assert.Contains("api_key", result.Error);
    }

    [Fact]
    public void Ics_ParsesTimeZonesAllDayAndRecurrence()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//Test//EN
            BEGIN:VEVENT
            UID:cpi-1
            DTSTART;TZID=America/New_York:20261210T083000
            DTEND;TZID=America/New_York:20261210T090000
            SUMMARY:CPI
            END:VEVENT
            BEGIN:VEVENT
            UID:day-1
            DTSTART;VALUE=DATE:20261215
            DTEND;VALUE=DATE:20261216
            SUMMARY:Cały dzień
            END:VEVENT
            BEGIN:VEVENT
            UID:weekly
            DTSTART:20261203T133000Z
            DTEND:20261203T140000Z
            RRULE:FREQ=WEEKLY;COUNT=3
            SUMMARY:Wnioski o zasiłek
            END:VEVENT
            END:VCALENDAR
            """;

        var result = IcsCalendar.Parse(ics, "ics:test", MarketEventCategory.Imported, 2,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));

        Assert.Null(result.Error);
        var cpi = Assert.Single(result.Events, e => e.Title == "CPI");
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 13, 30, 0, TimeSpan.Zero), cpi.Start);
        Assert.Equal("ics:test:cpi-1", cpi.Id);
        Assert.True(Assert.Single(result.Events, e => e.Title == "Cały dzień").AllDay);
        var weekly = result.Events.Where(e => e.Title == "Wnioski o zasiłek").ToList();
        Assert.Equal(3, weekly.Count);
        Assert.Equal(3, weekly.Select(e => e.Id).Distinct().Count()); // każde wystąpienie – osobny identyfikator
    }

    [Fact]
    public void CheckIcsText_ExplainsHtmlInsteadOfCalendar()
    {
        const string html = "<!doctype html><html><head><title>Sign in</title></head></html>";

        Assert.Null(IcsCalendar.CheckIcsText("BEGIN:VCALENDAR\r\nEND:VCALENDAR", new Uri("https://calendar.google.com/x.ics")));
        Assert.Contains("Adres tajny", IcsCalendar.CheckIcsText(html, new Uri("https://accounts.google.com/v3/signin/identifier")));
        Assert.Contains("strona WWW", IcsCalendar.CheckIcsText(html, new Uri("https://example.com/cal")));
        Assert.Contains("plik nie jest kalendarzem", IcsCalendar.CheckIcsText(html, null));
    }

    [Fact]
    public void Ics_ExportRoundTrip()
    {
        var start = new DateTimeOffset(2026, 12, 10, 13, 30, 0, TimeSpan.Zero);
        MarketEvent[] events =
        [
            new("user:abc", MarketEvent.UserSource, "Mój termin", MarketEventCategory.User, 3, start, Notes: "notatka"),
            new("rules:holiday-2026-12-25", UsMarketCalendar.RulesSource, "Rynek zamknięty", MarketEventCategory.Holiday, 2,
                UsMarketCalendar.AtEastern(D(2026, 12, 25), 0, 0), AllDay: true),
        ];

        var text = IcsCalendar.Export(events);
        var back = IcsCalendar.Parse(text, "ics:back", MarketEventCategory.Imported, 2,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));

        Assert.Null(back.Error);
        Assert.Equal(start, Assert.Single(back.Events, e => e.Title == "Mój termin").Start);
        var holiday = Assert.Single(back.Events, e => e.Title == "Rynek zamknięty");
        Assert.True(holiday.AllDay);
        Assert.Equal(UsMarketCalendar.AtEastern(D(2026, 12, 25), 0, 0), holiday.Start);
    }

    [Fact]
    public void Wsh_ParsesEarningsDatesTolerantly()
    {
        const string json = """
            {"data":[
              {"event_type":"wshe_ed","index_date_type":"wshe_ed","index_date":"20270128","conid":265598,
               "data":{"earnings_date":"20270128","time_of_day":"AFTER_MARKET"}},
              {"event_type":"wshe_div","index_date":"20270210"},
              {"event_type":"wshe_ed","index_date":"2027-04-30"}
            ]}
            """;

        var earnings = MarketProfile.DataFeed.IB.WshEarningsParser.Parse(json, "AAPL");

        Assert.Equal(2, earnings.Count); // dywidenda pominięta
        Assert.Equal(D(2027, 1, 28), earnings[0].Date);
        Assert.True(earnings[0].AfterClose);
        Assert.Equal(D(2027, 4, 30), earnings[1].Date);
        Assert.Null(earnings[1].TimeOfDay);
        Assert.Empty(MarketProfile.DataFeed.IB.WshEarningsParser.Parse("nie json", "AAPL"));
    }

    [Fact]
    public void Store_ReplaceSourceKeepsHiddenAndRemovesStale()
    {
        var path = Path.Combine(Path.GetTempPath(), $"calendar-{Guid.NewGuid():N}.db");
        try
        {
            var store = new CalendarStore(path);
            var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var to = from.AddMonths(1);
            MarketEvent E(string key, int day) => new(MarketEvent.MakeId("fred", key), "fred", key, MarketEventCategory.Macro, 3,
                from.AddDays(day));

            store.ReplaceSource("fred", [E("cpi", 9), E("nfp", 4)], from, to);
            store.SetUserFields("fred:cpi", hidden: true, notes: "pomiń", special: false);
            store.Save(new MarketEvent("user:1", MarketEvent.UserSource, "własny", MarketEventCategory.User, 1, from.AddDays(2)));

            // Druga synchronizacja: NFP zniknęło ze źródła, CPI przesunięte o dzień.
            store.ReplaceSource("fred", [E("cpi", 10)], from, to);

            var events = store.Read(from, to);
            Assert.Equal(2, events.Count);
            var cpi = Assert.Single(events, e => e.Id == "fred:cpi");
            Assert.True(cpi.Hidden);
            Assert.Equal("pomiń", cpi.Notes);
            Assert.Equal(from.AddDays(10), cpi.Start);
            Assert.Contains(events, e => e.IsUser); // własny termin nietknięty przez synchronizację źródła

            // Usunięcie całego źródła – własny termin zostaje.
            Assert.Equal(1, store.DeleteSource("fred"));
            Assert.Single(store.Read(from, to), e => e.IsUser);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void Store_DeleteSourcesExceptRemovesOnlyInactiveIcsSources()
    {
        var path = Path.Combine(Path.GetTempPath(), $"calendar-{Guid.NewGuid():N}.db");
        try
        {
            var store = new CalendarStore(path);
            var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var to = from.AddMonths(1);
            MarketEvent E(string source, string key) => new(MarketEvent.MakeId(source, key), source, key, MarketEventCategory.Imported, 2,
                from.AddDays(3));

            store.ReplaceSource("ics:Google", [E("ics:Google", "a")], from, to);
            store.ReplaceSource("ics:Larry 100%", [E("ics:Larry 100%", "b")], from, to);
            store.ReplaceSource("fred:10", [E("fred:10", "cpi")], from, to);
            store.Save(new MarketEvent("user:1", MarketEvent.UserSource, "własny", MarketEventCategory.User, 1, from.AddDays(2)));

            // Aktywny tylko Google – wyłączony „Larry 100%” znika, FRED i własne terminy nietknięte.
            Assert.Equal(1, store.DeleteSourcesExcept(IcsCalendar.SourceFor(string.Empty), new HashSet<string> { "ics:Google" }));
            var sources = store.Read(from, to).Select(e => e.Source).Order().ToList();
            Assert.Equal(["fred:10", "ics:Google", MarketEvent.UserSource], sources);

            // Brak aktywnych kalendarzy ICS – znikają wszystkie.
            Assert.Equal(1, store.DeleteSourcesExcept("ics:", new HashSet<string>()));
            Assert.DoesNotContain(store.Read(from, to), e => e.Source.StartsWith("ics:", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void CalendarBarIndex_PicksBarOfEvent()
    {
        static Bar B(DateTimeOffset t) => new(t, 1, 1, 1, 1, 0);
        static DateTimeOffset Utc(int m, int d, int h = 0, int min = 0) => new(2026, m, d, h, min, 0, TimeSpan.Zero);

        // Świece dzienne pn–pt 23–27.11 (czw. 26.11 – święto, brak świecy).
        var daily = new[] { B(Utc(11, 23)), B(Utc(11, 24)), B(Utc(11, 25)), B(Utc(11, 27)) };
        Assert.Equal(1, CalendarBarIndex.Find(daily, BarInterval.Day, default, D(2026, 11, 24), allDay: true));
        Assert.Equal(3, CalendarBarIndex.Find(daily, BarInterval.Day, default, D(2026, 11, 26), allDay: true)); // święto → następna
        Assert.Null(CalendarBarIndex.Find(daily, BarInterval.Day, default, D(2026, 12, 7), allDay: true));      // po ostatniej świecy

        // Tygodniowe: świeca z poniedziałkiem tygodnia wydarzenia.
        var weekly = new[] { B(Utc(11, 16)), B(Utc(11, 23)), B(Utc(11, 30)) };
        Assert.Equal(1, CalendarBarIndex.Find(weekly, BarInterval.Week, default, D(2026, 11, 25), allDay: true));

        // 30 min (SPX, 9:30–16:00 ET = 14:30–21:00 UTC w grudniu).
        var intraday = Enumerable.Range(0, 13).Select(i => B(Utc(12, 2, 14, 30).AddMinutes(30 * i))).ToArray();
        var cpi = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(-5));
        Assert.Equal(1, CalendarBarIndex.Find(intraday, BarInterval.Minutes30, cpi, D(2026, 12, 2), allDay: false));
        var preOpen = new DateTimeOffset(2026, 12, 2, 8, 30, 0, TimeSpan.FromHours(-5));
        Assert.Equal(0, CalendarBarIndex.Find(intraday, BarInterval.Minutes30, preOpen, D(2026, 12, 2), allDay: false)); // przed sesją → pierwsza świeca dnia
        Assert.Equal(0, CalendarBarIndex.Find(intraday, BarInterval.Minutes30, default, D(2026, 12, 2), allDay: true));
        Assert.Null(CalendarBarIndex.Find(intraday, BarInterval.Minutes30, default, D(2026, 12, 3), allDay: true));
    }

    [Fact]
    public void Store_OnChartChoiceSurvivesSyncAndOldDatabaseIsMigrated()
    {
        var path = Path.Combine(Path.GetTempPath(), $"calendar-{Guid.NewGuid():N}.db");
        try
        {
            // Baza z wcześniejszej wersji – tabela bez kolumny on_chart.
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var create = connection.CreateCommand();
                create.CommandText = """
                    CREATE TABLE calendar_events (id TEXT NOT NULL PRIMARY KEY, source TEXT NOT NULL, title TEXT NOT NULL,
                        category TEXT NOT NULL, importance INTEGER NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER,
                        all_day INTEGER NOT NULL, symbol TEXT, notes TEXT NOT NULL DEFAULT '', hidden INTEGER NOT NULL DEFAULT 0,
                        updated_at TEXT NOT NULL)
                    """;
                create.ExecuteNonQuery();
            }

            var store = new CalendarStore(path);
            var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var to = from.AddMonths(1);
            MarketEvent E(string key, int importance) => new(MarketEvent.MakeId("ics:G", key), "ics:G", key, MarketEventCategory.Imported,
                importance, from.AddDays(3), AllDay: true);

            store.ReplaceSource("ics:G", [E("a", 1), E("b", 2), E("c", 3)], from, to);
            Assert.All(store.Read(from, to), e => Assert.Null(e.OnChart)); // domyślnie – wg wagi z ustawień

            Assert.Equal(2, store.SetOnChart(["ics:G:a", "ics:G:b"], true));
            store.SetOnChart(["ics:G:c"], false);
            store.ReplaceSource("ics:G", [E("a", 1), E("b", 2), E("c", 3)], from, to); // ponowna synchronizacja

            var events = store.Read(from, to).ToDictionary(e => e.Title);
            Assert.True(events["a"].OnChart);
            Assert.True(events["b"].OnChart);
            Assert.False(events["c"].OnChart);

            store.SetOnChart(["ics:G:a"], null);
            Assert.Null(store.Read(from, to).Single(e => e.Title == "a").OnChart);

            // Własny termin – Save zapisuje wybór.
            store.Save(new MarketEvent("user:1", MarketEvent.UserSource, "własny", MarketEventCategory.User, 1, from.AddDays(2), OnChart: false));
            Assert.False(store.Read(from, to).Single(e => e.IsUser).OnChart);

            // Szczególnie ważne (★★★★): ustawia użytkownik, zostaje po synchronizacji (źródło nadal podaje 2).
            store.SetUserFields("ics:G:b", hidden: false, notes: "uwaga", special: true);
            store.ReplaceSource("ics:G", [E("a", 1), E("b", 2), E("c", 3)], from, to);
            var b = store.Read(from, to).Single(e => e.Title == "b");
            Assert.Equal(MarketEvent.SpecialImportance, b.Importance);
            Assert.True(b.IsSpecial);
            Assert.Equal("★★★★", b.Stars);
            store.SetUserFields("ics:G:b", hidden: false, notes: "", special: false);
            Assert.Equal(2, store.Read(from, to).Single(e => e.Title == "b").Importance);

            // Szybkie oznaczanie z listy (kolumna ★★★★) – też przeżywa synchronizację.
            Assert.Equal(1, store.SetSpecial(["ics:G:c"], true));
            store.ReplaceSource("ics:G", [E("a", 1), E("b", 2), E("c", 3)], from, to);
            Assert.True(store.Read(from, to).Single(e => e.Title == "c").IsSpecial);
            store.SetSpecial(["ics:G:c"], false);
            Assert.Equal(3, store.Read(from, to).Single(e => e.Title == "c").Importance);

            // Własny termin z wagą 4 – zapis i odczyt.
            store.Save(new MarketEvent("user:2", MarketEvent.UserSource, "ważny", MarketEventCategory.User, MarketEvent.SpecialImportance, from.AddDays(4)));
            Assert.True(store.Read(from, to).Single(e => e.Id == "user:2").IsSpecial);

            // Cała seria: wszystkie wystąpienia tej samej nazwy z tego samego źródła (także minione); inne źródło i inne
            // tytuły bez zmian.
            MarketEvent At(string source, string key, string title, int day) =>
                new(MarketEvent.MakeId(source, key), source, title, MarketEventCategory.Imported, 2, from.AddDays(day), AllDay: true);
            store.ReplaceSource("ics:L", [At("ics:L", "x1", "92.31", 5), At("ics:L", "x2", "92.31", 9), At("ics:L", "y", "inne", 9)], from, to);
            store.ReplaceSource("ics:M", [At("ics:M", "x", "92.31", 9)], from, to);
            Assert.Equal(2, store.SetSpecialSeries("ics:L", "92.31", true));
            var special = store.Read(from, to).Where(e => e.IsSpecial && e.Source != MarketEvent.UserSource).Select(e => e.Id).Order();
            Assert.Equal(["ics:L:x1", "ics:L:x2"], special);
            Assert.Equal(2, store.SetSpecialSeries("ics:L", "92.31", false));
            Assert.DoesNotContain(store.Read(from, to), e => e.Source == "ics:L" && e.IsSpecial);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }
}
