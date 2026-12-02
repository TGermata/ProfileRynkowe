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
            store.SetUserFields("fred:cpi", hidden: true, notes: "pomiń");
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
}
