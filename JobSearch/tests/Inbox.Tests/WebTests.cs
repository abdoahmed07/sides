using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inbox.Core;
using JobSearch.Core.Applying;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Inbox.Tests;

/// <summary>A connector with the fake mailbox and AI, so the website never reads real mail.</summary>
public sealed class FakeConnector(FakeSource source) : IMailConnector
{
    public List<EmailDraft> Opened { get; } = [];
    public IInboxSource Connect(InboxSettings settings) => source;
    public IMailAi Ai(InboxSettings settings) => new FakeAi();
    public bool HasPassword(InboxSettings settings) => true;

    public Task<string> WriteReplyAsync(InboxSettings settings, MailFull mail, string? note, CancellationToken ct) =>
        Task.FromResult($"Hi,\n\n{note ?? "[answer]"}\n\nMe");

    public Task<string?> OpenInMailAsync(EmailDraft draft)
    {
        Opened.Add(draft);
        return Task.FromResult<string?>(null);
    }
}

/// <summary>Starts the website on a temporary folder with a fake mailbox of three emails.</summary>
public sealed class WebFixture : IDisposable
{
    public string Home { get; } = Path.Combine(Path.GetTempPath(), $"inbox-web-{Guid.NewGuid():N}");
    public WebApplicationFactory<Program> Factory { get; }
    public FakeSource Source { get; } = new();
    public FakeConnector Connector { get; }

    public WebFixture()
    {
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("INBOX_HOME", Home);
        File.WriteAllText(Path.Combine(Home, "settings.json"), """{ "mailUser": "me@test.se" }""");
        var now = DateTime.Now;
        Source.Add("INBOX", "boss@work.se", "Meeting tomorrow", now.AddHours(-1), "Can we meet at 10 about the <project>?", fromName: "Boss");
        Source.Add("INBOX", "noreply@school.se", "Invoice for the course", now.AddHours(-3), "Pay by Friday.", replyTo: "office@school.se");
        Source.Add("INBOX", "shop@store.se", "Big sale", now.AddHours(-2), "Everything is cheap.", bulk: true);
        Source.Add("orders", "shop@store.se", "Your receipt", now.AddDays(-3), "Order 1043 for red shoes.", attachments: ["kvitto.pdf"]);

        Connector = new FakeConnector(Source);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("NoTimer", "1");
            b.UseSetting("JobsUrl", "");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<IMailConnector>(Connector)));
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

    HttpClient Client()
    {
        var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        c.DefaultRequestHeaders.Add("X-Inbox", "1");
        return c;
    }

    /// <summary>Runs a check and waits for it to finish.</summary>
    async Task Checked(HttpClient c)
    {
        // Waits until the time of the last check changes, so it's this check that finished.
        var before = (await c.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("lastCheck").ToString();
        (await c.PostAsJsonAsync("/api/check", new { })).EnsureSuccessStatusCode();
        for (int i = 0; i < 100; i++)
        {
            var state = await c.GetFromJsonAsync<JsonElement>("/api/state");
            if (!state.GetProperty("status").GetProperty("running").GetBoolean() && state.GetProperty("lastCheck").ToString() != before)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException("The check didn't finish.");
    }

    [Fact]
    public async Task Serves_the_page()
    {
        var html = await Client().GetStringAsync("/");
        Assert.Contains("Search all your email", html);
    }

    [Fact]
    public async Task Changes_need_the_header()
    {
        var c = web.Factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/check", new { });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Only_answers_to_localhost()
    {
        var c = Client();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/state");
        req.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Checks_then_lists_searches_and_opens()
    {
        var c = Client();
        await Checked(c);

        var important = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json);
        Assert.Equal(["Meeting tomorrow", "Invoice for the course"], important!.Select(m => m.GetProperty("subject").GetString()));
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=all", Json);
        Assert.Equal(3, all!.Length);

        var found = await c.GetFromJsonAsync<JsonElement[]>("/api/search?q=shoes", Json);
        var hit = Assert.Single(found!);
        Assert.Equal("Other", hit.GetProperty("kind").GetString());
        Assert.Contains("\u0001shoes\u0002", hit.GetProperty("snippet").GetString());

        var id = important![0].GetProperty("id").GetInt64();
        var mail = await c.GetFromJsonAsync<JsonElement>($"/api/mails/{id}", Json);
        Assert.Equal("Can we meet at 10 about the <project>?", mail.GetProperty("body").GetString());
        Assert.StartsWith("message://%3C", mail.GetProperty("mailLink").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/mails/9999")).StatusCode);
    }

    [Fact]
    public async Task Marks_an_email_and_a_sender()
    {
        var c = Client();
        await Checked(c);
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=all", Json);
        var sale = all!.First(m => m.GetProperty("subject").GetString() == "Big sale").GetProperty("id").GetInt64();

        (await c.PostAsJsonAsync($"/api/mails/{sale}/mark", new { important = true })).EnsureSuccessStatusCode();
        Assert.Equal(3, (await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json))!.Length);

        (await c.PostAsJsonAsync($"/api/mails/{sale}/mark", new { important = (bool?)null })).EnsureSuccessStatusCode();
        (await c.PostAsJsonAsync("/api/senders", new { address = "boss@work.se", important = false })).EnsureSuccessStatusCode();
        Assert.Single((await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json))!);

        (await c.PostAsJsonAsync("/api/senders", new { address = "boss@work.se", important = (bool?)null })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json))!.Length);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/senders", new { address = "" })).StatusCode);
    }

    async Task<long> IdOf(HttpClient c, string subject)
    {
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=all", Json);
        return all!.First(m => m.GetProperty("subject").GetString() == subject).GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Done_emails_leave_important_but_stay_in_everything()
    {
        var c = Client();
        await Checked(c);
        var id = await IdOf(c, "Meeting tomorrow");

        (await c.PostAsJsonAsync($"/api/mails/{id}/done", new { done = true })).EnsureSuccessStatusCode();
        var important = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json);
        Assert.DoesNotContain(important!, m => m.GetProperty("id").GetInt64() == id);
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=all", Json);
        Assert.True(all!.First(m => m.GetProperty("id").GetInt64() == id).GetProperty("done").GetBoolean());
        var doneToday = await c.GetFromJsonAsync<JsonElement[]>("/api/done", Json);
        Assert.Equal("Boss", doneToday!.Single(m => m.GetProperty("id").GetInt64() == id).GetProperty("from").GetString());

        (await c.PostAsJsonAsync($"/api/mails/{id}/done", new { done = false })).EnsureSuccessStatusCode();
        important = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=important", Json);
        Assert.Contains(important!, m => m.GetProperty("id").GetInt64() == id);
        Assert.DoesNotContain((await c.GetFromJsonAsync<JsonElement[]>("/api/done", Json))!, m => m.GetProperty("id").GetInt64() == id);
    }

    [Fact]
    public async Task The_job_site_can_tick_off_an_email_by_its_Message_ID()
    {
        var c = Client();
        await Checked(c);
        var id = await IdOf(c, "Invoice for the course");
        string messageId;
        using (var store = InboxStore.OpenFile(Path.Combine(web.Home, "inbox.db"))) messageId = store.Find(id)!.MessageId;

        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/mails/by-message", new { messageId, done = true })).StatusCode);
        var all = await c.GetFromJsonAsync<JsonElement[]>("/api/mails?view=all", Json);
        Assert.True(all!.First(m => m.GetProperty("id").GetInt64() == id).GetProperty("done").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/mails/by-message", new { messageId = "nope", done = true })).StatusCode);
        (await c.PostAsJsonAsync("/api/mails/by-message", new { messageId, done = false })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Writes_a_reply_and_opens_it_in_mail_to_the_reply_to_address()
    {
        var c = Client();
        await Checked(c);
        var id = await IdOf(c, "Invoice for the course");

        var res = await c.PostAsJsonAsync($"/api/mails/{id}/reply", new { note = "I paid it today." });
        var text = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("text").GetString()!;
        Assert.Contains("I paid it today.", text);
        Assert.Equal(text, (await c.GetFromJsonAsync<JsonElement>($"/api/mails/{id}", Json)).GetProperty("draft").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/mails/{id}/open-reply", new { text = " " })).StatusCode);
        (await c.PostAsJsonAsync($"/api/mails/{id}/open-reply", new { text = "Hi,\n\nDone, I paid it.\n\nAbdalla" })).EnsureSuccessStatusCode();

        var draft = web.Connector.Opened.Last();
        Assert.Equal("office@school.se", draft.To);
        Assert.Equal("Re: Invoice for the course", draft.Subject);
        Assert.StartsWith("Hi,\n\nDone, I paid it.", draft.Body);
        Assert.Contains("> Pay by Friday.", draft.Body);
        var mail = await c.GetFromJsonAsync<JsonElement>($"/api/mails/{id}", Json);
        Assert.True(mail.GetProperty("row").GetProperty("done").GetBoolean());
        (await c.PostAsJsonAsync($"/api/mails/{id}/done", new { done = false })).EnsureSuccessStatusCode(); // the other tests share this mailbox
    }
}
