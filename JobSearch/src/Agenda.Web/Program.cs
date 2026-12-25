using Agenda.Core;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;

// The calendar website: http://localhost:5319. Events live in iCloud, so they
// show on the phone too. It only listens on this Mac.

AgendaHome.Prepare();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IAgendaConnector, RealAgendaConnector>();
var app = builder.Build();

// Changes need this header, which a page from another site can't add without asking first.
app.Use(async (ctx, next) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Agenda"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

// Problems come back as { problem } with a plain message.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (Exception e) when (e is InvalidDataException or CalendarException or MailException or LetterException)
    {
        ctx.Response.StatusCode = e is CalendarException or LetterException ? 503 : 500;
        await ctx.Response.WriteAsJsonAsync(new { problem = e.Message });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

var connector = app.Services.GetRequiredService<IAgendaConnector>();
var mailGate = new SemaphoreSlim(1, 1);
string? mailProblem = null;

AgendaStore Open() => AgendaStore.OpenFile(AgendaHome.DatabasePath);
AgendaSettings LoadSettings() => AgendaSettings.Load(AgendaHome.SettingsPath);

ICalendarSource Calendar()
{
    var s = LoadSettings();
    if (string.IsNullOrWhiteSpace(s.User)) throw new CalendarException($"Add your iCloud email as \"user\" in {AgendaHome.SettingsPath}.");
    return connector.Calendar(s);
}

// Reads my calendar emails from the phone and adds what's in them.
async Task CheckMail(CancellationToken ct)
{
    if (!await mailGate.WaitAsync(0, ct)) return;
    try
    {
        var s = LoadSettings();
        if (string.IsNullOrWhiteSpace(s.User)) return;
        using var store = Open();
        await using var mail = connector.PhoneMail(s);
        var result = await PhoneDrop.RunAsync(s, store, mail, connector.Reader(s), connector.Calendar(s), DateTime.Now, ct);
        mailProblem = result.Notes.Count > 0 ? string.Join(" ", result.Notes) : null;
        foreach (var e in result.Added) connector.Notify("Added to your calendar", $"{e.Title}, {When(e)}");
        foreach (var n in result.Notes) connector.Notify("Calendar", n);
    }
    catch (Exception e) when (e is MailException or CalendarException or InvalidDataException)
    {
        mailProblem = e.Message;
    }
    catch (OperationCanceledException) { }
    catch (Exception e)
    {
        app.Logger.LogError(e, "The calendar mail check failed");
        mailProblem = "Something went wrong reading your calendar emails. The details are in the log.";
    }
    finally { mailGate.Release(); }
}

static string When(EventItem e) => e.AllDay
    ? e.Start.ToString("ddd d MMM", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))
    : e.Start.ToString("ddd d MMM HH:mm", System.Globalization.CultureInfo.GetCultureInfo("en-GB"));

app.Lifetime.ApplicationStarted.Register(() =>
{
    if (app.Configuration["NoTimer"] == "1") return;
    var stop = app.Lifetime.ApplicationStopping;
    _ = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            await CheckMail(stop);
            var minutes = 2;
            try { minutes = Math.Max(1, LoadSettings().MailCheckMinutes); } catch (InvalidDataException) { }
            try { await Task.Delay(TimeSpan.FromMinutes(minutes), stop); } catch (OperationCanceledException) { }
        }
    });
});

app.MapGet("/api/state", async (CancellationToken ct) =>
{
    var s = LoadSettings();
    var user = s.User.Trim();
    var hasPassword = user.Length > 0 && connector.HasPassword(s);
    List<CalendarInfo> calendars = [];
    string? calendarId = null, problem = null;
    if (hasPassword)
    {
        try
        {
            var cal = connector.Calendar(s);
            calendars = await cal.CalendarsAsync(ct);
            using var store = Open();
            calendarId = await PhoneDrop.DefaultCalendarAsync(s, store, cal, ct);
        }
        catch (CalendarException e) { problem = e.Message; }
    }
    using var db = Open();
    return new
    {
        user,
        hasPassword,
        keychainCommand = user.Length > 0 ? Keychain.AddCommand(user, s.KeychainService) : null,
        calendars,
        calendarId,
        problem,
        mail = new { words = s.MailWords, lastCheck = db.LastMailCheck, problem = mailProblem },
        recent = db.Recent(10),
    };
});

app.MapGet("/api/events", async (DateTime from, DateTime to, CancellationToken ct) =>
{
    if (to <= from || (to - from).TotalDays > 120) return Results.BadRequest(new { problem = "Pick a shorter time span." });
    return Results.Ok(await Calendar().EventsAsync(from, to, ct));
});

app.MapPost("/api/events", async (EventRequest req, CancellationToken ct) =>
{
    var draft = req.Draft();
    if (draft.Problem() is { } p) return Results.BadRequest(new { problem = p });
    if (string.IsNullOrWhiteSpace(req.CalendarId)) return Results.BadRequest(new { problem = "Pick a calendar." });
    var e = await Calendar().CreateAsync(req.CalendarId, draft, ct);
    using var store = Open();
    store.LastCalendar = req.CalendarId;
    store.Log(e, req.Source is "picture" or "text" or "jarvis" ? req.Source : "site", DateTime.Now);
    return Results.Ok(e);
});

app.MapPost("/api/events/update", async (EventRequest req, CancellationToken ct) =>
{
    var draft = req.Draft();
    if (draft.Problem() is { } p) return Results.BadRequest(new { problem = p });
    if (string.IsNullOrWhiteSpace(req.Href)) return Results.BadRequest(new { problem = "Which event?" });
    await Calendar().UpdateAsync(Item(req), draft, ct);
    return Results.NoContent();
});

app.MapPost("/api/events/delete", async (EventRequest req, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.Href)) return Results.BadRequest(new { problem = "Which event?" });
    await Calendar().DeleteAsync(Item(req), ct);
    return Results.NoContent();
});

// Ticks an event off: it leaves the calendar (and the phone), and is kept here so Undo can put it back.
app.MapPost("/api/events/done", (EventRequest req, CancellationToken ct) => TakeOut(req, false, ct));

// Takes out an event that isn't happening. The same as done, but it doesn't count as something I did.
app.MapPost("/api/events/remove", (EventRequest req, CancellationToken ct) => TakeOut(req, true, ct));

async Task<IResult> TakeOut(EventRequest req, bool removed, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(req.Href)) return Results.BadRequest(new { problem = "Which event?" });
    var cal = Calendar();
    var item = Item(req);
    var ics = await cal.ReadIcsAsync(item, ct);
    if (Ics.Repeats(ics))
        return Results.BadRequest(new { problem = "This event repeats, so ticking it off would remove every day. Change it in the Calendar app." });
    await cal.DeleteAsync(item, ct);
    using var store = Open();
    var id = store.LogDone(item, ics, DateTime.Now, removed);
    return Results.Ok(new { id });
}

app.MapGet("/api/done", (DateTime? since) =>
{
    using var store = Open();
    return store.DoneSince(since ?? DateTime.Today);
});

app.MapPost("/api/done/{id:long}/undo", async (long id, CancellationToken ct) =>
{
    using var store = Open();
    var d = store.FindDone(id);
    if (d is null) return Results.NotFound();
    await Calendar().RestoreAsync(d.Href, d.Ics, ct);
    store.SetDoneUndone(id);
    return Results.NoContent();
});

// Finds events in pasted or dropped pictures and text. Nothing is added until I press Add.
// Each picture is read on its own, about half a minute each.
const int MaxPictures = 8;
app.MapPost("/api/read", async (HttpRequest http, CancellationToken ct) =>
{
    var form = await http.ReadFormAsync(ct);
    var text = form["text"].ToString();
    var pictures = new List<byte[]>();
    foreach (var f in form.Files.Take(MaxPictures))
    {
        if (!f.ContentType.StartsWith("image/") && !f.FileName.EndsWith(".heic", StringComparison.OrdinalIgnoreCase)) continue;
        if (f.Length > 25_000_000) return Results.BadRequest(new { problem = $"{f.FileName} is too big. Use a picture under 25 MB." });
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms, ct);
        pictures.Add(await Pictures.PrepareAsync(ms.ToArray(), ct));
    }
    if (pictures.Count == 0 && string.IsNullOrWhiteSpace(text))
        return Results.BadRequest(new { problem = "Paste a screenshot, drop a photo, or write something first." });
    var s = LoadSettings();
    var drafts = await connector.Reader(s).ReadEachAsync(text, pictures, DateTime.Now, ct);
    return Results.Ok(drafts);
});

app.MapPost("/api/added/{id:long}/undo", async (long id, CancellationToken ct) =>
{
    using var store = Open();
    var a = store.Find(id);
    if (a is null) return Results.NotFound();
    if (!a.Undone)
    {
        await Calendar().DeleteAsync(new EventItem(a.Uid, a.CalendarId, a.Href, null, a.Title, a.Start, a.Start, a.AllDay, null, null, false), ct);
        store.SetUndone(id);
    }
    return Results.NoContent();
});

app.MapPost("/api/mail/check", () =>
{
    _ = Task.Run(() => CheckMail(app.Lifetime.ApplicationStopping));
    return Results.Accepted();
});

app.Run();

static EventItem Item(EventRequest r) =>
    new(r.Uid ?? "", r.CalendarId ?? "", r.Href!, r.ETag, r.Title ?? "", r.Start, r.End, r.AllDay, r.Location, r.Notes, false);

record EventRequest(string? CalendarId, string? Title, DateTime Start, DateTime End, bool AllDay, string? Location, string? Notes,
    string? Href = null, string? ETag = null, string? Uid = null, string? Source = null, bool Expires = false,
    int? RingMinutes = null, string? Repeat = null)
{
    public EventDraft Draft() => new((Title ?? "").Trim(), Start, End, AllDay, Location, Notes, Expires, RingMinutes, Repeat);
}

/// <summary>iCloud, the mail, the AI and notifications. The tests swap this for fakes.</summary>
public interface IAgendaConnector
{
    ICalendarSource Calendar(AgendaSettings settings);
    IEventReader Reader(AgendaSettings settings);
    IPhoneMailSource PhoneMail(AgendaSettings settings);
    bool HasPassword(AgendaSettings settings);
    void Notify(string title, string text);
}

sealed class RealAgendaConnector : IAgendaConnector
{
    readonly HttpClient _ai = new() { Timeout = TimeSpan.FromMinutes(5) };
    readonly Lock _lock = new();
    (string Key, CalDavSource Source)? _calendar;

    // One CalDAV client per account, so the list of calendars is only looked up once.
    public ICalendarSource Calendar(AgendaSettings s)
    {
        var key = $"{s.User}|{s.KeychainService}|{s.CalDavUrl}";
        lock (_lock)
        {
            if (_calendar is { } c && c.Key == key) return c.Source;
            var source = new CalDavSource(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, s.CalDavUrl, s.User.Trim(),
                Password(s), s.TimeZone);
            _calendar = (key, source);
            return source;
        }
    }

    static string Password(AgendaSettings s)
    {
        try { return Keychain.Password(s.User.Trim(), s.KeychainService); }
        catch (MailException e) { throw new CalendarException(e.Message, e); }
    }

    public IEventReader Reader(AgendaSettings s) => new OllamaEventReader(_ai, s.OllamaUrl, s.Model);

    public IPhoneMailSource PhoneMail(AgendaSettings s) =>
        new ImapPhoneMail(s.MailHost, s.MailPort, s.User.Trim(), Keychain.Password(s.User.Trim(), s.KeychainService));

    public bool HasPassword(AgendaSettings s) => Keychain.Has(s.User.Trim(), s.KeychainService);

    /// <summary>A Mac notification. The text goes as arguments, never into the script itself.</summary>
    public void Notify(string title, string text)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/osascript",
            ["-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", title, text]);
        System.Diagnostics.Process.Start(psi)?.Dispose();
    }
}

// Lets the tests start the app.
public partial class Program;
