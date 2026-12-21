using Haayaa.Core.Calendars;

namespace Haayaa.Core.Tests;

internal static class Zones
{
    /// <summary>Paris (heure d'été du dernier dimanche de mars au dernier dimanche d'octobre).</summary>
    public static TimeZoneInfo Paris { get; } = TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Paris", out var tz)
        ? tz
        : TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");

    public static string Ics(params string[] lines) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Tests//FR\r\n" + string.Join("\r\n", lines) + "\r\nEND:VCALENDAR\r\n";

    public static string Event(params string[] lines) => "BEGIN:VEVENT\r\n" + string.Join("\r\n", lines) + "\r\nEND:VEVENT";
}

public class IcsParserTests
{
    [Fact]
    public void Parse_ReadsNameEventsAndEscapedText()
    {
        var cal = IcsParser.Parse(Zones.Ics(
            "X-WR-CALNAME:Agenda de l\\, équipe",
            Zones.Event(
                "UID:a1",
                "SUMMARY:Point d'équipe\\; ordre du jour\\nsuite",
                "LOCATION:Salle 2\\, bâtiment B",
                "DTSTART:20261215T080000Z",
                "DTEND:20261215T090000Z")));

        Assert.Equal("Agenda de l, équipe", cal.Name);
        var ev = Assert.Single(cal.Events);
        Assert.Equal("a1", ev.Uid);
        Assert.Equal("Point d'équipe; ordre du jour\nsuite", ev.Summary);
        Assert.Equal("Salle 2, bâtiment B", ev.Location);
        Assert.True(ev.Start.IsUtc);
        Assert.Equal(new DateTime(2026, 12, 15, 8, 0, 0), ev.Start.Value);
    }

    [Fact]
    public void Parse_UnfoldsLongLines()
    {
        // Les lignes de plus de 75 octets sont repliées : la suite commence par une espace (ou une tabulation).
        var cal = IcsParser.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nSUMMARY:Réunion d'é\r\n quipe du\r\n\t lundi\r\nDTSTART;VALUE=DATE:\r\n 20261224\r\nEND:VEVENT\r\nEND:VCALENDAR");
        var ev = Assert.Single(cal.Events);
        Assert.Equal("Réunion d'équipe du lundi", ev.Summary);
        Assert.True(ev.IsAllDay);
    }

    [Fact]
    public void Parse_ReadsDateKinds_AndQuotedParameters()
    {
        var cal = IcsParser.Parse(Zones.Ics(
            Zones.Event("UID:d", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261225"),
            Zones.Event("UID:z", "DTSTART;TZID=Europe/Paris:20261224T183000", "DURATION:PT1H30M"),
            Zones.Event("UID:q", "DTSTART;TZID=\"(UTC+01:00) Amsterdam, Berlin: Rome\":20261224T1830", "DTEND;TZID=\"(UTC+01:00) Amsterdam, Berlin: Rome\":20261224T1930"),
            Zones.Event("UID:f", "DTSTART:20261224T183000")));

        Assert.Equal(4, cal.Events.Count);
        Assert.True(cal.Events[0].Start.IsDate);
        Assert.Equal(new DateTime(2026, 12, 24), cal.Events[0].Start.Value);
        Assert.Equal("Europe/Paris", cal.Events[1].Start.TzId);
        Assert.Equal(TimeSpan.FromMinutes(90), cal.Events[1].Duration);
        Assert.Equal("(UTC+01:00) Amsterdam, Berlin: Rome", cal.Events[2].Start.TzId);
        Assert.Equal(new DateTime(2026, 12, 24, 18, 30, 0), cal.Events[2].Start.Value);
        Assert.Null(cal.Events[3].Start.TzId);
        Assert.False(cal.Events[3].Start.IsUtc);
    }

    [Fact]
    public void Parse_SkipsEventsWithoutStart_AndGarbage()
    {
        var cal = IcsParser.Parse(Zones.Ics(
            "ligne sans deux-points",
            Zones.Event("UID:nostart", "SUMMARY:Sans date"),
            Zones.Event("UID:bad", "DTSTART:pas-une-date"),
            Zones.Event("UID:ok", "SUMMARY:Bon", "DTSTART:20261201T100000Z", "STATUS:CANCELLED")));

        var ev = Assert.Single(cal.Events);
        Assert.Equal("ok", ev.Uid);
        Assert.True(ev.IsCancelled);
    }

    [Theory]
    [InlineData("PT1H30M", 90)]
    [InlineData("P1D", 1440)]
    [InlineData("P1W", 10080)]
    [InlineData("P1DT2H", 1560)]
    [InlineData("-PT15M", -15)]
    [InlineData("PT0S", 0)]
    public void ParseDuration_ReadsIsoDurations(string text, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), IcsParser.ParseDuration(text));
    }

    [Fact]
    public void Parse_ReadsExceptionsAndTimeZoneDefinitions()
    {
        var cal = IcsParser.Parse(Zones.Ics(
            "BEGIN:VTIMEZONE",
            "TZID:Customized Time Zone",
            "BEGIN:STANDARD",
            "DTSTART:16010101T030000",
            "TZOFFSETFROM:+0200",
            "TZOFFSETTO:+0100",
            "RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=10",
            "END:STANDARD",
            "BEGIN:DAYLIGHT",
            "DTSTART:16010101T020000",
            "TZOFFSETFROM:+0100",
            "TZOFFSETTO:+0200",
            "RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=3",
            "END:DAYLIGHT",
            "END:VTIMEZONE",
            Zones.Event("UID:r", "DTSTART;TZID=Customized Time Zone:20261201T100000", "RRULE:FREQ=DAILY;COUNT=5",
                "EXDATE;TZID=Customized Time Zone:20261202T100000,20261203T100000", "RDATE;VALUE=DATE:20261224")));

        var zone = Assert.Single(cal.TimeZones.Values);
        Assert.Equal("Customized Time Zone", zone.Id);
        Assert.Equal(2, zone.Parts.Count);
        Assert.Equal(TimeSpan.FromHours(2), zone.Parts.Single(p => p.IsDaylight).OffsetTo);
        var ev = Assert.Single(cal.Events);
        Assert.Equal(2, ev.ExceptionDates.Count);
        Assert.Single(ev.RecurrenceDates);
        Assert.Equal("FREQ=DAILY;COUNT=5", ev.RecurrenceRule);
    }
}

public class RecurrenceRuleTests
{
    private static List<DateTime> Run(string rule, DateTime start, DateTime? until = null, int years = 3) =>
        RecurrenceRule.Parse(rule)!.Occurrences(start, until, start.AddYears(years)).ToList();

    private static DateTime D(int y, int m, int d, int h = 9) => new(y, m, d, h, 0, 0);

    [Fact]
    public void Weekly_WithDays_AndCount()
    {
        Assert.Equal(new[] { D(2026, 1, 5), D(2026, 1, 7), D(2026, 1, 12), D(2026, 1, 14), D(2026, 1, 19) },
            Run("FREQ=WEEKLY;BYDAY=MO,WE;COUNT=5", D(2026, 1, 5)));
    }

    [Theory]
    // Exemples de la RFC 5545 : le début de semaine (WKST) change les occurrences d'une règle bihebdomadaire.
    [InlineData("MO", 5, 10, 19, 24)]
    [InlineData("SU", 5, 17, 19, 31)]
    public void Weekly_Interval_DependsOnWeekStart(string wkst, int a, int b, int c, int d)
    {
        Assert.Equal(new[] { D(1997, 8, a), D(1997, 8, b), D(1997, 8, c), D(1997, 8, d) },
            Run($"FREQ=WEEKLY;INTERVAL=2;COUNT=4;BYDAY=TU,SU;WKST={wkst}", D(1997, 8, 5)));
    }

    [Fact]
    public void Monthly_LastFriday()
    {
        Assert.Equal(new[] { D(2026, 1, 30), D(2026, 2, 27), D(2026, 3, 27) }, Run("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3", D(2026, 1, 30)));
    }

    [Fact]
    public void Monthly_Day31_SkipsShortMonths()
    {
        var expected = new[] { D(2026, 1, 31), D(2026, 3, 31), D(2026, 5, 31), D(2026, 7, 31) };
        Assert.Equal(expected, Run("FREQ=MONTHLY;COUNT=4", D(2026, 1, 31)));
        Assert.Equal(expected, Run("FREQ=MONTHLY;BYMONTHDAY=31;COUNT=4", D(2026, 1, 31)));
    }

    [Fact]
    public void Monthly_LastDay_AndLastWeekday()
    {
        Assert.Equal(new[] { D(2026, 1, 31), D(2026, 2, 28), D(2026, 3, 31) }, Run("FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=3", D(2026, 1, 31)));
        Assert.Equal(new[] { D(2026, 1, 30), D(2026, 2, 27), D(2026, 3, 31) },
            Run("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3", D(2026, 1, 30)));
    }

    [Fact]
    public void Monthly_SecondTuesday_RestOfFirstMonthIncluded()
    {
        // DTSTART le 1er : le deuxième mardi du même mois est la deuxième occurrence.
        Assert.Equal(new[] { D(2026, 9, 1), D(2026, 9, 8), D(2026, 10, 13) }, Run("FREQ=MONTHLY;BYDAY=2TU;COUNT=3", D(2026, 9, 1)));
    }

    [Fact]
    public void Yearly_Birthday_AndNthWeekday()
    {
        var birthdays = Run("FREQ=YEARLY", new DateTime(1990, 3, 15), years: 40);
        Assert.Contains(new DateTime(2026, 3, 15), birthdays);
        Assert.Equal(new[] { D(2026, 11, 26), D(2027, 11, 25) }, Run("FREQ=YEARLY;BYMONTH=11;BYDAY=4TH;COUNT=2", D(2026, 11, 26)));
        // 29 février : seulement les années bissextiles.
        Assert.Equal(new[] { new DateTime(2024, 2, 29), new DateTime(2028, 2, 29) }, Run("FREQ=YEARLY;COUNT=2", new DateTime(2024, 2, 29), years: 10));
    }

    [Fact]
    public void Daily_Interval_StopsAtUntil()
    {
        Assert.Equal(new[] { D(2026, 12, 1), D(2026, 12, 3), D(2026, 12, 5) },
            Run("FREQ=DAILY;INTERVAL=2", D(2026, 12, 1), until: D(2026, 12, 5)));
    }

    [Fact]
    public void Daily_ByDay_WorkingDays()
    {
        Assert.Equal(new[] { D(2026, 12, 18), D(2026, 12, 21), D(2026, 12, 22) },
            Run("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=3", D(2026, 12, 18)));
    }

    [Fact]
    public void Parse_RejectsUnsupportedRules()
    {
        Assert.Null(RecurrenceRule.Parse(null));
        Assert.Null(RecurrenceRule.Parse(""));
        Assert.Null(RecurrenceRule.Parse("FREQ=HOURLY;COUNT=3"));
        Assert.Null(RecurrenceRule.Parse("COUNT=3"));
        var rule = RecurrenceRule.Parse("FREQ=WEEKLY;UNTIL=20261231T235959Z;BYDAY=1MO,-2FR;WKST=SU");
        Assert.NotNull(rule);
        Assert.True(rule!.Until!.Value.IsUtc);
        Assert.Equal(DayOfWeek.Sunday, rule.WeekStart);
        Assert.Equal(new[] { (1, DayOfWeek.Monday), (-2, DayOfWeek.Friday) }, rule.ByDay);
    }
}

public class CalendarExpanderTests
{
    private static List<CalendarOccurrence> Expand(string ics, DateTime from, DateTime to, TimeZoneInfo local) =>
        CalendarExpander.Expand(IcsParser.Parse(ics), from, to, local);

    [Fact]
    public void ZonedUtcAndFloatingTimes_AreShownInLocalTime()
    {
        var ics = Zones.Ics(
            Zones.Event("UID:paris", "SUMMARY:Paris", "DTSTART;TZID=Europe/Paris:20260615T090000", "DTEND;TZID=Europe/Paris:20260615T100000"),
            Zones.Event("UID:utc", "SUMMARY:UTC", "DTSTART:20260615T120000Z", "DURATION:PT30M"),
            Zones.Event("UID:float", "SUMMARY:Flottant", "DTSTART:20260615T150000"));

        var inUtc = Expand(ics, new DateTime(2026, 6, 15), new DateTime(2026, 6, 16), TimeZoneInfo.Utc);
        Assert.Equal(new[] { "Paris", "UTC", "Flottant" }, inUtc.Select(o => o.Title));
        Assert.Equal(new DateTime(2026, 6, 15, 7, 0, 0), inUtc[0].Start); // heure d'été : UTC+2
        Assert.Equal(new DateTime(2026, 6, 15, 8, 0, 0), inUtc[0].End);
        Assert.Equal(new DateTime(2026, 6, 15, 12, 30, 0), inUtc[1].End);
        Assert.Equal(new DateTime(2026, 6, 15, 15, 0, 0), inUtc[2].Start);
        Assert.Equal(inUtc[2].Start, inUtc[2].End);

        var inParis = Expand(ics, new DateTime(2026, 6, 15), new DateTime(2026, 6, 16), Zones.Paris);
        Assert.Equal(new DateTime(2026, 6, 15, 9, 0, 0), inParis[0].Start);
        Assert.Equal(new DateTime(2026, 6, 15, 14, 0, 0), inParis[1].Start);
        Assert.Equal(new DateTime(2026, 6, 15, 15, 0, 0), inParis[2].Start); // heure flottante : inchangée
    }

    [Fact]
    public void WeeklyMeeting_KeepsItsWallClockAcrossDaylightSaving()
    {
        // Lundi 23 mars 2026, 9 h à Paris ; l'heure d'été commence le dimanche 29 mars.
        var ics = Zones.Ics(Zones.Event("UID:w", "SUMMARY:Hebdo", "DTSTART;TZID=Europe/Paris:20260323T090000",
            "DTEND;TZID=Europe/Paris:20260323T093000", "RRULE:FREQ=WEEKLY;COUNT=3"));

        var inUtc = Expand(ics, new DateTime(2026, 3, 1), new DateTime(2026, 5, 1), TimeZoneInfo.Utc);
        Assert.Equal(new[] { new DateTime(2026, 3, 23, 8, 0, 0), new DateTime(2026, 3, 30, 7, 0, 0), new DateTime(2026, 4, 6, 7, 0, 0) },
            inUtc.Select(o => o.Start));

        var inParis = Expand(ics, new DateTime(2026, 3, 1), new DateTime(2026, 5, 1), Zones.Paris);
        Assert.All(inParis, o => Assert.Equal(new TimeSpan(9, 0, 0), o.Start.TimeOfDay));
        Assert.All(inParis, o => Assert.Equal(TimeSpan.FromMinutes(30), o.End - o.Start));
    }

    [Fact]
    public void ExceptionsMovedAndCancelledOccurrences_AreApplied()
    {
        var ics = Zones.Ics(
            Zones.Event("UID:s", "SUMMARY:Daily", "DTSTART;TZID=Europe/Paris:20261201T100000", "DURATION:PT15M",
                "RRULE:FREQ=DAILY;COUNT=5", "EXDATE:20261202T090000Z"),
            Zones.Event("UID:s", "SUMMARY:Daily déplacé", "RECURRENCE-ID;TZID=Europe/Paris:20261203T100000",
                "DTSTART;TZID=Europe/Paris:20261203T150000", "DTEND;TZID=Europe/Paris:20261203T153000"),
            Zones.Event("UID:s", "SUMMARY:Daily", "RECURRENCE-ID;TZID=Europe/Paris:20261204T100000",
                "DTSTART;TZID=Europe/Paris:20261204T100000", "STATUS:CANCELLED"));

        var result = Expand(ics, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), Zones.Paris);
        Assert.Equal(new[]
        {
            new DateTime(2026, 12, 1, 10, 0, 0),
            new DateTime(2026, 12, 3, 15, 0, 0),
            new DateTime(2026, 12, 5, 10, 0, 0),
        }, result.Select(o => o.Start));
        Assert.Equal("Daily déplacé", result[1].Title);
    }

    [Fact]
    public void AllDayEvents_SpanDates_AndComeFirst()
    {
        var ics = Zones.Ics(
            Zones.Event("UID:x", "SUMMARY:Réveillon", "DTSTART:20261224T190000"),
            Zones.Event("UID:h", "SUMMARY:Vacances", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261227"),
            Zones.Event("UID:o", "SUMMARY:Hors période", "DTSTART;VALUE=DATE:20261201"));

        // La période ne couvre que le 25 : l'événement de plusieurs jours la chevauche.
        var day25 = Expand(ics, new DateTime(2026, 12, 25), new DateTime(2026, 12, 26), Zones.Paris);
        var holiday = Assert.Single(day25);
        Assert.True(holiday.AllDay);
        Assert.Equal(new DateTime(2026, 12, 24), holiday.Start);
        Assert.Equal(new DateTime(2026, 12, 27), holiday.End);

        var day24 = Expand(ics, new DateTime(2026, 12, 24), new DateTime(2026, 12, 25), TimeZoneInfo.Utc);
        Assert.Equal(new[] { "Vacances", "Réveillon" }, day24.Select(o => o.Title));
    }

    [Fact]
    public void LongRunningSeries_StillReachTheRequestedPeriod()
    {
        var ics = Zones.Ics(
            Zones.Event("UID:b", "SUMMARY:Anniversaire", "DTSTART;VALUE=DATE:19800310", "RRULE:FREQ=YEARLY"),
            Zones.Event("UID:d", "SUMMARY:Médicament", "DTSTART:20000101T080000", "RRULE:FREQ=DAILY"));

        var march = Expand(ics, new DateTime(2026, 3, 1), new DateTime(2026, 4, 1), Zones.Paris);
        Assert.Equal(31, march.Count(o => o.Title == "Médicament"));
        var birthday = Assert.Single(march, o => o.Title == "Anniversaire");
        Assert.Equal(new DateTime(2026, 3, 10), birthday.Start);
    }

    [Fact]
    public void AllDaySeries_WithUtcUntil_StopsOnTheLastDay()
    {
        // Google : journée entière chaque semaine, fin exprimée en UTC (minuit à Paris = 23 h UTC la veille).
        var ics = Zones.Ics(Zones.Event("UID:g", "SUMMARY:Sport", "DTSTART;VALUE=DATE:20261201", "DTEND;VALUE=DATE:20261202",
            "RRULE:FREQ=WEEKLY;UNTIL=20261214T230000Z"));

        var result = Expand(ics, new DateTime(2026, 12, 1), new DateTime(2027, 1, 1), Zones.Paris);
        Assert.Equal(new[] { new DateTime(2026, 12, 1), new DateTime(2026, 12, 8), new DateTime(2026, 12, 15) }, result.Select(o => o.Start));
    }

    [Fact]
    public void UnknownZoneId_UsesTheFileDefinition()
    {
        var ics = Zones.Ics(
            "BEGIN:VTIMEZONE",
            "TZID:Fuseau personnalisé",
            "BEGIN:STANDARD",
            "DTSTART:16010101T030000",
            "TZOFFSETFROM:+0200",
            "TZOFFSETTO:+0100",
            "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=10",
            "END:STANDARD",
            "BEGIN:DAYLIGHT",
            "DTSTART:16010101T020000",
            "TZOFFSETFROM:+0100",
            "TZOFFSETTO:+0200",
            "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=3",
            "END:DAYLIGHT",
            "END:VTIMEZONE",
            Zones.Event("UID:w", "SUMMARY:Hiver", "DTSTART;TZID=Fuseau personnalisé:20260115T090000"),
            Zones.Event("UID:s", "SUMMARY:Été", "DTSTART;TZID=Fuseau personnalisé:20260701T090000"),
            Zones.Event("UID:c", "SUMMARY:Après le changement", "DTSTART;TZID=Fuseau personnalisé:20261025T090000"));

        var result = Expand(ics, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), TimeZoneInfo.Utc);
        Assert.Equal(new[]
        {
            new DateTime(2026, 1, 15, 8, 0, 0),
            new DateTime(2026, 7, 1, 7, 0, 0),
            new DateTime(2026, 10, 25, 8, 0, 0),
        }, result.Select(o => o.Start));
    }

    [Theory]
    [InlineData("Europe/Paris")]
    [InlineData("Romance Standard Time")]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    public void SystemZones_AreFoundByIanaOrWindowsId(string id)
    {
        Assert.NotNull(IcsTimeZones.FindSystemZone(id));
    }

    [Fact]
    public void UnknownZoneWithoutDefinition_IsReadAsLocalTime()
    {
        Assert.Null(IcsTimeZones.FindSystemZone("Nulle part/Inconnu"));
        var ics = Zones.Ics(Zones.Event("UID:u", "DTSTART;TZID=Nulle part/Inconnu:20261215T090000"));
        var result = Expand(ics, new DateTime(2026, 12, 15), new DateTime(2026, 12, 16), Zones.Paris);
        Assert.Equal(new DateTime(2026, 12, 15, 9, 0, 0), Assert.Single(result).Start);
    }
}

public class CalendarAddressTests
{
    [Theory]
    [InlineData("webcal://p01-calendars.icloud.com/published/2/abc", "https://p01-calendars.icloud.com/published/2/abc")]
    [InlineData("  https://calendar.google.com/calendar/ical/x%40gmail.com/private-abc/basic.ics ", "https://calendar.google.com/calendar/ical/x%40gmail.com/private-abc/basic.ics")]
    [InlineData("WEBCALS://example.org/a.ics", "https://example.org/a.ics")]
    [InlineData("http://example.org/a.ics", "http://example.org/a.ics")]
    public void Normalize_AcceptsHttpAndWebcal(string input, string expected)
    {
        Assert.Equal(expected, CalendarAddress.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("calendar.google.com/agenda.ics")]
    [InlineData("file:///C:/agenda.ics")]
    [InlineData("ftp://example.org/a.ics")]
    [InlineData("javascript:alert(1)")]
    public void Normalize_RejectsOtherAddresses(string? input)
    {
        Assert.Null(CalendarAddress.Normalize(input));
    }

    [Fact]
    public void Host_KeepsOnlyTheServerName()
    {
        // Le chemin d'une adresse secrète contient l'adresse e-mail et une clé : jamais affiché ni journalisé.
        Assert.Equal("calendar.google.com", CalendarAddress.Host("https://calendar.google.com/calendar/ical/x%40gmail.com/private-abc/basic.ics"));
        Assert.Equal("adresse inconnue", CalendarAddress.Host("pas une adresse"));
    }

    [Fact]
    public void LooksLikeICalendar_RejectsWebPages()
    {
        Assert.True(CalendarAddress.LooksLikeICalendar("\r\nBEGIN:VCALENDAR\r\nVERSION:2.0"));
        Assert.True(CalendarAddress.LooksLikeICalendar("begin:vcalendar"));
        Assert.False(CalendarAddress.LooksLikeICalendar("<!DOCTYPE html><html><body>Google Agenda</body></html>"));
        Assert.False(CalendarAddress.LooksLikeICalendar(string.Empty));
    }
}

public class CalendarSettingsTests
{
    [Fact]
    public void Normalize_DropsInvalidOrDuplicateIds_AndFixesNamesAndColors()
    {
        var settings = new Haayaa.Core.Settings.CalendarSettings
        {
            Sources =
            {
                new() { Id = "abc123", Name = "  Perso  ", Color = "#12ABef" },
                new() { Id = "abc123", Name = "Doublon" },
                new() { Id = "../evil", Name = "Chemin" },
                new() { Id = "ABC", Name = "Majuscules" },
                new() { Id = "ok2", Name = "", Color = "red", Url = " " },
            },
        };

        settings.Normalize();

        Assert.Equal(new[] { "abc123", "ok2" }, settings.Sources.Select(s => s.Id));
        Assert.Equal("Perso", settings.Sources[0].Name);
        Assert.Equal("#12ABef", settings.Sources[0].Color);
        Assert.Equal("Agenda", settings.Sources[1].Name);
        Assert.Equal(Haayaa.Core.Settings.CalendarSource.DefaultColor, settings.Sources[1].Color);
        Assert.Null(settings.Sources[1].Url);
    }

    [Fact]
    public void Normalize_KeepsAtMostTwentySources()
    {
        var settings = new Haayaa.Core.Settings.CalendarSettings();
        for (var i = 0; i < 30; i++)
        {
            settings.Sources.Add(new() { Id = "c" + i, Name = "Agenda " + i });
        }

        settings.Normalize();
        Assert.Equal(Haayaa.Core.Settings.CalendarSettings.MaxSources, settings.Sources.Count);
    }
}
