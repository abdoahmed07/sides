using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;

namespace Agenda.Core;

public sealed record CalendarInfo(string Id, string Name, string Color, string Href);

/// <summary>
/// One event as shown: a single occurrence. A repeating event shows up once
/// per occurrence, all with the same Uid.
/// </summary>
public sealed record EventItem(
    string Uid, string CalendarId, string Href, string? ETag, string Title, DateTime Start, DateTime End,
    bool AllDay, string? Location, string? Notes, bool Recurring);

/// <summary>
/// What I fill in, or what the AI found: a new event or the changes to one.
/// Expires is for an ID card, passport or the like running out: it gets reminders well before.
/// RingMinutes makes the phone ring that long before the start, 0 is right at the start.
/// Repeat is one of the words in RepeatRules.
/// </summary>
public sealed record EventDraft(string Title, DateTime Start, DateTime End, bool AllDay, string? Location = null, string? Notes = null,
    bool Expires = false, int? RingMinutes = null, string? Repeat = null)
{
    public static readonly Dictionary<string, string> RepeatRules = new()
    {
        ["daily"] = "FREQ=DAILY",
        ["weekdays"] = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR",
        ["weekly"] = "FREQ=WEEKLY",
        ["monthly"] = "FREQ=MONTHLY",
        ["yearly"] = "FREQ=YEARLY",
    };

    /// <summary>Days before an expiry date to be reminded, at 9 in the morning: 3 months, 1 month and 1 week.</summary>
    public static readonly int[] ExpiryReminderDays = [90, 30, 7];

    /// <summary>A problem with the draft in plain words, or null if it's fine.</summary>
    public string? Problem() =>
        string.IsNullOrWhiteSpace(Title) ? "The event needs a title."
        : End < Start ? "The event ends before it starts."
        : RingMinutes is < 0 or > 20160 ? "It can ring at most two weeks before."
        : Repeat is not null && !RepeatRules.ContainsKey(Repeat) ? "I can't repeat it like that."
        : null;
}

/// <summary>Reads and writes iCalendar (.ics) text, the format iCloud stores events in.</summary>
public static class Ics
{
    /// <summary>The occurrences between from and to in one .ics file. Times come back in this Mac's time zone.</summary>
    public static List<EventItem> Occurrences(string ics, string calendarId, string href, string? etag, DateTime from, DateTime to)
    {
        Calendar cal;
        try { cal = Calendar.Load(ics) ?? new Calendar(); }
        catch (Exception) { return []; } // one broken event shouldn't hide the rest

        var list = new List<EventItem>();
        IEnumerable<Occurrence> all;
        try { all = cal.GetOccurrences<CalendarEvent>(new CalDateTime(from.AddDays(-1))); }
        catch (Exception) { return []; }
        // In time order, and a repeating event has no end, so stop at "to".
        foreach (var o in all)
        {
            var start = Local(o.Period.StartTime);
            if (start >= to) break;
            if (o.Source is not CalendarEvent e) continue;
            var allDay = !o.Period.StartTime.HasTime;
            var endTime = o.Period.EffectiveEndTime;
            var end = endTime is null ? (allDay ? start.AddDays(1) : start.AddHours(1)) : Local(endTime);
            if (end <= from && start < from) continue;
            var recurring = e.RecurrenceRule is not null || e.RecurrenceDates.GetAllDates().Any() || e.RecurrenceIdentifier is not null;
            list.Add(new EventItem(e.Uid ?? href, calendarId, href, etag, e.Summary ?? "(no title)", start, end, allDay,
                Blank(e.Location), Blank(e.Description), recurring));
        }
        return list;
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>True if the event repeats. The time zone part has repeat rules of its own (summer time), so only the event counts.</summary>
    public static bool Repeats(string ics)
    {
        try
        {
            var cal = Calendar.Load(ics);
            return cal is not null && cal.Events.Any(e => e.RecurrenceRule is not null || e.RecurrenceDates.GetAllDates().Any() || e.RecurrenceIdentifier is not null);
        }
        catch (Exception) { return false; }
    }

    /// <summary>A CalDateTime as a DateTime on this Mac's clock.</summary>
    public static DateTime Local(CalDateTime t)
    {
        if (!t.HasTime || t.IsFloating) return t.Value;
        return t.AsUtc.ToLocalTime();
    }

    /// <summary>A new .ics file with one event.</summary>
    public static string Build(EventDraft d, string uid, string timeZone, DateTime now)
    {
        var cal = new Calendar { ProductId = "-//Agenda//EN" };
        var e = new CalendarEvent
        {
            Uid = uid,
            Summary = d.Title.Trim(),
            Location = Blank(d.Location),
            Description = Blank(d.Notes),
            DtStamp = new CalDateTime(now.ToUniversalTime(), "UTC"),
        };
        if (d.AllDay)
        {
            e.DtStart = new CalDateTime(DateOnly.FromDateTime(d.Start));
            // An all-day end is the day after the last day.
            var last = DateOnly.FromDateTime(d.End <= d.Start ? d.Start : d.End.AddTicks(-1));
            e.DtEnd = new CalDateTime(last.AddDays(1));
        }
        else
        {
            cal.AddTimeZone(timeZone);
            e.DtStart = new CalDateTime(d.Start, timeZone);
            e.DtEnd = new CalDateTime(d.End <= d.Start ? d.Start.AddHours(1) : d.End, timeZone);
        }
        cal.Events.Add(e);
        var text = new CalendarSerializer().SerializeToString(cal) ?? "";
        // The repeat rule goes in before the alarms: an event's own lines come first.
        if (d.Repeat is { } r && EventDraft.RepeatRules.TryGetValue(r, out var rule)) text = Into(text, $"RRULE:{rule}\r\n");
        if (d.RingMinutes is { } m && !d.AllDay) text = Into(text, Alarm(d.Title.Trim(), m == 0 ? "PT0S" : $"-PT{m}M"));
        return d.Expires ? WithAlarms(text, d.Title.Trim()) : text;
    }

    /// <summary>
    /// Adds the expiry reminders. They go in the event itself, so the phone and the Mac
    /// both remind me. Each is at 9:00, N days before the all-day event's midnight start.
    /// </summary>
    static string WithAlarms(string ics, string title) =>
        Into(ics, string.Concat(EventDraft.ExpiryReminderDays.Select(days => Alarm(title, $"-P{days - 1}DT15H"))));

    static string Alarm(string title, string trigger) =>
        $"BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:{Escape(title)}\r\nTRIGGER:{trigger}\r\nEND:VALARM\r\n";

    /// <summary>Puts lines at the end of the event itself.</summary>
    static string Into(string ics, string lines)
    {
        var at = ics.LastIndexOf("END:VEVENT", StringComparison.Ordinal);
        return at < 0 ? ics : ics.Insert(at, lines);
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");

    /// <summary>
    /// The same .ics with the event's fields changed. Everything else in it, like
    /// alarms, attendees and Apple's own fields, stays as it was.
    /// </summary>
    public static string Update(string ics, EventDraft d, string timeZone, DateTime now)
    {
        var cal = Calendar.Load(ics) ?? throw new InvalidDataException("The event couldn't be read.");
        var e = cal.Events.First(x => x.RecurrenceIdentifier is null);
        e.Summary = d.Title.Trim();
        e.Location = Blank(d.Location);
        e.Description = Blank(d.Notes);
        e.DtStamp = new CalDateTime(now.ToUniversalTime(), "UTC");
        e.Sequence++;
        // An event has either an end or a length. It gets an end below, so the length goes.
        if (e.Duration is not null) e.Duration = null;
        if (d.AllDay)
        {
            e.DtStart = new CalDateTime(DateOnly.FromDateTime(d.Start));
            var last = DateOnly.FromDateTime(d.End <= d.Start ? d.Start : d.End.AddTicks(-1));
            e.DtEnd = new CalDateTime(last.AddDays(1));
        }
        else
        {
            if (!cal.TimeZones.Any(z => z.TzId == timeZone)) cal.AddTimeZone(timeZone);
            e.DtStart = new CalDateTime(d.Start, timeZone);
            e.DtEnd = new CalDateTime(d.End <= d.Start ? d.Start.AddHours(1) : d.End, timeZone);
        }
        // "Right at the start" comes out as zero days. The phone's own way to write it is zero seconds.
        return (new CalendarSerializer().SerializeToString(cal) ?? "").Replace("TRIGGER:P0D\r\n", "TRIGGER:PT0S\r\n");
    }
}
