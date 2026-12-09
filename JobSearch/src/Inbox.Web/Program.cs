using Inbox.Core;
using JobSearch.Core.Applying;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;

// The inbox website: http://localhost:5318. It only listens on this Mac, reads
// new mail every few minutes while it runs, and never changes anything in the mailbox.

InboxHome.Prepare();

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddSingleton<IMailConnector, RealMailConnector>();
var app = builder.Build();

// Another site open in the browser could try to send requests here. Changes
// need this header, which a page from another site can't add without asking first.
app.Use(async (ctx, next) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Inbox"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

// A mistake in settings.json shows on the page instead of a blank error.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (InvalidDataException e)
    {
        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await ctx.Response.WriteAsJsonAsync(new { problem = e.Message });
    }
});

app.UseDefaultFiles();
// "no-cache" makes the browser ask if the page changed, so an update shows right away.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

var status = new CheckStatus();
var checking = new SemaphoreSlim(1, 1);
var connector = app.Services.GetRequiredService<IMailConnector>();

InboxStore Open() => InboxStore.OpenFile(InboxHome.DatabasePath);

// Done here is done in the job site too (5317), which keeps its own copy of job emails.
var peers = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
var jobsUrl = app.Configuration["JobsUrl"] ?? "http://127.0.0.1:5317/";
void TellJobs(string messageId, bool done)
{
    if (string.IsNullOrEmpty(jobsUrl)) return;
    _ = Task.Run(async () =>
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(jobsUrl), "api/mail/by-message"))
            { Content = JsonContent.Create(new { messageId, done }) };
            req.Headers.Add("X-Jobs", "1");
            await peers.SendAsync(req);
        }
        catch (Exception) { } // the job site isn't running, or doesn't have this email
    });
}
InboxSettings LoadSettings() => InboxSettings.Load(InboxHome.SettingsPath);

// Done in either app is done in both: an email can reach one app before the other, and then a tick sent across is lost.
async Task SyncDoneWithJobs(CancellationToken ct)
{
    if (string.IsNullOrEmpty(jobsUrl)) return;
    List<JobMailDone>? jobs;
    try { jobs = await peers.GetFromJsonAsync<List<JobMailDone>>(new Uri(new Uri(jobsUrl), "api/mail/done-state"), ct); }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return; } // the job site isn't running
    if (jobs is null) return;
    using var store = Open();
    var (here, there) = DoneSync.Compare(jobs.Where(j => j.MessageId is not null).Select(j => (j.MessageId!, j.Done)), store.DoneOf);
    foreach (var id in here) store.SetDoneByMessageId(id, true);
    foreach (var id in there) TellJobs(id, true);
}

async Task Check(CancellationToken ct)
{
    if (!await checking.WaitAsync(0, ct)) return;
    try
    {
        var settings = LoadSettings();
        if (string.IsNullOrWhiteSpace(settings.MailUser))
        {
            status.Finish($"Add your email address as mailUser in {InboxHome.SettingsPath}.");
            return;
        }
        status.Set("Connecting");
        using var store = Open();
        await using var source = connector.Connect(settings);
        var result = await Checker.RunAsync(settings, store, source, connector.Ai(settings), DateTime.Now, status, ct);
        await SyncDoneWithJobs(ct);
        status.Finish(result.Problem);
    }
    catch (MailException e) { status.Finish(e.Message); }
    catch (InvalidDataException e) { status.Finish(e.Message); }
    catch (OperationCanceledException) { status.Finish(null); }
    catch (Exception e)
    {
        app.Logger.LogError(e, "The mail check failed");
        status.Finish("Something went wrong while checking. The details are in the log.");
    }
    finally { checking.Release(); }
}

// Checks when it starts, then every few minutes.
app.Lifetime.ApplicationStarted.Register(() =>
{
    if (app.Configuration["NoTimer"] == "1") return;
    var stop = app.Lifetime.ApplicationStopping;
    _ = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            await Check(stop);
            var minutes = 15;
            try { minutes = Math.Max(5, LoadSettings().CheckMinutes); } catch (InvalidDataException) { }
            try { await Task.Delay(TimeSpan.FromMinutes(minutes), stop); } catch (OperationCanceledException) { }
        }
    });
});

app.MapGet("/api/state", () =>
{
    var settings = LoadSettings();
    using var store = Open();
    var user = settings.MailUser.Trim();
    return new
    {
        user,
        hasPassword = user.Length > 0 && connector.HasPassword(settings),
        keychainCommand = user.Length > 0 ? Keychain.AddCommand(user, settings.KeychainService) : null,
        lastCheck = store.LastCheck,
        status = status.Snapshot(),
        counts = store.Counts(),
        categories = store.Categories(),
    };
});

app.MapPost("/api/check", () =>
{
    if (checking.CurrentCount == 0) return Results.Accepted();
    _ = Task.Run(() => Check(app.Lifetime.ApplicationStopping));
    return Results.Accepted();
});

app.MapGet("/api/mails", (string? view, string? category, int? offset) =>
{
    using var store = Open();
    return store.List(onlyImportant: view != "all", category: string.IsNullOrWhiteSpace(category) ? null : category,
        offset: Math.Max(0, offset ?? 0));
});

app.MapGet("/api/search", (string? q, bool? important, bool? newest, int? offset) =>
{
    using var store = Open();
    return store.Search(q ?? "", important ?? false, newest ?? false, offset: Math.Max(0, offset ?? 0));
});

app.MapGet("/api/mails/{id:long}", (long id) =>
{
    using var store = Open();
    var m = store.Find(id);
    if (m is null) return Results.NotFound();
    // Apple Mail opens an email from its Message-ID with a message: link.
    var mailLink = m.MessageId.Contains('@') ? "message://" + Uri.EscapeDataString($"<{m.MessageId}>") : null;
    return Results.Ok(new { m.Row, m.To, m.Body, m.Attachments, m.Draft, replyTo = m.ReplyAddress, mailLink });
});

app.MapPost("/api/mails/{id:long}/mark", (long id, MarkRequest req) =>
{
    using var store = Open();
    return store.SetMark(id, req.Important) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/api/mails/{id:long}/done", (long id, DoneRequest req) =>
{
    using var store = Open();
    var mail = store.Find(id);
    if (mail is null || !store.SetDone(id, req.Done)) return Results.NotFound();
    TellJobs(mail.MessageId, req.Done);
    return Results.NoContent();
});

// The job site ticked this email off (or back), so do the same here. It doesn't tell the job site back.
app.MapPost("/api/mails/by-message", (DoneByMessage d) =>
{
    if (string.IsNullOrEmpty(d.MessageId)) return Results.BadRequest(new { problem = "Which email?" });
    using var store = Open();
    return store.SetDoneByMessageId(d.MessageId, d.Done) ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/api/done", (DateTime? since) =>
{
    using var store = Open();
    return store.DoneSince(since ?? DateTime.Today)
        .Select(d => new { id = d.Id, from = d.From, subject = d.Subject, summary = d.Summary, doneAt = d.DoneAt });
});

app.MapPost("/api/mails/{id:long}/draft", (long id, DraftRequest req) =>
{
    using var store = Open();
    return store.SaveDraft(id, req.Text) ? Results.NoContent() : Results.NotFound();
});

// The local AI writes a reply. "note" says what I want to answer, if anything.
app.MapPost("/api/mails/{id:long}/reply", async (long id, ReplyRequest req, CancellationToken ct) =>
{
    var settings = LoadSettings();
    MailFull? mail;
    using (var store = Open()) mail = store.Find(id);
    if (mail is null) return Results.NotFound();
    try
    {
        var text = await connector.WriteReplyAsync(settings, mail, req.Note, ct);
        using var store = Open();
        store.SaveDraft(id, text);
        return Results.Ok(new { text });
    }
    catch (LetterException e)
    {
        return Results.Json(new { problem = e.Message }, statusCode: 503);
    }
});

// Opens the reply as a new message in Apple Mail, with their email quoted. I press send there.
app.MapPost("/api/mails/{id:long}/open-reply", async (long id, DraftRequest req) =>
{
    var text = (req.Text ?? "").Trim();
    if (text.Length == 0) return Results.BadRequest(new { problem = "Write the reply first." });
    using var store = Open();
    var mail = store.Find(id);
    if (mail is null) return Results.NotFound();
    store.SaveDraft(id, text);
    var problem = await connector.OpenInMailAsync(Replies.Draft(mail, text));
    if (problem is not null) return Results.Json(new { problem }, statusCode: 503);
    // Answered, so it's handled.
    if (store.SetDone(id, true)) TellJobs(mail.MessageId, true);
    return Results.NoContent();
});

app.MapPost("/api/senders", (SenderRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Address)) return Results.BadRequest(new { problem = "Which sender?" });
    using var store = Open();
    store.SetSender(req.Address.Trim(), req.Important);
    return Results.NoContent();
});

app.Run();

record MarkRequest(bool? Important);
record SenderRequest(string? Address, bool? Important);
record DoneRequest(bool Done);
record DoneByMessage(string? MessageId, bool Done);
record DraftRequest(string? Text);
record ReplyRequest(string? Note);

/// <summary>The real mailbox and AI. The tests swap this for fakes.</summary>
public interface IMailConnector
{
    IInboxSource Connect(InboxSettings settings);
    IMailAi Ai(InboxSettings settings);
    bool HasPassword(InboxSettings settings);
    Task<string> WriteReplyAsync(InboxSettings settings, MailFull mail, string? note, CancellationToken ct);

    /// <summary>Opens a new message in Mail. Null if it worked, otherwise what went wrong.</summary>
    Task<string?> OpenInMailAsync(EmailDraft draft);
}

sealed class RealMailConnector : IMailConnector
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(3) };

    public IInboxSource Connect(InboxSettings s) =>
        new ImapInboxSource(s.MailHost, s.MailPort, s.MailUser.Trim(), Keychain.Password(s.MailUser.Trim(), s.KeychainService), s.SkipFolders);

    public IMailAi Ai(InboxSettings s) => new OllamaMailAi(_http, s.OllamaUrl, s.Model, s.AboutMe);

    public bool HasPassword(InboxSettings s) => Keychain.Has(s.MailUser.Trim(), s.KeychainService);

    public Task<string> WriteReplyAsync(InboxSettings s, MailFull mail, string? note, CancellationToken ct) =>
        Replies.WriteAsync(_http, s, mail, note, ct);

    public async Task<string?> OpenInMailAsync(EmailDraft draft)
    {
        var problem = await EmailApplication.OpenInMailAsync(draft, []);
        // The job tool's message names its own app; this one is inbox-web.
        return problem?.Replace("the job tool", "the inbox").Replace("under jobs-web", "under inbox-web");
    }
}

// Lets the tests start the app.
public partial class Program;
record JobMailDone(string? MessageId, bool Done);
