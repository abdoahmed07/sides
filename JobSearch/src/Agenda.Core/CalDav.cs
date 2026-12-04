using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Agenda.Core;

/// <summary>The calendar couldn't be reached or changed. The message says why in plain words.</summary>
public sealed class CalendarException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Where events are kept. Behind an interface so the tests don't need iCloud.</summary>
public interface ICalendarSource
{
    Task<List<CalendarInfo>> CalendarsAsync(CancellationToken ct = default);
    Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<EventItem> CreateAsync(string calendarId, EventDraft draft, CancellationToken ct = default);
    Task UpdateAsync(EventItem item, EventDraft draft, CancellationToken ct = default);
    Task DeleteAsync(EventItem item, CancellationToken ct = default);
    /// <summary>The event's .ics text as iCloud has it, kept when I tick it off so it can come back.</summary>
    Task<string> ReadIcsAsync(EventItem item, CancellationToken ct = default);
    /// <summary>Puts a removed event back exactly as it was.</summary>
    Task RestoreAsync(string href, string ics, CancellationToken ct = default);
}

/// <summary>
/// iCloud calendars over CalDAV, the same way the Calendar app talks to iCloud.
/// It uses the same app-specific password as the mail.
/// </summary>
public sealed class CalDavSource : ICalendarSource
{
    static readonly XNamespace D = "DAV:", C = "urn:ietf:params:xml:ns:caldav", A = "http://apple.com/ns/ical/";
    readonly HttpClient _http;
    readonly string _root, _timeZone;
    List<CalendarInfo>? _calendars;

    public CalDavSource(HttpClient http, string rootUrl, string user, string password, string timeZone)
    {
        _http = http;
        _root = rootUrl;
        _timeZone = timeZone;
        _http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
    }

    async Task<XDocument> Dav(string method, string url, string? depth, string body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml"),
        };
        if (depth is not null) req.Headers.Add("Depth", depth);
        using var res = await Send(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when reading the calendar.");
        try { return XDocument.Parse(text); }
        catch (System.Xml.XmlException e) { throw new CalendarException("iCloud's answer couldn't be read.", e); }
    }

    async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (HttpRequestException e) { throw new CalendarException("Couldn't reach iCloud. Check the internet connection.", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new CalendarException("iCloud took too long to answer.", e); }
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            res.Dispose();
            throw new CalendarException("iCloud said no to the password. Make a new app-specific password at account.apple.com and add it to the Keychain again.");
        }
        return res;
    }

    string Abs(string href) => new Uri(new Uri(_root), href).ToString();

    public async Task<List<CalendarInfo>> CalendarsAsync(CancellationToken ct = default)
    {
        if (_calendars is not null) return _calendars;
        var me = await Dav("PROPFIND", _root, "0",
            """<d:propfind xmlns:d="DAV:"><d:prop><d:current-user-principal/></d:prop></d:propfind>""", ct);
        var principal = me.Descendants(D + "current-user-principal").Elements(D + "href").FirstOrDefault()?.Value
            ?? throw new CalendarException("iCloud didn't say where your calendars are.");
        var home = await Dav("PROPFIND", Abs(principal), "0",
            """<d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop><c:calendar-home-set/></d:prop></d:propfind>""", ct);
        var homeHref = home.Descendants(C + "calendar-home-set").Elements(D + "href").FirstOrDefault()?.Value
            ?? throw new CalendarException("iCloud didn't say where your calendars are.");
        var homeUrl = Abs(homeHref);
        var list = await Dav("PROPFIND", homeUrl, "1", """
            <d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav" xmlns:a="http://apple.com/ns/ical/">
              <d:prop><d:displayname/><d:resourcetype/><c:supported-calendar-component-set/><a:calendar-color/></d:prop>
            </d:propfind>
            """, ct);

        _calendars = [];
        foreach (var r in list.Root!.Elements(D + "response"))
        {
            var isCalendar = r.Descendants(D + "resourcetype").Elements(C + "calendar").Any();
            var events = r.Descendants(C + "comp").Any(c => (string?)c.Attribute("name") == "VEVENT");
            if (!isCalendar || !events) continue;
            var href = new Uri(new Uri(homeUrl), r.Element(D + "href")!.Value).ToString();
            var color = r.Descendants(A + "calendar-color").FirstOrDefault()?.Value ?? "#888888";
            if (color.Length == 9) color = color[..7]; // #RRGGBBAA → #RRGGBB
            var name = r.Descendants(D + "displayname").FirstOrDefault()?.Value ?? "Calendar";
            var id = href.TrimEnd('/').Split('/')[^1];
            _calendars.Add(new CalendarInfo(id, name, color, href));
        }
        return _calendars;
    }

    public async Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default)
    {
        var calendars = await CalendarsAsync(ct);
        var range = $"""start="{from.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}" end="{to.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}" """;
        var query = $"""
            <c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">
              <d:prop><d:getetag/><c:calendar-data/></d:prop>
              <c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT">
                <c:time-range {range}/>
              </c:comp-filter></c:comp-filter></c:filter>
            </c:calendar-query>
            """;
        var tasks = calendars.Select(async cal =>
        {
            var doc = await Dav("REPORT", cal.Href, "1", query, ct);
            var items = new List<EventItem>();
            foreach (var r in doc.Root!.Elements(D + "response"))
            {
                var data = r.Descendants(C + "calendar-data").FirstOrDefault()?.Value;
                if (string.IsNullOrWhiteSpace(data)) continue;
                var href = new Uri(new Uri(cal.Href), r.Element(D + "href")!.Value).ToString();
                var etag = r.Descendants(D + "getetag").FirstOrDefault()?.Value;
                items.AddRange(Ics.Occurrences(data, cal.Id, href, etag, from, to));
            }
            return items;
        });
        return (await Task.WhenAll(tasks)).SelectMany(x => x).OrderBy(e => e.Start).ThenBy(e => e.Title).ToList();
    }

    public async Task<EventItem> CreateAsync(string calendarId, EventDraft draft, CancellationToken ct = default)
    {
        var cal = (await CalendarsAsync(ct)).FirstOrDefault(c => c.Id == calendarId)
            ?? throw new CalendarException("That calendar doesn't exist anymore.");
        var uid = Guid.NewGuid().ToString().ToUpperInvariant();
        var href = cal.Href.TrimEnd('/') + "/" + uid + ".ics";
        using var req = new HttpRequestMessage(HttpMethod.Put, href)
        {
            Content = new StringContent(Ics.Build(draft, uid, _timeZone, DateTime.Now), Encoding.UTF8, "text/calendar"),
        };
        req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var res = await Send(req, ct);
        if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when adding the event.");
        var etag = res.Headers.ETag?.ToString();
        return new EventItem(uid, cal.Id, href, etag, draft.Title.Trim(), draft.Start, draft.End, draft.AllDay, draft.Location, draft.Notes, false);
    }

    public async Task UpdateAsync(EventItem item, EventDraft draft, CancellationToken ct = default)
    {
        // Read it fresh, so I only change the fields I edited and keep the rest (alarms and so on).
        using var get = new HttpRequestMessage(HttpMethod.Get, item.Href);
        string ics, etag;
        using (var res = await Send(get, ct))
        {
            if (res.StatusCode == HttpStatusCode.NotFound) throw new CalendarException("The event was deleted somewhere else.");
            if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when reading the event.");
            ics = await res.Content.ReadAsStringAsync(ct);
            etag = res.Headers.ETag?.ToString() ?? item.ETag ?? "";
        }
        using var put = new HttpRequestMessage(HttpMethod.Put, item.Href)
        {
            Content = new StringContent(Ics.Update(ics, draft, _timeZone, DateTime.Now), Encoding.UTF8, "text/calendar"),
        };
        if (etag.Length > 0) put.Headers.TryAddWithoutValidation("If-Match", etag);
        using var done = await Send(put, ct);
        if (done.StatusCode == HttpStatusCode.PreconditionFailed) throw new CalendarException("The event changed somewhere else just now. Open it again and retry.");
        if (!done.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)done.StatusCode} when saving the event.");
    }

    public async Task<string> ReadIcsAsync(EventItem item, CancellationToken ct = default)
    {
        using var get = new HttpRequestMessage(HttpMethod.Get, item.Href);
        using var res = await Send(get, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) throw new CalendarException("The event was deleted somewhere else.");
        if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when reading the event.");
        return await res.Content.ReadAsStringAsync(ct);
    }

    public async Task RestoreAsync(string href, string ics, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, href) { Content = new StringContent(ics, Encoding.UTF8, "text/calendar") };
        req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var res = await Send(req, ct);
        if (res.StatusCode == HttpStatusCode.PreconditionFailed) return; // it's back already
        if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when putting the event back.");
    }

    public async Task DeleteAsync(EventItem item, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, item.Href);
        using var res = await Send(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return; // already gone
        if (!res.IsSuccessStatusCode) throw new CalendarException($"iCloud answered {(int)res.StatusCode} when deleting the event.");
    }
}
