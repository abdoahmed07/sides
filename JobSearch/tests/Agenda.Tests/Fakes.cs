using Agenda.Core;

namespace Agenda.Tests;

/// <summary>A calendar in memory instead of iCloud.</summary>
public sealed class FakeCalendar : ICalendarSource
{
    public List<CalendarInfo> Calendars { get; } =
    [
        new("work", "Work", "#999999", "https://cal/work/"),
        new("home", "Home", "#E6C800", "https://cal/home/"),
    ];
    public List<EventItem> Events { get; } = [];
    /// <summary>iCloud fails once this many events exist.</summary>
    public int? FailAt { get; set; }
    int _n;

    public Task<List<CalendarInfo>> CalendarsAsync(CancellationToken ct = default) => Task.FromResult(Calendars);

    public Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default) =>
        Task.FromResult(Events.Where(e => e.Start < to && e.End > from).OrderBy(e => e.Start).ToList());

    public Task<EventItem> CreateAsync(string calendarId, EventDraft d, CancellationToken ct = default)
    {
        if (Events.Count >= FailAt) throw new CalendarException("iCloud didn't answer.");
        var uid = $"uid-{++_n}";
        var e = new EventItem(uid, calendarId, $"https://cal/{calendarId}/{uid}.ics", "\"1\"", d.Title, d.Start,
            d.AllDay ? d.Start.Date.AddDays(1) : d.End, d.AllDay, d.Location, d.Notes, false);
        Events.Add(e);
        return Task.FromResult(e);
    }

    public Task UpdateAsync(EventItem item, EventDraft d, CancellationToken ct = default)
    {
        var i = Events.FindIndex(e => e.Href == item.Href);
        if (i < 0) throw new CalendarException("That event is gone.");
        Events[i] = Events[i] with { Title = d.Title, Start = d.Start, End = d.End, AllDay = d.AllDay, Location = d.Location, Notes = d.Notes };
        return Task.CompletedTask;
    }

    readonly Dictionary<string, EventItem> _removed = [];

    public Task<string> ReadIcsAsync(EventItem item, CancellationToken ct = default)
    {
        var e = Events.FirstOrDefault(x => x.Href == item.Href) ?? throw new CalendarException("The event was deleted somewhere else.");
        var ics = Ics.Build(new EventDraft(e.Title, e.Start, e.End, e.AllDay, e.Location, e.Notes), e.Uid, "Europe/Stockholm", DateTime.Now);
        if (e.Recurring) ics = ics.Replace("END:VEVENT", "RRULE:FREQ=WEEKLY\r\nEND:VEVENT"); // only the event, not the time zone
        _removed[e.Href] = e;
        return Task.FromResult(ics);
    }

    public Task RestoreAsync(string href, string ics, CancellationToken ct = default)
    {
        if (_removed.Remove(href, out var e) && Events.All(x => x.Href != href)) Events.Add(e);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(EventItem item, CancellationToken ct = default)
    {
        Events.RemoveAll(e => e.Href == item.Href);
        return Task.CompletedTask;
    }
}

/// <summary>Instead of the AI: finds "Dentist" on the day after "now" at 14:30 when the text or a picture mentions it.</summary>
public sealed class FakeReader : IEventReader
{
    public List<(string? Text, int Images)> Calls { get; } = [];
    public bool Down { get; set; }

    public Task<List<EventDraft>> ReadAsync(string? text, IReadOnlyList<byte[]> images, DateTime now, CancellationToken ct = default)
    {
        if (Down) throw new JobSearch.Core.Letters.LetterException("The local AI isn't running.");
        Calls.Add((text, images.Count));
        if (!(text ?? "").Contains("dentist", StringComparison.OrdinalIgnoreCase) && images.Count == 0) return Task.FromResult(new List<EventDraft>());
        var s = now.Date.AddDays(1).AddHours(14.5);
        var found = new List<EventDraft> { new("Dentist", s, s.AddHours(1), false, "Folktandvården", null) };
        // A picture whose first byte is 2 or more also has an exam, the day after.
        if (images.Count > 0 && images[0].Length > 0 && images[0][0] >= 2) found.Add(new("Exam", s.AddDays(1), s.AddDays(1).AddHours(3), false));
        return Task.FromResult(found);
    }
}

/// <summary>A mailbox with the emails I sent myself.</summary>
public sealed class FakePhoneMail : IPhoneMailSource
{
    public List<PhoneMail> Mails { get; } = [];

    public Task<List<PhoneMail>> NewAsync(DateTime since, IReadOnlyList<string> words, Func<string, bool> handled, CancellationToken ct = default) =>
        Task.FromResult(Mails.Where(m => m.Received >= since.Date.AddDays(-1) && !handled(m.MessageId) && PhoneDrop.IsForCalendar(m.Subject, words)).ToList());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
