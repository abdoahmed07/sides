using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenda.Core;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agenda.Tests;

/// <summary>Fake iCloud, mail and AI, so the website never touches the real calendar.</summary>
public sealed class FakeAgendaConnector : IAgendaConnector
{
    public FakeCalendar Cal { get; } = new();
    public FakeReader Reader { get; } = new();
    public FakePhoneMail Mail { get; } = new();
    public List<string> Notes { get; } = [];
    public ICalendarSource Calendar(AgendaSettings settings) => Cal;
    IEventReader IAgendaConnector.Reader(AgendaSettings settings) => Reader;
    public IPhoneMailSource PhoneMail(AgendaSettings settings) => Mail;
    public bool HasPassword(AgendaSettings settings) => true;
    public void Notify(string title, string text) { lock (Notes) Notes.Add($"{title}: {text}"); }
}

public sealed class WebFixture : IDisposable
{
    public string Home { get; } = Path.Combine(Path.GetTempPath(), $"agenda-web-{Guid.NewGuid():N}");
    public FakeAgendaConnector Connector { get; } = new();
    public WebApplicationFactory<Program> Factory { get; }

    public WebFixture()
    {
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("AGENDA_HOME", Home);
        File.WriteAllText(Path.Combine(Home, "settings.json"), """{ "user": "me@icloud.com", "defaultCalendar": "Work" }""");
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("NoTimer", "1");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<IAgendaConnector>(Connector)));
        });
    }

    public void Dispose()
    {
        Factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Home, recursive: true); } catch (IOException) { }
    }
}

public class WebTests(WebFixture web) : IClassFixture<WebFixture>
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    HttpClient Client(bool header = true)
    {
        var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        if (header) c.DefaultRequestHeaders.Add("X-Agenda", "1");
        return c;
    }

    [Fact]
    public async Task State_lists_the_calendars_and_the_default()
    {
        var s = await Client().GetFromJsonAsync<JsonElement>("/api/state");
        Assert.True(s.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(2, s.GetProperty("calendars").GetArrayLength());
        Assert.False(string.IsNullOrEmpty(s.GetProperty("calendarId").GetString()));
    }

    [Fact]
    public async Task Changes_need_the_header()
    {
        var r = await Client(header: false).PostAsJsonAsync("/api/events", new { title = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Add_change_and_delete_an_event()
    {
        var c = Client();
        var start = new DateTime(2027, 1, 12, 10, 0, 0);
        var r = await c.PostAsJsonAsync("/api/events", new { calendarId = "home", title = "Exam", start, end = start.AddHours(3), allDay = false });
        r.EnsureSuccessStatusCode();
        var e = await r.Content.ReadFromJsonAsync<EventItem>(Json);
        Assert.Equal("Exam", e!.Title);

        var list = await c.GetFromJsonAsync<List<EventItem>>("/api/events?from=2027-01-01T00:00:00&to=2027-02-01T00:00:00", Json);
        Assert.Contains(list!, x => x.Uid == e.Uid);

        (await c.PostAsJsonAsync("/api/events/update", new { e.CalendarId, title = "Exam in math", start, end = start.AddHours(4), allDay = false, e.Href, e.ETag, e.Uid }))
            .EnsureSuccessStatusCode();
        Assert.Equal("Exam in math", web.Connector.Cal.Events.Single(x => x.Uid == e.Uid).Title);

        (await c.PostAsJsonAsync("/api/events/delete", new { e.CalendarId, e.Href, start, end = start })).EnsureSuccessStatusCode();
        Assert.DoesNotContain(web.Connector.Cal.Events, x => x.Uid == e.Uid);
    }

    [Fact]
    public async Task Bad_events_get_a_plain_answer()
    {
        var c = Client();
        var start = new DateTime(2027, 1, 12, 10, 0, 0);
        var r = await c.PostAsJsonAsync("/api/events", new { calendarId = "home", title = "", start, end = start });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("title", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
        var far = await c.GetAsync("/api/events?from=2027-01-01T00:00:00&to=2028-01-01T00:00:00");
        Assert.Equal(HttpStatusCode.BadRequest, far.StatusCode);
    }

    [Fact]
    public async Task Reading_text_finds_events_without_adding_them()
    {
        var before = web.Connector.Cal.Events.Count;
        var form = new MultipartFormDataContent { { new StringContent("dentist tomorrow 14:30"), "text" } };
        var r = await Client().PostAsync("/api/read", form);
        r.EnsureSuccessStatusCode();
        var drafts = await r.Content.ReadFromJsonAsync<List<EventDraft>>(Json);
        Assert.Equal("Dentist", Assert.Single(drafts!).Title);
        Assert.Equal(before, web.Connector.Cal.Events.Count);

        var empty = await Client().PostAsync("/api/read", new MultipartFormDataContent { { new StringContent(""), "text" } });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task What_isnt_happening_comes_out_and_can_come_back()
    {
        var c = Client();
        var start = new DateTime(2027, 5, 3, 9, 0, 0);
        var e = await (await c.PostAsJsonAsync("/api/events", new { calendarId = "work", title = "Haircut", start, end = start.AddHours(1), allDay = false, source = "jarvis", ringMinutes = 60 }))
            .Content.ReadFromJsonAsync<EventItem>(Json);
        Assert.Contains((await c.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("recent").EnumerateArray(), a => a.GetProperty("source").GetString() == "jarvis");

        var r = await c.PostAsJsonAsync("/api/events/remove", new { e!.CalendarId, e.Href, e.Uid, e.Title, start, end = start.AddHours(1) });
        var id = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.DoesNotContain(web.Connector.Cal.Events, x => x.Uid == e.Uid);
        // It isn't something I did, so it doesn't count as done.
        Assert.DoesNotContain("Haircut", await c.GetStringAsync("/api/done?since=2020-01-01T00:00:00"));

        (await c.PostAsync($"/api/done/{id}/undo", null)).EnsureSuccessStatusCode();
        Assert.Contains(web.Connector.Cal.Events, x => x.Uid == e.Uid);
    }

    [Fact]
    public async Task A_repeat_it_doesnt_know_gets_a_plain_answer()
    {
        var start = new DateTime(2027, 5, 3, 9, 0, 0);
        var r = await Client().PostAsJsonAsync("/api/events", new { calendarId = "work", title = "X", start, end = start.AddHours(1), repeat = "hourly" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public void An_older_file_still_opens()
    {
        var path = Path.Combine(web.Home, "old.db");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            db.Open();
            var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE done (id INTEGER PRIMARY KEY AUTOINCREMENT, calendar_id TEXT NOT NULL, href TEXT NOT NULL, title TEXT NOT NULL, start TEXT NOT NULL,
                    all_day INTEGER NOT NULL, ics TEXT NOT NULL, done_at TEXT NOT NULL, undone INTEGER NOT NULL DEFAULT 0);
                INSERT INTO done (calendar_id, href, title, start, all_day, ics, done_at) VALUES ('home', '/x.ics', 'Gym', '2026-12-20T18:00:00', 0, 'BEGIN', '2026-12-20T19:00:00');
                """;
            cmd.ExecuteNonQuery();
        }
        for (var i = 0; i < 2; i++)
        {
            using var store = AgendaStore.OpenFile(path);
            Assert.Equal("Gym", Assert.Single(store.DoneSince(new(2026, 12, 1))).Title);
        }
    }

    [Fact]
    public async Task Added_events_show_up_lately_and_can_be_undone()
    {
        var c = Client();
        var start = new DateTime(2027, 2, 3, 9, 0, 0);
        (await c.PostAsJsonAsync("/api/events", new { calendarId = "work", title = "From a picture", start, end = start.AddHours(1), allDay = false, source = "picture" }))
            .EnsureSuccessStatusCode();
        var recent = (await c.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("recent").EnumerateArray()
            .First(a => a.GetProperty("title").GetString() == "From a picture");
        Assert.Equal("picture", recent.GetProperty("source").GetString());

        (await c.PostAsync($"/api/added/{recent.GetProperty("id").GetInt64()}/undo", null)).EnsureSuccessStatusCode();
        Assert.DoesNotContain(web.Connector.Cal.Events, x => x.Title == "From a picture");
    }

    [Fact]
    public async Task Ticking_off_removes_it_and_Undo_puts_it_back()
    {
        var c = Client();
        var start = DateTime.Today.AddHours(13);
        var e = await (await c.PostAsJsonAsync("/api/events", new { calendarId = "work", title = "Lab 3", start, end = start.AddHours(1), allDay = false }))
            .Content.ReadFromJsonAsync<EventItem>(Json);

        var r = await c.PostAsJsonAsync("/api/events/done", new { e!.CalendarId, e.Href, e.Uid, e.Title, start, end = e.End });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        var id = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.DoesNotContain(web.Connector.Cal.Events, x => x.Href == e.Href);

        var done = await c.GetFromJsonAsync<JsonElement>("/api/done");
        var d = done.EnumerateArray().First(x => x.GetProperty("id").GetInt64() == id);
        Assert.Equal("Lab 3", d.GetProperty("title").GetString());
        Assert.False(d.TryGetProperty("ics", out _)); // the saved copy stays on the Mac

        (await c.PostAsync($"/api/done/{id}/undo", null)).EnsureSuccessStatusCode();
        Assert.Contains(web.Connector.Cal.Events, x => x.Href == e.Href);
        Assert.DoesNotContain((await c.GetFromJsonAsync<JsonElement>("/api/done")).EnumerateArray(), x => x.GetProperty("id").GetInt64() == id);
    }

    [Fact]
    public async Task A_repeating_event_is_not_ticked_off()
    {
        var start = DateTime.Today.AddHours(17);
        var gym = new EventItem("gym", "home", "https://cal/home/gym.ics", null, "Gym", start, start.AddHours(1), false, null, null, true);
        web.Connector.Cal.Events.Add(gym);
        var r = await Client().PostAsJsonAsync("/api/events/done", new { gym.CalendarId, gym.Href, gym.Uid, gym.Title, start, end = gym.End });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains(web.Connector.Cal.Events, x => x.Href == gym.Href);
    }
}
