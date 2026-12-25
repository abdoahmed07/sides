using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.Core;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Jarvis.Tests;

public sealed class WebFixture : IDisposable
{
    public string Home { get; } = Path.Combine(Path.GetTempPath(), $"jarvis-web-{Guid.NewGuid():N}");
    public FakeCalendar Cal { get; } = new();
    public FakeClaude Claude { get; } = new();
    public FakeMaker Maker { get; } = new();
    public WebApplicationFactory<Program> Factory { get; }

    public WebFixture()
    {
        Environment.SetEnvironmentVariable("JARVIS_HOME", Home);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("NoTimer", "1");
            b.ConfigureServices(s =>
            {
                s.Replace(ServiceDescriptor.Singleton<ICalendar>(Cal));
                s.Replace(ServiceDescriptor.Singleton<IUnderstand>(new FakeUnderstand()));
                s.Replace(ServiceDescriptor.Singleton<IClaude>(Claude));
                s.Replace(ServiceDescriptor.Singleton<IQuestionMaker>(Maker));
                s.Replace(ServiceDescriptor.Singleton(new Ear(new HttpClient(), "http://127.0.0.1:1")));
            });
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
    HttpClient Client(bool header = true)
    {
        var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        if (header) c.DefaultRequestHeaders.Add("X-Jarvis", "1");
        return c;
    }

    static async Task<List<JsonElement>> Lines(HttpResponseMessage r) =>
        [.. (await r.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];

    [Theory]
    [InlineData("/api/say")]
    [InlineData("/api/undo/1")]
    [InlineData("/api/pause")]
    [InlineData("/api/thoughts/1/done")]
    [InlineData("/api/study/1/done")]
    [InlineData("/api/study/files/X1234Y?name=a.txt")]
    public async Task Another_website_cant_give_orders(string url) =>
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(header: false).PostAsJsonAsync(url, new { text = "remind me at 5 to call", paused = true })).StatusCode);

    [Fact]
    public async Task Another_address_isnt_let_in()
    {
        using var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://evil.example") });
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/state")).StatusCode);
    }

    [Fact]
    public async Task A_message_comes_back_as_lines_and_can_be_undone()
    {
        var c = Client();
        var r = await c.PostAsJsonAsync("/api/say", new { text = "Dentist på Kungsgatan on 9 June at 14:00" });
        Assert.Equal("application/x-ndjson", r.Content.Headers.ContentType!.MediaType);
        var lines = await Lines(r);
        var card = lines.Single(l => l.TryGetProperty("card", out _)).GetProperty("card");
        Assert.Equal(("event", "Dentist"), (card.GetProperty("kind").GetString(), card.GetProperty("title").GetString()));
        var undo = card.GetProperty("undo").GetInt64();
        var state = await c.GetFromJsonAsync<JsonElement>("/api/state");
        Assert.Equal(undo, state.GetProperty("did")[0].GetProperty("undo").GetInt64());
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/undo/{undo}", null)).StatusCode);
        state = await c.GetFromJsonAsync<JsonElement>("/api/state");
        Assert.True(state.GetProperty("did")[0].GetProperty("undone").GetBoolean());
        Assert.Contains("can't find", (await (await c.PostAsync("/api/undo/99999", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
    }

    [Fact]
    public async Task The_phone_button_gets_plain_text()
    {
        var r = await Client().PostAsJsonAsync("/api/say?plain=1", new { text = "Idea: a night mode" });
        Assert.Equal("Saved. It's under Thoughts.\nA night mode. A thought", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Hearing_without_the_speech_model_says_so()
    {
        var r = await Client().PostAsync("/api/hear", new ByteArrayContent(new byte[100_000]));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.StartsWith("The speech model isn't running", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
    }

    [Fact]
    public async Task A_website_it_built_runs_in_a_sandbox()
    {
        var c = Client();
        web.Claude.Work = (job, _, _) => { File.WriteAllText(Path.Combine(job.Folder, "index.html"), "<h1>Hi</h1>"); return Task.FromResult(new ClaudeAnswer("Made it.")); };
        var url = (await Lines(await c.PostAsJsonAsync("/api/say", new { text = "create a website for a café" }))).Single(l => l.TryGetProperty("card", out _)).GetProperty("card").GetProperty("url").GetString();
        Assert.Equal("sites/cafe/", url);
        var r = await c.GetAsync("/" + url);
        Assert.Equal("<h1>Hi</h1>", await r.Content.ReadAsStringAsync());
        var policy = string.Join(";", r.Headers.GetValues("Content-Security-Policy"));
        Assert.StartsWith("sandbox", policy);
        Assert.Equal("utf-8", r.Content.Headers.ContentType?.CharSet);
        Assert.DoesNotContain("allow-same-origin", policy);
        // Nothing else of Jarvis' folder can be opened.
        foreach (var other in new[] { "/sites/../jarvis.db", "/sites/%2e%2e/jarvis.db", "/jarvis.db", "/notes/", "/sites/.old/" })
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(other)).StatusCode);
    }

    [Fact]
    public void The_first_start_makes_the_settings()
    {
        Client();
        var s = JarvisSettings.Load(Path.Combine(web.Home, "settings.json"));
        Assert.Equal((10, 60, "sonnet", "opus", "http://localhost:5319"), (s.LooksPerDay, s.RingMinutes, s.LookModel, s.BuildModel, s.AgendaUrl));
        Assert.Empty(KeyDates.Load(Path.Combine(web.Home, "dates.json"))); // only an example, in comments
    }

    [Fact]
    public async Task Takes_my_slides_and_has_questions_from_them()
    {
        using var c = Client();
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/study")).GetProperty("setUp").GetBoolean());
        var day = DateTime.Today.AddDays(10);
        using (var store = new JarvisStore(web.Home + "/jarvis.db")) store.SaveExam(new("X1234Y", "X1234Y 0009", day.AddHours(9), day.AddHours(14), 0, ["Sorting"]));
        new StudyHabits().Save(web.Home + "/study.md", []);
        web.Maker.Make = _ => [new("Why is heapsort always as fast?", "The heap is always log n deep.", 1)];

        var sent = await c.PostAsync("/api/study/files/X1234Y?name=F%C3%B6rel%C3%A4sning%203.txt", new StringContent("The heap is always log n deep, so heapsort is always as fast."));
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        JsonElement exam = default;
        for (var i = 0; i < 100; i++) // it's made in the background
        {
            exam = (await c.GetFromJsonAsync<JsonElement>("/api/study")).GetProperty("exams")[0];
            if (exam.GetProperty("due").GetInt32() == 1) break;
            await Task.Delay(50);
        }
        Assert.Equal(("Föreläsning 3.txt", 1), (exam.GetProperty("files")[0].GetProperty("name").GetString(), exam.GetProperty("files")[0].GetProperty("questions").GetInt32()));
        Assert.NotEmpty((await c.GetFromJsonAsync<JsonElement>("/api/study/plan")).EnumerateArray());

        var wrong = await c.PostAsync("/api/study/files/X1234Y?name=song.mp3", new StringContent("la la"));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("PDF", (await wrong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
        await c.PostAsync($"/api/study/files/{exam.GetProperty("files")[0].GetProperty("id").GetInt64()}/remove", null);
        Assert.Equal(0, (await c.GetFromJsonAsync<JsonElement>("/api/study")).GetProperty("due").GetInt32());
    }
}
