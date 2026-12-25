using Agenda.Core;

namespace Agenda.Tests;

public class IcsTests
{
    static readonly DateTime Now = new(2026, 12, 3, 9, 0, 0);

    [Fact]
    public void A_built_event_reads_back_the_same()
    {
        var d = new EventDraft("Tandläkare", new(2026, 12, 4, 14, 30, 0), new(2026, 12, 4, 15, 30, 0), false, "Mölndal", "Ta med kortet");
        var ics = Ics.Build(d, "abc", "Europe/Stockholm", Now);
        var e = Assert.Single(Ics.Occurrences(ics, "work", "/work/abc.ics", "\"1\"", new(2026, 12, 1), new(2026, 12, 31)));
        Assert.Equal(("abc", "Tandläkare", "Mölndal", "Ta med kortet"), (e.Uid, e.Title, e.Location, e.Notes));
        Assert.Equal(d.Start, e.Start);
        Assert.Equal(d.End, e.End);
        Assert.False(e.AllDay);
        Assert.False(e.Recurring);
    }

    [Fact]
    public void An_all_day_event_ends_the_day_after()
    {
        var d = new EventDraft("Deadline", new(2026, 12, 10), new(2026, 12, 10), true);
        var ics = Ics.Build(d, "x", "Europe/Stockholm", Now);
        Assert.Contains("DTSTART;VALUE=DATE:20261210", ics);
        Assert.Contains("DTEND;VALUE=DATE:20261211", ics);
        var e = Assert.Single(Ics.Occurrences(ics, "work", "/x.ics", null, new(2026, 12, 1), new(2026, 12, 31)));
        Assert.True(e.AllDay);
        Assert.Equal(new DateTime(2026, 12, 10), e.Start);
        Assert.Equal(new DateTime(2026, 12, 11), e.End);
    }

    [Fact]
    public void A_weekly_event_shows_once_a_week_and_stops_at_the_end()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:test
            BEGIN:VEVENT
            UID:gym
            DTSTAMP:20261101T000000Z
            DTSTART:20261102T170000
            DTEND:20261102T180000
            RRULE:FREQ=WEEKLY
            SUMMARY:Gym
            END:VEVENT
            END:VCALENDAR
            """;
        var list = Ics.Occurrences(ics, "home", "/gym.ics", null, new(2026, 12, 1), new(2026, 12, 15));
        Assert.Equal([new(2026, 12, 7, 17, 0, 0), new(2026, 12, 14, 17, 0, 0)], list.Select(e => e.Start));
        Assert.All(list, e => Assert.True(e.Recurring));
    }

    [Theory]
    [InlineData(60, "TRIGGER:-PT60M")]
    [InlineData(0, "TRIGGER:PT0S")]
    public void An_event_can_ring(int minutes, string trigger)
    {
        var d = new EventDraft("Call home; now", new(2026, 12, 4, 17, 0, 0), new(2026, 12, 4, 17, 15, 0), false, RingMinutes: minutes);
        var ics = Ics.Build(d, "ring", "Europe/Stockholm", Now);
        var e = ics[ics.IndexOf("BEGIN:VEVENT", StringComparison.Ordinal)..ics.IndexOf("END:VEVENT", StringComparison.Ordinal)]; // in the event, not in the time zone
        Assert.Contains(trigger, e);
        Assert.Contains(@"DESCRIPTION:Call home\; now", e);
        Assert.Equal(d.Start, Assert.Single(Ics.Occurrences(ics, "work", "/r.ics", null, new(2026, 12, 1), new(2026, 12, 31))).Start);
        // Moving it keeps the ring, and it goes along with the new time.
        Assert.Contains(trigger, Ics.Update(ics, d with { Start = new(2026, 12, 5, 10, 0, 0), End = new(2026, 12, 5, 10, 15, 0) }, "Europe/Stockholm", Now));
        Assert.DoesNotContain("VALARM", Ics.Build(d with { AllDay = true }, "day", "Europe/Stockholm", Now));
        Assert.DoesNotContain("VALARM", Ics.Build(d with { RingMinutes = null }, "none", "Europe/Stockholm", Now));
    }

    [Theory]
    [InlineData("daily", "4 5 6 7 8 9 10 11 12 13 14 15 16 17")]
    [InlineData("weekdays", "4 7 8 9 10 11 14 15 16 17")] // the 4th is a Friday
    [InlineData("weekly", "4 11")]
    [InlineData("monthly", "4")]
    public void An_event_can_come_back(string repeat, string days)
    {
        var d = new EventDraft("Vitamins", new(2026, 12, 4, 8, 0, 0), new(2026, 12, 4, 8, 15, 0), false, RingMinutes: 0, Repeat: repeat);
        var ics = Ics.Build(d, "again", "Europe/Stockholm", Now);
        var list = Ics.Occurrences(ics, "home", "/a.ics", null, new(2026, 12, 1), new(2026, 12, 18));
        Assert.Equal(days, string.Join(' ', list.Select(e => e.Start.Day)));
        Assert.All(list, e => { Assert.True(e.Recurring); Assert.Equal(new TimeSpan(8, 0, 0), e.Start.TimeOfDay); });
        Assert.True(ics.IndexOf("RRULE:FREQ=" + (repeat == "weekdays" ? "WEEKLY;BYDAY" : repeat.ToUpperInvariant()), StringComparison.Ordinal) < ics.IndexOf("BEGIN:VALARM", StringComparison.Ordinal));
    }

    [Fact]
    public void Still_at_eight_after_the_clocks_change()
    {
        var d = new EventDraft("Vitamins", new(2027, 3, 26, 8, 0, 0), new(2027, 3, 26, 8, 15, 0), false, Repeat: "daily");
        var list = Ics.Occurrences(Ics.Build(d, "dst", "Europe/Stockholm", Now), "home", "/a.ics", null, new(2027, 3, 26), new(2027, 3, 31));
        Assert.Equal(5, list.Count);
        Assert.All(list, e => Assert.Equal(new TimeSpan(8, 0, 0), e.Start.TimeOfDay));
    }

    [Fact]
    public void What_cant_be_done_is_said()
    {
        var d = new EventDraft("X", new(2026, 12, 4, 8, 0, 0), new(2026, 12, 4, 9, 0, 0), false);
        Assert.Null(d.Problem());
        Assert.NotNull((d with { RingMinutes = -5 }).Problem());
        Assert.NotNull((d with { Repeat = "hourly" }).Problem());
    }

    [Fact]
    public void Updating_keeps_the_rest_of_the_event()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:test
            BEGIN:VEVENT
            UID:keep
            DTSTAMP:20261101T000000Z
            DTSTART:20261205T100000Z
            DTEND:20261205T110000Z
            SUMMARY:Old
            X-APPLE-TRAVEL-ADVISORY-BEHAVIOR:AUTOMATIC
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER:-PT15M
            DESCRIPTION:Reminder
            END:VALARM
            END:VEVENT
            END:VCALENDAR
            """;
        var d = new EventDraft("New", new(2026, 12, 5, 13, 0, 0), new(2026, 12, 5, 14, 0, 0), false);
        var updated = Ics.Update(ics, d, "Europe/Stockholm", Now);
        Assert.Contains("SUMMARY:New", updated);
        Assert.Contains("BEGIN:VALARM", updated);
        Assert.Contains("X-APPLE-TRAVEL-ADVISORY-BEHAVIOR", updated);
        Assert.Contains("SEQUENCE:1", updated);
        var e = Assert.Single(Ics.Occurrences(updated, "work", "/keep.ics", null, new(2026, 12, 1), new(2026, 12, 31)));
        Assert.Equal(d.Start, e.Start);
    }

    [Fact]
    public void A_broken_file_gives_no_events_instead_of_failing() =>
        Assert.Empty(Ics.Occurrences("not a calendar", "work", "/x.ics", null, new(2026, 12, 1), new(2026, 12, 31)));

    [Fact]
    public void Drafts_need_a_title_and_the_right_order()
    {
        Assert.NotNull(new EventDraft(" ", Now, Now, false).Problem());
        Assert.NotNull(new EventDraft("A", Now, Now.AddHours(-1), false).Problem());
        Assert.Null(new EventDraft("A", Now, Now.AddHours(1), false).Problem());
    }

    [Fact]
    public void An_expiry_gets_three_reminders_at_nine()
    {
        var d = new EventDraft("Passport expires", new(2031, 3, 12), new(2031, 3, 12), true, Expires: true);
        var ics = Ics.Build(d, "id", "Europe/Stockholm", Now);
        Assert.Equal(3, ics.Split("BEGIN:VALARM").Length - 1);
        Assert.Contains("TRIGGER:-P89DT15H", ics);
        Assert.Contains("TRIGGER:-P29DT15H", ics);
        Assert.Contains("TRIGGER:-P6DT15H", ics);
        // Still one readable event, and the reminders stay when it's changed.
        Assert.Single(Ics.Occurrences(ics, "work", "/id.ics", null, new(2031, 3, 1), new(2031, 4, 1)));
        var updated = Ics.Update(ics, d with { Title = "Pass går ut" }, "Europe/Stockholm", Now);
        Assert.Equal(3, updated.Split("BEGIN:VALARM").Length - 1);
        Assert.DoesNotContain("VALARM", Ics.Build(d with { Expires = false }, "x", "Europe/Stockholm", Now));
    }
}
