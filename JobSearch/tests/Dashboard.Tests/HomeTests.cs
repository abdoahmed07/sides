using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dashboard.Tests;

/// <summary>Answers for the other apps, by address. Anything else is "not running".</summary>
public sealed class FakeApps : HttpMessageHandler
{
    public Dictionary<string, string> Answers { get; } = [];
    public List<string> Asked { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        lock (Asked) Asked.Add(url);
        var hit = Answers.FirstOrDefault(a => url.StartsWith(a.Key, StringComparison.Ordinal));
        if (hit.Key is null) throw new HttpRequestException("Connection refused");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hit.Value, Encoding.UTF8, "application/json") });
    }
}

public sealed class DashboardFixture : IDisposable
{
    public string Home { get; } = Path.Combine(Path.GetTempPath(), $"dashboard-{Guid.NewGuid():N}");
    public FakeApps Apps { get; } = new();
    public WebApplicationFactory<Program> Factory { get; }

    public DashboardFixture()
    {
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("DASHBOARD_HOME", Home);
        File.WriteAllText(Path.Combine(Home, "settings.json"), """
            { "name": "Sam", "apps": [
              { "id": "jobs", "name": "Jobs", "url": "http://jobs.test/", "kind": "jobs" },
              { "id": "inbox", "name": "Email", "url": "http://mail.test", "kind": "inbox" },
              { "id": "calendar", "name": "Calendar", "url": "http://cal.test", "kind": "calendar" },
              { "id": "hifz", "name": "Hifz", "url": "https://hifz.test", "kind": "hifz" } ] }
            """);
        Apps.Answers["http://jobs.test/api/state"] = """{"lastFetch":"2026-12-04T07:35:35","counts":{"inbox":3,"applied":2,"rejected":0,"hidden":1,"mail":1}}""";
        Apps.Answers["http://jobs.test/api/ads?list=inbox"] = """
            [{"id":"a","headline":"Old but good","employer":"A","municipality":"Luleå","points":14,"daysLeft":10,"isNew":false,"mark":"Saved"},
             {"id":"b","headline":"New one","employer":"B","municipality":"Göteborg","points":11,"daysLeft":2,"isNew":true,"mark":"None"},
             {"id":"c","headline":"Last day","employer":"C","points":12,"daysLeft":0,"isNew":false,"mark":"None"}]
            """;
        Apps.Answers["http://jobs.test/api/ads?list=applied"] = $$"""
            [{"headline":"Applied today","employer":"D","markedAt":"{{DateTime.Now:s}}"},
             {"headline":"Applied before","employer":"E","markedAt":"2026-01-02T10:00:00"}]
            """;
        Apps.Answers["http://mail.test/api/done"] = """[{"id":9,"from":"Anna","subject":"Hej","summary":"Anna said hi.","doneAt":"2026-12-04T09:00:00"}]""";
        Apps.Answers["http://mail.test/api/state"] = """{"lastCheck":"2026-12-04T07:42:16+01:00","status":{"running":false},"counts":{"important":2}}""";
        Apps.Answers["http://mail.test/api/mails?view=important"] = """
            [{"id":1,"fromName":"","fromAddress":"hr@volvo.se","subject":"Intervju","summary":"Volvo wants an interview on Tuesday.","received":"2026-12-04T07:00:00"},
             {"id":2,"fromName":"Anna","fromAddress":"anna@x.se","subject":"Hej","summary":null,"received":"2026-12-03T18:00:00"}]
            """;
        // The calendar isn't running.
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton(new AppsHttp(new HttpClient(Apps))))));
    }

    public void Dispose()
    {
        Factory.Dispose();
        try { Directory.Delete(Home, recursive: true); } catch (IOException) { }
    }
}

public class HomeTests(DashboardFixture fx) : IClassFixture<DashboardFixture>
{
    async Task<JsonElement> Home() => await fx.Factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/home");
    static JsonElement Part(JsonElement home, string id) => home.GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("id").GetString() == id);

    [Fact]
    public async Task Lists_the_apps_in_order()
    {
        var apps = await fx.Factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/apps");
        Assert.Equal("Sam", apps.GetProperty("name").GetString());
        Assert.Equal(["jobs", "inbox", "calendar", "hifz"], apps.GetProperty("apps").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Sums_up_the_jobs_with_new_ones_first()
    {
        var jobs = Part(await Home(), "jobs").GetProperty("data");
        Assert.Equal((3, 1, 2, 1), (jobs.GetProperty("open").GetInt32(), jobs.GetProperty("fresh").GetInt32(), jobs.GetProperty("closing").GetInt32(), jobs.GetProperty("mail").GetInt32()));
        Assert.Equal(["New one", "Old but good", "Last day"], jobs.GetProperty("top").EnumerateArray().Select(j => j.GetProperty("headline").GetString()));
        Assert.True(jobs.GetProperty("top")[1].GetProperty("saved").GetBoolean());
        // Only jobs closing today or tomorrow are due, today first.
        Assert.Equal(["c"], jobs.GetProperty("due").EnumerateArray().Select(j => j.GetProperty("id").GetString()));
        Assert.Equal("Applied today", Assert.Single(jobs.GetProperty("appliedToday").EnumerateArray()).GetProperty("headline").GetString());
    }

    [Fact]
    public async Task Sums_up_the_important_email()
    {
        var mail = Part(await Home(), "inbox").GetProperty("data");
        Assert.Equal(2, mail.GetProperty("important").GetInt32());
        var top = mail.GetProperty("top");
        Assert.Equal("hr@volvo.se", top[0].GetProperty("from").GetString()); // no name, so the address
        Assert.Equal("Anna", top[1].GetProperty("from").GetString());
        Assert.Equal(1, top[0].GetProperty("id").GetInt64());
        Assert.Equal("Anna", Assert.Single(mail.GetProperty("doneToday").EnumerateArray()).GetProperty("from").GetString());
    }

    [Fact]
    public async Task An_app_that_is_down_gets_a_plain_note_and_the_rest_still_show()
    {
        var home = await Home();
        var cal = Part(home, "calendar");
        Assert.False(cal.GetProperty("up").GetBoolean());
        Assert.Contains("Calendar isn't answering", cal.GetProperty("problem").GetString());
        Assert.True(Part(home, "jobs").GetProperty("up").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Part(home, "hifz").GetProperty("data").GetProperty("doneAt").ValueKind);
    }

    [Fact]
    public async Task Reads_this_week_from_the_calendar()
    {
        fx.Apps.Answers["http://cal.test/api/events"] = """[{"title":"Lab 3","start":"2026-12-11T00:00:00","end":"2026-12-12T00:00:00","allDay":true,"calendarId":"work"}]""";
        fx.Apps.Answers["http://cal.test/api/state"] = """{"calendars":[{"id":"work","color":"#999999"}]}""";
        fx.Apps.Answers["http://cal.test/api/done"] = """[{"title":"Lab 2","doneAt":"2026-12-04T10:00:00"}]""";
        try
        {
            var cal = Part(await Home(), "calendar");
            var e = Assert.Single(cal.GetProperty("data").GetProperty("events").EnumerateArray());
            Assert.Equal(("Lab 3", "#999999"), (e.GetProperty("title").GetString(), e.GetProperty("color").GetString()));
            var asked = fx.Apps.Asked.Last(u => u.StartsWith("http://cal.test/api/events"));
            Assert.Contains($"from={DateTime.Today:yyyy-MM-dd}T00%3A00%3A00", asked);
        }
        finally
        {
            fx.Apps.Answers.Remove("http://cal.test/api/events");
            fx.Apps.Answers.Remove("http://cal.test/api/state");
            fx.Apps.Answers.Remove("http://cal.test/api/done");
        }
    }

    [Fact]
    public async Task Apps_on_this_Mac_open_through_the_dashboard()
    {
        var apps = await fx.Factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/apps");
        var urls = apps.GetProperty("apps").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetString()!, a => a.GetProperty("url").GetString());
        // The test apps aren't on this Mac, so they open as they are.
        Assert.Equal("http://jobs.test/", urls["jobs"]);
        Assert.True(new AppLink("x", "X", "http://localhost:5317").IsLocal);
        Assert.Equal("/apps/x/", new AppLink("x", "X", "http://127.0.0.1:5317").FrameUrl);
        Assert.False(new AppLink("h", "H", "https://hafiz-two.vercel.app").IsLocal);
    }

    [Fact]
    public async Task Ticking_Hifz_needs_the_header_and_is_remembered_for_today()
    {
        var c = fx.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/hifz", new { done = true })).StatusCode);
        c.DefaultRequestHeaders.Add("X-Dashboard", "1");
        (await c.PostAsJsonAsync("/api/hifz", new { done = true })).EnsureSuccessStatusCode();
        Assert.NotEqual(JsonValueKind.Null, Part(await Home(), "hifz").GetProperty("data").GetProperty("doneAt").ValueKind);
        (await c.PostAsJsonAsync("/api/hifz", new { done = false })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, Part(await Home(), "hifz").GetProperty("data").GetProperty("doneAt").ValueKind);
    }

    [Fact]
    public async Task An_app_address_without_the_slash_gets_it()
    {
        var c = fx.Factory.CreateClient(new() { AllowAutoRedirect = false });
        var r = await c.GetAsync("/apps/calendar");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/apps/calendar/", r.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Shows_the_run_that_applies_by_itself_when_the_jobs_app_has_it()
    {
        Assert.Equal(JsonValueKind.Null, Part(await Home(), "jobs").GetProperty("data").GetProperty("auto").ValueKind); // an older one

        fx.Apps.Answers["http://jobs.test/api/autopilot/short"] = """{"on":true,"started":true,"time":"08:30","stopped":null,"doneToday":false,"ready":7,"held":2,"applied":[]}""";
        try
        {
            var auto = Part(await Home(), "jobs").GetProperty("data").GetProperty("auto");
            Assert.Equal((true, "08:30", 7, 2), (auto.GetProperty("on").GetBoolean(), auto.GetProperty("time").GetString(), auto.GetProperty("ready").GetInt32(), auto.GetProperty("held").GetInt32()));
        }
        finally { fx.Apps.Answers.Remove("http://jobs.test/api/autopilot/short"); }
    }
}
