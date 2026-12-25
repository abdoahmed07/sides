using JobSearch.Core;
using JobSearch.Core.Applying;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;
using JobSearch.Core.People;
using JobSearch.Core.Storage;
using JobSearch.Web;

// The website: http://localhost:5317. It only listens on this Mac.

JobHome.Prepare();

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddSingleton<SendLoop>();
builder.Services.AddHostedService(s => s.GetRequiredService<SendLoop>());
builder.Services.AddSingleton<ApplyLoop>();
builder.Services.AddHostedService(s => s.GetRequiredService<ApplyLoop>());
var app = builder.Build();

// Another site open in the browser could try to send requests here. Changes
// need this header, which a page from another site can't add without asking first.
app.Use(async (ctx, next) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Jobs"] != "1")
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
// Always ask for the newest page, so a change shows up without emptying the browser's cache.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

var fetching = new SemaphoreSlim(1, 1);
var reading = new SemaphoreSlim(1, 1);

// Each ad gets its own folder, so two jobs at the same employer don't share one letter file.
static string LetterDir(string adId)
{
    var safe = new string(adId.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
    var dir = Path.Combine(JobHome.Dir, "letters", safe.Length > 0 ? safe : "other");
    Directory.CreateDirectory(dir);
    return dir;
}

// Done in one app is done in the other: the inbox app (5318) has the same emails.
var peers = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
var inboxUrl = app.Configuration["InboxUrl"] ?? "http://127.0.0.1:5318/";
void TellInbox(string messageId, bool done)
{
    if (string.IsNullOrEmpty(inboxUrl)) return;
    _ = Task.Run(async () =>
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(inboxUrl), "api/mails/by-message"))
            { Content = JsonContent.Create(new { messageId, done }) };
            req.Headers.Add("X-Inbox", "1");
            await peers.SendAsync(req);
        }
        catch (Exception) { } // the inbox app isn't running; nothing to tell
    });
}

AdStore Open() => AdStore.OpenFile(JobHome.DatabasePath);
MailStore OpenMail() => MailStore.OpenFile(JobHome.DatabasePath);
OutreachStore OpenOutreach() => OutreachStore.OpenFile(JobHome.DatabasePath);
Settings LoadSettings() => Settings.Load(JobHome.SettingsPath);

app.MapGet("/api/state", () =>
{
    var settings = LoadSettings();
    using var store = Open();
    var now = DateTime.Now;
    var open = store.Open(now, settings.MinPoints);
    return new
    {
        lastFetch = store.LastFetch,
        fetching = fetching.CurrentCount == 0,
        minPoints = settings.MinPoints,
        counts = new
        {
            inbox = open.Count(a => a.Mark is Mark.None or Mark.Saved),
            applied = store.Marked(Mark.Applied).Count,
            rejected = store.Marked(Mark.Rejected).Count,
            hidden = store.Marked(Mark.NotInterested).Count,
            mail = MailCount(),
            people = PeopleCount(),
            auto = AutopilotApi.ToCheck(),
        },
    };
});

int MailCount() { using var m = OpenMail(); return m.CountOpen(); }
int PeopleCount() { using var o = OpenOutreach(); return o.All().Count(x => x.Status == OutreachStatus.Ready); }

app.MapGet("/api/ads", (string list) =>
{
    var settings = LoadSettings();
    using var store = Open();
    var now = DateTime.Now;
    var lastLooked = store.LastShown;
    var ads = list switch
    {
        "inbox" => store.Open(now, settings.MinPoints).Where(a => a.Mark is Mark.None or Mark.Saved).ToList(),
        "rejected" => store.Marked(Mark.Rejected),
        "applied" => store.Marked(Mark.Applied),
        "hidden" => store.Marked(Mark.NotInterested),
        _ => null,
    };
    if (ads is null) return Results.BadRequest(new { problem = $"No list called {list}." });
    using var mails = OpenMail();
    var newest = mails.NewestByAd();

    return Results.Ok(ads.Select(a => new
    {
        a.Id, a.Points, a.Headline, a.Employer, a.Municipality, a.Region, a.WorkingHours,
        a.Deadline,
        daysLeft = a.Deadline is { } d ? (d.Date - now.Date).Days : (int?)null,
        a.Link, applyLink = a.ApplyLink ?? a.Link, a.Reasons, a.FirstSeen, a.Mark, a.MarkedAt,
        source = JobSite.Name(a.Id, a.Link), wholeAd = JobSite.HasWholeAd(a.Id),
        isNew = lastLooked is null || a.FirstSeen > lastLooked,
        mail = newest.TryGetValue(a.Id, out var m) ? new { m.Id, m.Kind, m.Summary, m.Received } : null,
    }));
});

app.MapPost("/api/mark", (MarkRequest req) =>
{
    if (req.Ids is not { Count: > 0 }) return Results.BadRequest(new { problem = "No ads given." });
    using var store = Open();
    var now = DateTime.Now;
    int done = req.Ids.Count(id => store.SetMark(id, req.Mark, now));
    return Results.Ok(new { done });
});

// I've looked at the list, so nothing in it counts as new any more.
app.MapPost("/api/looked", () =>
{
    using var store = Open();
    store.LastShown = DateTime.Now;
    return Results.Ok();
});

app.MapPost("/api/refresh", async () =>
{
    if (!await fetching.WaitAsync(0))
        return Results.Conflict(new { problem = "Already checking for new ads." });
    try
    {
        var settings = LoadSettings();
        using var store = Open();
        using var http = JobFinder.MakeHttp();
        var r = await JobFinder.FindAsync(settings, store, http, DateTime.Now);
        return r.Ok ? Results.Ok(r) : Results.Json(r, statusCode: StatusCodes.Status502BadGateway);
    }
    finally
    {
        fetching.Release();
    }
});

// My details for application forms.
app.MapGet("/api/profile", () => Profile.Load(JobHome.Dir));

app.MapPost("/api/profile", (Profile p) =>
{
    p.Save(JobHome.Dir);
    return Results.Ok();
});

// Shows my CV in Finder, so I can drag it onto an application form.
app.MapPost("/api/cv/show", (CvRequest req) =>
{
    var me = Profile.Load(JobHome.Dir);
    var path = req.Language == Language.Swedish ? me.CvSwedish : me.CvEnglish;
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        return Results.NotFound(new { problem = "Can't find that CV. Check the path under Your details." });
    if (OperatingSystem.IsMacOS())
        System.Diagnostics.Process.Start("open", ["-R", path])?.Dispose();
    return Results.Ok();
});

// The "Fill form" bookmark: filler.js with my details put inside it, so it
// works on any site without talking to this server.
app.MapGet("/api/bookmarklet", (IWebHostEnvironment env) =>
{
    var me = Profile.Load(JobHome.Dir);
    var file = env.WebRootFileProvider.GetFileInfo("filler.js");
    using var reader = new StreamReader(file.CreateReadStream());
    var code = string.Join("\n", reader.ReadToEnd().Split('\n').SkipWhile(l => l.StartsWith("//"))).Trim();
    var data = System.Text.Json.JsonSerializer.Serialize(new
    {
        name = me.Name, email = me.Email, phone = me.Phone, address = me.Address, city = me.City, postalCode = me.PostalCode,
        linkedIn = me.LinkedIn, gitHub = me.GitHub, portfolio = me.Portfolio, salary = me.SalaryWish,
    });
    return Results.Ok(new { href = "javascript:" + Uri.EscapeDataString($"{code}({data});void 0") });
});

app.MapGet("/api/letter/{id}", (string id) =>
{
    using var store = Open();
    return Results.Ok(new { text = store.Letter(id), why = store.Why(id) });
});

app.MapPost("/api/letter/{id}", (string id, LetterText body) =>
{
    using var store = Open();
    if (store.Find(id) is null) return Results.NotFound(new { problem = "No saved ad has that id." });
    store.SaveLetter(id, body.Text ?? "", DateTime.Now);
    return Results.Ok();
});

// My short answer to "why this job?", for forms that ask it.
app.MapPost("/api/why/{id}", (string id, LetterText body) =>
{
    using var store = Open();
    if (store.Find(id) is null) return Results.NotFound(new { problem = "No saved ad has that id." });
    store.SaveWhy(id, (body.Text ?? "").Trim(), DateTime.Now);
    return Results.Ok();
});

// Writes the short answer with the local AI, in the letter's language.
app.MapPost("/api/why/{id}/write", async (string id, WriteRequest req, CancellationToken ct) =>
{
    var settings = LoadSettings();
    var me = Profile.Load(JobHome.Dir);
    if (string.IsNullOrWhiteSpace(me.Facts))
        return Results.BadRequest(new { problem = "Fill in \"About me for cover letters\" under Your details first." });

    var (ad, problem) = await FullAd(id, ct, req.Ad);
    if (ad is null) return problem!;

    var language = req.Language ?? LetterPrompt.ForAd(ad.Text);
    using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    var writer = new OllamaLetterWriter(ai, settings.OllamaUrl, settings.LetterModel);
    try
    {
        var text = await writer.WriteWhyAsync(new LetterRequest(ad.Headline, ad.Employer, ad.Text, me, language), ct);
        using var store = Open();
        store.SaveWhy(id, text, DateTime.Now);
        return Results.Ok(new { text, language });
    }
    catch (LetterException e)
    {
        return Results.Json(new { problem = e.Message }, statusCode: 503);
    }
});

// Answers the questions an application form asks, for any job, saved or not. Nothing is stored.
app.MapPost("/api/answers", async (AnswersRequest req, CancellationToken ct) =>
{
    var questions = (req.Questions ?? "").Trim();
    if (questions.Length == 0) return Results.BadRequest(new { problem = "Paste the questions first." });
    if (questions.Length > 8000) return Results.BadRequest(new { problem = "That's a lot of text. Paste only the questions." });
    var me = Profile.Load(JobHome.Dir);
    if (string.IsNullOrWhiteSpace(me.Facts))
        return Results.BadRequest(new { problem = "Fill in \"About me for cover letters\" under Your details first." });

    // For a saved job, the ad comes from the job itself, so it needn't be pasted.
    var adText = req.Ad;
    if (!string.IsNullOrWhiteSpace(req.AdId))
    {
        SavedAd? saved;
        using (var store = Open()) saved = store.Find(req.AdId);
        if (saved is null) return Results.NotFound(new { problem = "No saved ad has that id." });
        var head = saved.Employer is null ? saved.Headline : $"{saved.Headline} at {saved.Employer}";
        // Jobs added from an email have no ad to fetch; a taken-down ad still has its title.
        var (full, _) = saved.Id.StartsWith("mail-") ? (null, null) : await FullAd(saved.Id, ct);
        adText = $"{head}\n\n{full?.Text ?? ""}\n\n{req.Ad}".Trim();
    }

    var settings = LoadSettings();
    var language = req.Language ?? LetterPrompt.Detect(questions + "\n" + adText);
    using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    try
    {
        var answers = await new OllamaLetterWriter(ai, settings.OllamaUrl, settings.LetterModel).AnswerAsync(adText, questions, me, language, ct);
        if (answers.Count == 0) return Results.Json(new { problem = "The AI found no questions in that. Try pasting one question per line." }, statusCode: 503);
        return Results.Ok(new { language, answers = answers.Select(a => new { a.Question, a.Answer, words = FormAnswers.Words(a.Answer) }) });
    }
    catch (LetterException e)
    {
        return Results.Json(new { problem = e.Message }, statusCode: 503);
    }
});

// Saves the letter as a PDF in ~/.jobsearch/letters and shows it in Finder,
// for forms that want the cover letter as a file.
app.MapPost("/api/letter/{id}/file", (string id, LetterText body) =>
{
    using var store = Open();
    var ad = store.Find(id);
    if (ad is null) return Results.NotFound(new { problem = "No saved ad has that id." });
    var text = (body.Text ?? "").Trim();
    if (text.Length == 0) return Results.BadRequest(new { problem = "Write or paste a letter first." });
    store.SaveLetter(id, text, DateTime.Now);

    var me = Profile.Load(JobHome.Dir);
    var path = Path.Combine(LetterDir(id), LetterPdf.FileName(me, ad.Employer, LetterPrompt.Detect(text)));
    File.WriteAllBytes(path, LetterPdf.Make(text, me));
    if (OperatingSystem.IsMacOS() && !body.NoFinder)
        System.Diagnostics.Process.Start("open", ["-R", path])?.Dispose();
    return Results.Ok(new { file = Path.GetFileName(path) });
});

// Writes a new cover letter with the local AI. Takes up to a minute.
app.MapPost("/api/letter/{id}/write", async (string id, WriteRequest req, CancellationToken ct) =>
{
    var settings = LoadSettings();
    var me = Profile.Load(JobHome.Dir);
    if (string.IsNullOrWhiteSpace(me.Facts))
        return Results.BadRequest(new { problem = "Fill in \"About me for cover letters\" under Your details first." });

    var (ad, problem) = await FullAd(id, ct, req.Ad);
    if (ad is null) return problem!;

    var language = req.Language ?? LetterPrompt.ForAd(ad.Text);
    using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    var writer = new OllamaLetterWriter(ai, settings.OllamaUrl, settings.LetterModel);
    try
    {
        var text = await writer.WriteAsync(new LetterRequest(ad.Headline, ad.Employer, ad.Text, me, language), ct);
        using var store = Open();
        store.SaveLetter(id, text, DateTime.Now);
        return Results.Ok(new { text, language });
    }
    catch (LetterException e)
    {
        return Results.Json(new { problem = e.Message }, statusCode: 503);
    }
});

// Email: the answers to my applications.
// Every job email's Message-ID and whether it's done, so the inbox app can match its ticks to these.
app.MapGet("/api/mail/done-state", () =>
{
    using var mails = OpenMail();
    return mails.All().Select(m => new { m.MessageId, m.Done });
});

app.MapGet("/api/mail", () =>
{
    var settings = LoadSettings();
    var me = Profile.Load(JobHome.Dir);
    var account = MailWatcher.Account(settings, me);
    using var store = Open();
    using var mails = OpenMail();
    var jobs = store.Marked(Mark.Applied).Concat(store.Marked(Mark.Rejected)).Concat(store.Marked(Mark.Saved)).ToDictionary(a => a.Id);
    var problemFile = Path.Combine(JobHome.Dir, "mail-problem");
    return new
    {
        account,
        ready = Keychain.Has(account),
        addCommand = Keychain.AddCommand(account),
        lastCheck = mails.LastCheck,
        reading = reading.CurrentCount == 0,
        problem = File.Exists(problemFile) ? File.ReadAllText(problemFile) : null,
        jobs = jobs.Values.Select(a => new { a.Id, a.Headline, a.Employer, a.Mark }),
        mails = mails.All().Select(m => new
        {
            m.Id, m.FromName, m.FromAddress, replyTo = m.ReplyAddress, m.Subject, m.Received, m.Body,
            m.AdId, job = m.AdId is { } id && store.Find(id) is { } a ? (a.Employer is null ? a.Headline : $"{a.Headline} at {a.Employer}") : null,
            link = m.AdId is { } i ? store.Find(i)?.Link : null, m.Why, m.Sure, m.Kind, m.Summary, m.Draft, m.Done, m.Important,
            noReply = ReplyPrompt.NoReply(m.ReplyAddress),
        }).ToList(), // now, while the database is open
    };
});

app.MapPost("/api/mail/check", async (CancellationToken ct) =>
{
    if (!await reading.WaitAsync(0))
        return Results.Conflict(new { problem = "Already reading the mail." });
    try
    {
        var settings = LoadSettings();
        using var store = Open();
        using var mails = OpenMail();
        using var outreach = OpenOutreach();
        var r = await MailWatcher.CheckMyMailAsync(settings, Profile.Load(JobHome.Dir), store, mails, outreach, DateTime.Now, ct);
        var problemFile = Path.Combine(JobHome.Dir, "mail-problem");
        if (r.Ok) File.Delete(problemFile);
        return r.Ok
            ? Results.Ok(new { looked = r.Looked, kept = r.New.Count, important = r.New.Count(m => m.Important), jobs = r.Jobs })
            : Results.Json(new { problem = r.Problem }, statusCode: 502);
    }
    finally
    {
        reading.Release();
    }
});

// Changes one email: done or not, what kind it is, which job it's about, my reply draft.
app.MapPost("/api/mail/{id:long}", (long id, MailUpdate u) =>
{
    using var mails = OpenMail();
    using var store = Open();
    var before = mails.Find(id);
    if (before is null) return Results.NotFound(new { problem = "No saved email has that id." });
    if (u.AdId is { Length: > 0 } newAd && store.Find(newAd) is null) return Results.NotFound(new { problem = "No saved ad has that id." });
    if (u.Done is { } done && done != before.Done)
    {
        mails.SetDone(id, done);
        TellInbox(before.MessageId, done);
    }
    if (u.Kind is { } kind) mails.SetKind(id, kind);
    if (u.Draft is { } draft) mails.SaveDraft(id, draft);
    if (u.AdId is { } adId) mails.Link(id, adId.Length == 0 ? null : adId, adId.Length == 0 ? null : "you linked it");

    // A rejection moves its job to Rejected, and back if that changes.
    var now = DateTime.Now;
    var after = mails.Find(id)!;
    bool rejectionMoved = before.Kind == MailKind.Rejection && (after.Kind != before.Kind || after.AdId != before.AdId);
    JobStatus.Sync(store, mails, before.AdId, now, undo: rejectionMoved);
    JobStatus.Sync(store, mails, after.AdId, now);
    return Results.Ok();
});

// The inbox app ticked this email off (or back), so do the same here. It doesn't tell the inbox back.
app.MapPost("/api/mail/by-message", (DoneByMessage d) =>
{
    if (string.IsNullOrEmpty(d.MessageId)) return Results.BadRequest(new { problem = "Which email?" });
    using var mails = OpenMail();
    return mails.SetDoneByMessageId(d.MessageId, d.Done) ? Results.NoContent() : Results.NotFound();
});

// Deletes an email from the tool. The real email in iCloud stays.
app.MapPost("/api/mail/{id:long}/delete", (long id) =>
{
    using var mails = OpenMail();
    var mail = mails.Find(id);
    if (mail is null || !mails.Delete(id)) return Results.NotFound(new { problem = "No saved email has that id." });
    using var store = Open();
    JobStatus.Sync(store, mails, mail.AdId, DateTime.Now, undo: mail.Kind == MailKind.Rejection);
    return Results.Ok();
});

// Writes a reply draft with the local AI. I read it and send it from Mail myself.
app.MapPost("/api/mail/{id:long}/reply", async (long id, CancellationToken ct) =>
{
    var settings = LoadSettings();
    var me = Profile.Load(JobHome.Dir);
    using var mails = OpenMail();
    var mail = mails.Find(id);
    if (mail is null) return Results.NotFound(new { problem = "No saved email has that id." });
    string? job = null;
    if (mail.AdId is { } adId)
    {
        using var store = Open();
        if (store.Find(adId) is { } ad) job = ad.Employer is null ? ad.Headline : $"{ad.Headline} at {ad.Employer}";
    }
    using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    try
    {
        var text = await ReplyPrompt.WriteAsync(ai, settings.OllamaUrl, settings.LetterModel, mail, job, me, ct);
        mails.SaveDraft(id, text);
        return Results.Ok(new { text });
    }
    catch (LetterException e)
    {
        return Results.Json(new { problem = e.Message }, statusCode: 503);
    }
});

// Ads that want the application by email: the address, and the email to send.
app.MapGet("/api/apply/{id}", async (string id, CancellationToken ct) =>
{
    // A company's own site always has a form. An address in its ad is for questions.
    if (JobSite.IsCompany(id)) return Results.Ok(new { email = (string?)null });
    var (ad, problem) = await FullAd(id, ct);
    if (ad is null) return problem!;
    var to = EmailApplication.FindEmail(ad);
    if (to is null) return Results.Ok(new { email = (string?)null });
    using var store = Open();
    var letter = store.Letter(id);
    var language = string.IsNullOrWhiteSpace(letter) ? LetterPrompt.ForAd(ad.Text) : LetterPrompt.Detect(letter);
    var d = EmailApplication.Draft(ad, Profile.Load(JobHome.Dir), language, to);
    return Results.Ok(new { email = to, reference = ad.ApplyReference, d.Subject, d.Body, d.Language });
});

// Makes the application email as a new message in Mail, with the CV and the
// cover letter as a PDF attached. I press send there.
app.MapPost("/api/apply/{id}/email", async (string id, EmailRequest req) =>
{
    if (!EmailApplication.IsAddress(req.To ?? "")) return Results.BadRequest(new { problem = "That doesn't look like an email address." });
    using var store = Open();
    var ad = store.Find(id);
    if (ad is null) return Results.NotFound(new { problem = "No saved ad has that id." });
    var me = Profile.Load(JobHome.Dir);

    var files = new List<string>();
    var cv = req.Language == Language.Swedish ? me.CvSwedish : me.CvEnglish;
    if (string.IsNullOrWhiteSpace(cv) || !File.Exists(cv))
        return Results.BadRequest(new { problem = $"Can't find your {(req.Language == Language.Swedish ? "Swedish" : "English")} CV. Check the path under Your details." });
    files.Add(cv);

    var letter = (req.Letter ?? "").Trim();
    if (letter.Length > 0)
    {
        store.SaveLetter(id, letter, DateTime.Now);
        var pdf = Path.Combine(LetterDir(id), LetterPdf.FileName(me, ad.Employer, LetterPrompt.Detect(letter)));
        File.WriteAllBytes(pdf, LetterPdf.Make(letter, me));
        files.Add(pdf);
    }

    var draft = new EmailDraft(req.To!.Trim(), req.Subject ?? "", req.Body ?? "", req.Language);
    if (!req.NoOpen && await EmailApplication.OpenInMailAsync(draft, files) is { } problem)
    {
        // Show the files in Finder, so the email can still be made by hand.
        if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", ["-R", files[^1]])?.Dispose();
        return Results.Json(new { problem }, statusCode: 503);
    }
    return Results.Ok(new { attached = files.Select(Path.GetFileName) });
});

// The whole ad, text included. Ads on Platsbanken and the companies' own sites are fetched again. For the
// rest it's the text I pasted, or what was kept when the ad was found.
async Task<(Ad? Ad, IResult? Problem)> FullAd(string id, CancellationToken ct, string? pasted = null)
{
    SavedAd? saved;
    string? text;
    SwedishPlaces places;
    using (var check = Open())
    {
        saved = check.Find(id);
        text = string.IsNullOrWhiteSpace(pasted) ? check.Text(id) : pasted.Trim();
        places = JobFinder.Places(LoadSettings(), check);
    }
    if (saved is null) return (null, Results.NotFound(new { problem = "No saved ad has that id." }));

    if (!string.IsNullOrWhiteSpace(text))
        return (new Ad { Id = id, Headline = saved.Headline, Employer = saved.Employer, Link = saved.Link, Text = text }, null);
    if (!JobSite.IsPlatsbanken(id) && !JobSite.IsCompany(id))
        return (null, Results.NotFound(new { problem = "I only have the title of this job. Open the ad, copy its text and paste it in the box above." }));
    using var http = JobFinder.MakeHttp();
    try
    {
        var ad = await JobFinder.ReadAsync(http, places, saved, ct);
        return ad is null ? (null, Results.NotFound(new { problem = "The ad has been taken down." })) : (ad, null);
    }
    catch (AdSourceException e)
    {
        return (null, Results.Json(new { problem = e.Message }, statusCode: 502));
    }
}

app.MapPeople();
app.MapAutopilot();

app.Run();

record MarkRequest(List<string> Ids, Mark Mark);
record CvRequest(Language Language);
record LetterText(string? Text, bool NoFinder = false);
/// <param name="Ad">The ad's text, pasted by me, for a job that only came with a title.</param>
record WriteRequest(Language? Language, string? Ad = null);
record AnswersRequest(string? Ad, string? Questions, Language? Language, string? AdId = null);
record EmailRequest(string? To, string? Subject, string? Body, string? Letter, Language Language, bool NoOpen = false);
record DoneByMessage(string? MessageId, bool Done);
record MailUpdate(bool? Done, MailKind? Kind, string? AdId, string? Draft);

// Lets the tests start the app.
public partial class Program;
