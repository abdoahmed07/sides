using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Yarp.ReverseProxy.Transforms;

// The dashboard: http://localhost:5300. One window for the jobs, email, calendar
// and Hifz apps. The apps on this Mac are passed through under /apps/<id>/, so a
// phone that reaches the dashboard reaches them too. The home page sums up the day.

DashboardHome.Prepare();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(new AppsHttp(new HttpClient { Timeout = TimeSpan.FromSeconds(8) }));
builder.Services.AddHttpForwarder();
var app = builder.Build();

// Changes need this header, which a page from another site can't add without asking first.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Dashboard"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

// "/apps/jobs" needs its slash, or the app's relative addresses point one folder up.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    if (path.StartsWith("/apps/") && path.Count(c => c == '/') == 2 && !path.EndsWith('/'))
    {
        ctx.Response.Redirect(path + "/" + ctx.Request.QueryString);
        return;
    }
    await next();
});

// Each app on this Mac, passed through. The apps use relative addresses, so they work under the prefix.
foreach (var a in DashboardSettings.Load(DashboardHome.SettingsPath).Apps.Where(a => a.IsLocal))
{
    var prefix = $"/apps/{a.Id}";
    var pass = app.MapForwarder(prefix + "/{**rest}", a.Url.TrimEnd('/'), b => b.AddPathRemovePrefix(prefix));
    if (a.Kind == "jarvis") pass.WithMetadata(new RequestSizeLimitAttribute(100_000_000)); // slides can be big
}

app.MapGet("/api/apps", () =>
{
    var s = DashboardSettings.Load(DashboardHome.SettingsPath);
    return new { name = s.Name, apps = s.Apps.Select(a => new { a.Id, a.Name, a.Kind, url = a.FrameUrl }) };
});

app.MapGet("/api/home", async (AppsHttp http, CancellationToken ct) =>
{
    var s = DashboardSettings.Load(DashboardHome.SettingsPath);
    var now = DateTime.Now;
    var parts = await Task.WhenAll(s.Apps.Where(a => a.Kind is not null).Select(a => Summary.OfAsync(http, a, now, ct)));
    return new { name = s.Name, now = now.ToString("s"), parts };
});

// Hifz keeps its progress in its own app, so the dashboard only remembers that I ticked today's off.
app.MapPost("/api/hifz", (HifzTick t) =>
{
    var ticks = HifzTicks.Load();
    var today = DateTime.Today.ToString("yyyy-MM-dd");
    if (t.Done) ticks[today] = DateTime.Now.ToString("s");
    else ticks.Remove(today);
    HifzTicks.Save(ticks);
    return Results.NoContent();
});

app.Run();

record HifzTick(bool Done);

/// <summary>The days I ticked Hifz off, in ~/.dashboard/hifz.json: date → when.</summary>
public static class HifzTicks
{
    static string Path => System.IO.Path.Combine(DashboardHome.Dir, "hifz.json");

    public static Dictionary<string, string> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    public static void Save(Dictionary<string, string> ticks)
    {
        // Only the last 60 days matter.
        var keep = ticks.OrderByDescending(t => t.Key).Take(60).ToDictionary();
        File.WriteAllText(Path, JsonSerializer.Serialize(keep));
    }
}

/// <summary>Where the dashboard keeps its settings: ~/.dashboard, or DASHBOARD_HOME.</summary>
public static class DashboardHome
{
    public static string Dir => Environment.GetEnvironmentVariable("DASHBOARD_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dashboard");

    public static string SettingsPath => Path.Combine(Dir, "settings.json");

    public static void Prepare()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(SettingsPath))
            File.Copy(Path.Combine(AppContext.BaseDirectory, "dashboard-settings.example.json"), SettingsPath);
    }
}

public sealed record AppLink(string Id, string Name, string Url, string? Kind = null)
{
    /// <summary>An app on this Mac. Those are passed through the dashboard; others open as they are.</summary>
    public bool IsLocal => Uri.TryCreate(Url, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host == "localhost");

    /// <summary>Where the dashboard shows it from.</summary>
    public string FrameUrl => IsLocal ? $"/apps/{Id}/" : Url;
}

public sealed class DashboardSettings
{
    public string Name { get; set; } = "";
    public List<AppLink> Apps { get; set; } =
    [
        new("jobs", "Jobs", "http://localhost:5317", "jobs"),
        new("inbox", "Email", "http://localhost:5318", "inbox"),
        new("calendar", "Calendar", "http://localhost:5319", "calendar"),
        new("hifz", "Hifz", "https://hafiz-two.vercel.app", "hifz"),
    ];

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static DashboardSettings Load(string path)
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<DashboardSettings>(File.ReadAllText(path), Options) ?? new(); }
        catch (JsonException e) { throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}.", e); }
    }
}

/// <summary>Reads the other apps' own pages of data. The tests swap the HttpClient for a fake.</summary>
public sealed class AppsHttp(HttpClient http)
{
    public async Task<JsonNode> GetAsync(string url, CancellationToken ct)
    {
        using var res = await http.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) ?? throw new HttpRequestException("Empty answer.");
    }
}

/// <summary>What's new in one app, for the home page.</summary>
public static class Summary
{
    public static async Task<object> OfAsync(AppsHttp http, AppLink a, DateTime now, CancellationToken ct)
    {
        var url = a.Url.TrimEnd('/');
        try
        {
            object data = a.Kind switch
            {
                "jobs" => await JobsAsync(http, url, ct),
                "inbox" => await InboxAsync(http, url, ct),
                "calendar" => await CalendarAsync(http, url, now, ct),
                "hifz" => Hifz(now),
                _ => new { },
            };
            return new { id = a.Id, kind = a.Kind, up = true, data };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or NullReferenceException)
        {
            if (ct.IsCancellationRequested) throw;
            return new { id = a.Id, kind = a.Kind, up = false, problem = $"{a.Name} isn't answering. Is it running?" };
        }
    }

    static object Hifz(DateTime now) =>
        new { doneAt = HifzTicks.Load().GetValueOrDefault(now.ToString("yyyy-MM-dd")) };

    static bool IsToday(string? s, DateTime now) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Date == now.Date;

    static async Task<object> JobsAsync(AppsHttp http, string url, CancellationToken ct)
    {
        var now = DateTime.Now;
        var state = await http.GetAsync($"{url}/api/state", ct);
        var ads = (await http.GetAsync($"{url}/api/ads?list=inbox", ct)).AsArray().Select(x => x!).ToList();
        var applied = (await http.GetAsync($"{url}/api/ads?list=applied", ct)).AsArray().Select(x => x!).ToList();
        var counts = state["counts"]!;
        JsonNode? auto = null;
        try { auto = await http.GetAsync($"{url}/api/autopilot/short", ct); }
        catch (HttpRequestException) { /* an older Jobs app without it */ }
        return new
        {
            // The run that applies by itself once a day.
            auto = auto is null ? null : new
            {
                on = (bool?)auto["on"] == true, time = (string?)auto["time"], stopped = (string?)auto["stopped"], doneToday = (bool?)auto["doneToday"] == true,
                ready = (int?)auto["ready"] ?? 0, held = (int?)auto["held"] ?? 0,
            },
            open = (int)counts["inbox"]!,
            applied = (int)counts["applied"]!,
            mail = (int)counts["mail"]!,
            fresh = ads.Count(x => (bool?)x["isNew"] == true),
            closing = ads.Count(x => (int?)x["daysLeft"] is <= 3),
            lastFetch = (string?)state["lastFetch"],
            // Last chance: the deadline is today or tomorrow.
            due = ads.Where(x => (int?)x["daysLeft"] is >= 0 and <= 1)
                .OrderBy(x => (int?)x["daysLeft"]).ThenByDescending(x => (int?)x["points"] ?? 0)
                .Select(x => new
                {
                    id = (string?)x["id"],
                    headline = (string?)x["headline"],
                    employer = (string?)x["employer"],
                    points = (int?)x["points"],
                    daysLeft = (int?)x["daysLeft"],
                }),
            appliedToday = applied.Where(x => IsToday((string?)x["markedAt"], now))
                .Select(x => new { headline = (string?)x["headline"], employer = (string?)x["employer"], at = (string?)x["markedAt"] }),
            top = ads
                .OrderByDescending(x => (bool?)x["isNew"] == true)
                .ThenByDescending(x => (int?)x["points"] ?? 0)
                .ThenBy(x => (int?)x["daysLeft"] ?? 999)
                .Take(5)
                .Select(x => new
                {
                    headline = (string?)x["headline"],
                    employer = (string?)x["employer"],
                    place = (string?)x["municipality"],
                    points = (int?)x["points"],
                    daysLeft = (int?)x["daysLeft"],
                    isNew = (bool?)x["isNew"] == true,
                    saved = (string?)x["mark"] == "Saved",
                }),
        };
    }

    static async Task<object> InboxAsync(AppsHttp http, string url, CancellationToken ct)
    {
        var state = await http.GetAsync($"{url}/api/state", ct);
        var mails = (await http.GetAsync($"{url}/api/mails?view=important", ct)).AsArray();
        var done = (await http.GetAsync($"{url}/api/done", ct)).AsArray();
        return new
        {
            doneToday = done.Select(x => new { from = (string?)x!["from"], subject = (string?)x["subject"], summary = (string?)x["summary"], at = (string?)x["doneAt"] }),
            important = (int)state["counts"]!["important"]!,
            lastCheck = (string?)state["lastCheck"],
            running = (bool?)state["status"]?["running"] == true,
            top = mails.Take(8).Select(x => new
            {
                id = (long?)x!["id"],
                from = (string?)x["fromName"] is { Length: > 0 } n ? n : (string?)x["fromAddress"],
                subject = (string?)x["subject"],
                summary = (string?)x["summary"],
                received = (string?)x["received"],
            }),
        };
    }

    static async Task<object> CalendarAsync(AppsHttp http, string url, DateTime now, CancellationToken ct)
    {
        var from = now.Date;
        var to = from.AddDays(8);
        string Q(DateTime d) => Uri.EscapeDataString(d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        var events = (await http.GetAsync($"{url}/api/events?from={Q(from)}&to={Q(to)}", ct)).AsArray();
        var done = (await http.GetAsync($"{url}/api/done", ct)).AsArray();
        // The colors are nice to have; the events still show without them.
        var colors = new Dictionary<string, string>();
        try
        {
            foreach (var c in (await http.GetAsync($"{url}/api/state", ct))["calendars"]!.AsArray())
                colors[(string)c!["id"]!] = (string?)c["color"] ?? "";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { }
        return new
        {
            doneToday = done.Select(x => new { title = (string?)x!["title"], at = (string?)x["doneAt"] }),
            events = events.Select(x => new
            {
                // What ticking it off needs.
                href = (string?)x!["href"],
                uid = (string?)x["uid"],
                calendarId = (string?)x["calendarId"],
                eTag = (string?)x["eTag"],
                recurring = (bool?)x["recurring"] == true,
                title = (string?)x["title"],
                start = (string?)x["start"],
                end = (string?)x["end"],
                allDay = (bool?)x["allDay"] == true,
                location = (string?)x["location"],
                color = colors.GetValueOrDefault((string?)x["calendarId"] ?? ""),
            }),
        };
    }
}

// Lets the tests start the app.
public partial class Program;
