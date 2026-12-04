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
