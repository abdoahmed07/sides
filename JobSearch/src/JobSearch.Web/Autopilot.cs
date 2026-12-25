using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using JobSearch.Core;
using JobSearch.Core.Applying;
using JobSearch.Core.Fetching;
using JobSearch.Core.People;
using JobSearch.Core.Storage;

namespace JobSearch.Web;

/// <summary>
/// Applies through the companies' forms once a day, after I've pressed Start. Between the runs it only reads what new
/// forms ask, so I can answer before it's time.
/// </summary>
public sealed class ApplyLoop(IConfiguration config, ILogger<ApplyLoop> log) : BackgroundService
{
    const int FormsAtOnce = 15;
    readonly TimeSpan _gap = TimeSpan.FromSeconds(config.GetValue("ApplyGap", ApplyRun.Gap.TotalSeconds));
    readonly SemaphoreSlim _one = new(1);
    readonly HashSet<string> _downToday = [];
    DateTime _waitUntil, _day;

    /// <summary>What it's doing right now, or null.</summary>
    public string? Doing { get; private set; }

    /// <summary>Why it can't do anything right now. It tries again by itself.</summary>
    public string? Problem { get; private set; }

    public static string Picture(string adId, string which) =>
        Path.Combine(Directory.CreateDirectory(Path.Combine(JobHome.Dir, "applications")).FullName, $"{Regex.Replace(adId, "[^A-Za-z0-9_-]", "_")}-{which}.jpg");

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var every = TimeSpan.FromSeconds(config.GetValue("ApplyEvery", 20)); // 0 in the tests: never
        if (every <= TimeSpan.Zero) return;
        using (var apply = ApplyStore.OpenFile(JobHome.DatabasePath)) apply.CloseUnfinished();
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, stopping);
                if (DateTime.Now < _waitUntil || !await _one.WaitAsync(0, stopping)) continue;
                try { await StepAsync(DateTime.Now, stopping); }
                finally { Doing = null; _one.Release(); }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                bool known = e is BrowserException or AdSourceException or InvalidDataException;
                Problem = known ? e.Message : "Something went wrong while applying.";
                _waitUntil = DateTime.Now.AddMinutes(10);
                log.LogError(known ? null : e, "Applying waits: {Problem}", Problem);
            }
        }
    }

    static async Task<Browser> OpenAsync(Settings settings, CancellationToken ct) => await Browser.StartAsync(
        Browser.Find(settings.BrowserPath) ?? throw new BrowserException("There's no browser to fill in forms with. Install Google Chrome, or set \"browserPath\" in settings.json."), ct);

    async Task StepAsync(DateTime now, CancellationToken ct)
    {
        using var ads = AdStore.OpenFile(JobHome.DatabasePath);
        using var apply = ApplyStore.OpenFile(JobHome.DatabasePath);
        using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
        var settings = Settings.Load(JobHome.SettingsPath);
        if (_day != now.Date) { _day = now.Date; _downToday.Clear(); }

        var unread = ApplyRun.Unread(ads, apply, outreach, settings, now).Where(j => !_downToday.Contains(j.Job.Id)).Take(FormsAtOnce).ToList();
        if (unread.Count > 0) { await LookAsync(unread, apply, settings, now, ct); return; }

        if (!apply.On || apply.Problem is not null || now.TimeOfDay < apply.Time || apply.DoneOn?.Date == now.Date) return;
        var tried = apply.All().Where(a => a.Sent is not null).OrderByDescending(a => a.At).ToList();
        if (tried.FirstOrDefault()?.At is { } last && now - last < _gap) return;

        var me = Profile.Load(JobHome.Dir);
        var facts = OutreachFacts.Load(JobHome.Dir) ?? throw new InvalidDataException($"Write your sentences in {Path.Combine(JobHome.Dir, "outreach.json")} first.");
        if (ApplyRun.Next(ApplyRun.Waiting(ads, apply, settings, me, now), ads, apply, now).FirstOrDefault() is not { } next)
        {
            apply.DoneOn = now;
            if (ApplyRun.SentToday(apply, now) is > 0 and var n) Notice.Show($"Applied for {n} {(n == 1 ? "job" : "jobs")} today", "See what was sent under Autopilot in Jobs.");
            return;
        }

        Doing = $"Applying for {next.Job.Headline} at {next.Job.Employer}";
        // The Mac shouldn't fall asleep between two of them. This one ends by itself.
        if (OperatingSystem.IsMacOS()) Process.Start("/usr/bin/caffeinate", ["-i", "-t", "400"]);
        await using var browser = await OpenAsync(settings, ct);
        using var http = JobFinder.MakeHttp();
        var places = JobFinder.Places(settings, ads);
        var r = await ApplyRun.SendAsync(browser, next, ads, apply, facts, me, (job, c) => JobFinder.ReadAsync(http, places, job, c), now, ct: ct);
        if (r.Form is not null) await File.WriteAllBytesAsync(Picture(next.Job.Id, "form"), r.Form, CancellationToken.None);
        if (r.After is not null) await File.WriteAllBytesAsync(Picture(next.Job.Id, "after"), r.After, CancellationToken.None);
        Problem = null;

        // Something I should see before more go the same way.
        var stop = r.Status == ApplyStatus.Unsure ? $"I sent the one to {next.Job.Employer}, but didn't see a thank-you page."
            : r.Status == ApplyStatus.Failed && tried.FirstOrDefault()?.Status == ApplyStatus.Failed ? "Two forms in a row said no." : null;
        if (stop is null) return;
        apply.Problem = stop + " The rest wait until you've had a look.";
        Notice.Show("Autopilot has stopped", apply.Problem);
    }

    async Task LookAsync(List<(SavedAd Job, string Url)> unread, ApplyStore apply, Settings settings, DateTime now, CancellationToken ct)
    {
        await using var browser = await OpenAsync(settings, ct);
        int down = 0;
        foreach (var (job, url) in unread)
        {
            Doing = $"Reading the form for {job.Headline} at {job.Employer}";
            try
            {
                await ApplyRun.LookAsync(browser, apply, job, url, now, ct);
                down = 0;
                Problem = null;
            }
            catch (BrowserException)
            {
                // One website that's down shouldn't stop the others, but three in a row means that I'm offline.
                if (++down == 3) throw;
                _downToday.Add(job.Id);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    /// <summary>Fills in the next form without the CV and without sending it, and takes a picture. Null if there's none ready.</summary>
    public async Task<(SavedAd Job, string? Problem)?> ShowAsync(CancellationToken ct)
    {
        if (!await _one.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new BrowserException("It's busy with another form. Try again in a minute.");
        try
        {
            using var ads = AdStore.OpenFile(JobHome.DatabasePath);
            using var apply = ApplyStore.OpenFile(JobHome.DatabasePath);
            var settings = Settings.Load(JobHome.SettingsPath);
            var me = Profile.Load(JobHome.Dir);
            var facts = OutreachFacts.Load(JobHome.Dir) ?? throw new InvalidDataException($"Write your sentences in {Path.Combine(JobHome.Dir, "outreach.json")} first.");
            if (ApplyRun.Next(ApplyRun.Waiting(ads, apply, settings, me, DateTime.Now), ads, apply, DateTime.Now).FirstOrDefault() is not { } next) return null;
            await using var browser = await OpenAsync(settings, ct);
            using var http = JobFinder.MakeHttp();
            var places = JobFinder.Places(settings, ads);
            var r = await ApplyRun.SendAsync(browser, next, ads, apply, facts, me, (job, c) => JobFinder.ReadAsync(http, places, job, c), DateTime.Now, onlyShow: true, ct);
            if (r.Form is not null) await File.WriteAllBytesAsync(Picture("example", "form"), r.Form, ct);
            return (next.Job, r.Form is null ? r.Problem : null);
        }
        finally { _one.Release(); }
    }
}

public static class AutopilotApi
{
    record NewTime(string? Time);
    record NewAnswer(string? Key, string? Question, string? Answer);
    record NewStatus(string? Id, ApplyStatus Status);

    static IResult Problem(string text, int status = 400) => Results.Json(new { problem = text }, statusCode: status);
    static AdStore Ads() => AdStore.OpenFile(JobHome.DatabasePath);
    static ApplyStore Store() => ApplyStore.OpenFile(JobHome.DatabasePath);

    /// <summary>One thing to ask me, and how many jobs it holds up. "Last" are the jobs that go as soon as I answer it.</summary>
    public sealed record Ask(string Key, string Title, string Text, AskKind Kind, bool Long, List<string> Options, int Jobs, int Last, string AdId, string Headline, string? Employer, string Link);

    public static List<Ask> Asks(List<Candidate> waiting, IReadOnlyDictionary<string, string> answers) =>
        waiting.Where(c => c.Missing.Count > 0).SelectMany(c => c.Missing.SelectMany(q =>
        {
            var topics = Topic.Of(q, c.Job.Employer, c.Application.Url).Where(t => !answers.ContainsKey(t.Key)).ToList();
            return topics.Count > 0 ? topics.Select(t => (c, Key: t.Key, Q: new Question("", t.Question, "", t.Kind, true, false, false, []))) : [(c, Key: q.Key(c.Job.Id), Q: q)];
        })).GroupBy(x => x.Key).Select(g =>
        {
            var (c, key, q) = g.First();
            return new Ask(key, q.Title, q.Text, q.IsYesNo ? AskKind.YesNo : q.Kind, q.Long, q.IsYesNo ? [] : q.Options,
                g.Select(x => x.c.Job.Id).Distinct().Count(), g.Count(x => x.c.Missing.Count == 1), c.Job.Id, c.Job.Headline, c.Job.Employer, c.Job.Link);
        }).OrderByDescending(a => a.Last).ToList();

    /// <summary>How many went wrong and wait for me to look at them.</summary>
    public static int ToCheck()
    {
        using var apply = Store();
        return apply.All().Count(a => a.Status is ApplyStatus.Unsure or ApplyStatus.Failed);
    }

    /// <summary>The emails go on their own days, so the page says when the next one does.</summary>
    static object Emails(OutreachStore outreach, DateTime now)
    {
        var all = outreach.All();
        var queued = all.Where(o => o.Status == OutreachStatus.Queued).ToList();
        return new { queued = queued.Count, next = queued.Min(o => o.SendAt), sentToday = all.Count(o => o.SentAt?.Date == now.Date), outreach.Auto };
    }

    /// <summary>The few numbers the home page and Jarvis show.</summary>
    public static object Summary(DateTime now)
    {
        using var ads = Ads();
        using var apply = Store();
        using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
        var waiting = ApplyRun.Waiting(ads, apply, Settings.Load(JobHome.SettingsPath), Profile.Load(JobHome.Dir), now);
        return new
        {
            emails = Emails(outreach, now),
            applied = ads.Marked(Mark.Applied).Where(j => j.MarkedAt > now.AddDays(-14)).OrderByDescending(j => j.MarkedAt).Select(j => new { j.Headline, j.Employer, at = j.MarkedAt }).ToList(),
            apply.On, apply.Started, time = apply.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture), stopped = apply.Problem, doneToday = apply.DoneOn?.Date == now.Date,
            ready = waiting.Count(c => c.Missing.Count == 0), held = waiting.Count(c => c.Missing.Count > 0), sentToday = ApplyRun.SentToday(apply, now),
        };
    }

    public static void MapAutopilot(this WebApplication app)
    {
        app.MapGet("/api/autopilot/short", () => Summary(DateTime.Now));

        app.MapGet("/api/autopilot", (ApplyLoop loop) =>
        {
            var now = DateTime.Now;
            var settings = Settings.Load(JobHome.SettingsPath);
            var me = Profile.Load(JobHome.Dir);
            using var ads = Ads();
            using var apply = Store();
            using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
            var all = apply.All();
            var answers = apply.Answers();
            var waiting = ApplyRun.Waiting(ads, apply, settings, me, now);
            object? Row(FormApplication a) => ads.Find(a.AdId) is not { } j ? null : new
            {
                id = a.AdId, a.Status, a.At, a.Problem, a.Sent, j.Headline, j.Employer, j.Municipality, j.Link, j.Deadline, form = a.Url, canGo = a.Form?.CanGo == true,
                pictures = new[] { "form", "after" }.Where(w => File.Exists(ApplyLoop.Picture(a.AdId, w))),
            };
            object?[] With(params ApplyStatus[] s) => all.Where(a => s.Contains(a.Status)).Select(Row).Where(r => r is not null).ToArray();
            var open = ApplyRun.Jobs(ads, settings, now).Select(j => j.Id).ToHashSet();
            return new
            {
                apply.On, time = apply.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture), stopped = apply.Problem, loop.Problem, loop.Doing,
                doneToday = apply.DoneOn?.Date == now.Date, late = now.TimeOfDay >= apply.Time, perDay = ApplyRun.PerDay, gap = ApplyRun.Gap.TotalMinutes,
                emails = Emails(outreach, now), browser = Browser.Find(settings.BrowserPath) is not null, unread = ApplyRun.Unread(ads, apply, outreach, settings, now).Count,
                sentToday = ApplyRun.SentToday(apply, now), today = ApplyRun.Next(waiting, ads, apply, now).Count,
                ready = waiting.Where(c => c.Missing.Count == 0).Select(c => Row(c.Application)).ToArray(),
                held = waiting.Count(c => c.Missing.Count > 0), questions = Asks(waiting, answers),
                yours = all.Where(a => a.Status == ApplyStatus.Yours && open.Contains(a.AdId)).Select(Row).ToArray(),
                sent = With(ApplyStatus.Sent, ApplyStatus.Sending), look = With(ApplyStatus.Unsure, ApplyStatus.Failed), skipped = With(ApplyStatus.Skipped),
                standard = Topic.All.Select(t => new { t.Key, t.Question, t.Kind, answer = answers.GetValueOrDefault(t.Key) }),
            };
        });

        // The only thing that lets it send. I press it.
        app.MapPost("/api/autopilot/start", (NewTime t) =>
        {
            using var apply = Store();
            if (SetTime(apply, t.Time) is { } bad) return bad;
            apply.Problem = null;
            apply.On = true;
            return Results.Ok();
        });
        app.MapPost("/api/autopilot/stop", () => { using var apply = Store(); if (apply.On) apply.On = false; return Results.Ok(); });
        app.MapPost("/api/autopilot/time", (NewTime t) => { using var apply = Store(); return SetTime(apply, t.Time) ?? Results.Ok(); });

        app.MapPost("/api/autopilot/answer", (NewAnswer a) =>
        {
            if (string.IsNullOrWhiteSpace(a.Key) || string.IsNullOrWhiteSpace(a.Question)) return Problem("Which question is it?");
            if (a.Key.StartsWith("topic:") && a.Answer is { Length: > 0 } said)
            {
                if (Topic.All.FirstOrDefault(t => t.Key == a.Key)?.Kind == AskKind.Date) { if (!DateOnly.TryParseExact(said, "yyyy-MM-dd", out _)) return Problem("That one is a day."); }
                else if (said is not ("yes" or "no")) return Problem("That one is yes or no.");
            }
            using var apply = Store();
            apply.Answer(a.Key, a.Question, a.Answer ?? "", DateTime.Now);
            return Results.Ok();
        });

        // Skip one, get it back, or say what became of one it wasn't sure about.
        app.MapPost("/api/autopilot/set", (NewStatus s) =>
        {
            if (s.Status is not (ApplyStatus.Waiting or ApplyStatus.Skipped or ApplyStatus.Sent)) return Problem("That happens by itself.");
            using var apply = Store();
            if (apply.Find(s.Id ?? "") is not { } a) return Problem("There's no form for that job.", 404);
            if (s.Status == ApplyStatus.Sent && a.Sent is null) return Problem("That one hasn't been sent.", 409);
            // A job that seemed too much for me may go when I say so. One the form keeps from programs can't.
            if (s.Status == ApplyStatus.Waiting && a.Form?.CanGo != true) return Problem("That form is only for you to send.", 409);
            if (!apply.Set(a.AdId, s.Status, s.Status == ApplyStatus.Waiting && a.Status == ApplyStatus.Yours ? ApplyRun.SaidYes : null)) return Problem("This one has gone already.", 409);
            if (s.Status == ApplyStatus.Sent) { using var ads = Ads(); ads.SetMark(a.AdId, Mark.Applied, a.At ?? DateTime.Now); }
            return Results.Ok();
        });

        app.MapPost("/api/autopilot/show", async (ApplyLoop loop, CancellationToken ct) =>
        {
            try
            {
                return await loop.ShowAsync(ct) is not { } r ? Problem("There's no job ready yet. Answer a question first.", 404)
                    : r.Problem is null ? Results.Ok(new { r.Job.Headline, r.Job.Employer }) : Problem($"{r.Job.Employer}: {r.Problem}", 409);
            }
            catch (Exception e) when (e is BrowserException or AdSourceException) { return Problem(e.Message, 502); }
        });

        app.MapGet("/api/autopilot/picture/{id}/{which}", (string id, string which) =>
            which is "form" or "after" && File.Exists(ApplyLoop.Picture(id, which)) ? Results.File(ApplyLoop.Picture(id, which), "image/jpeg") : Results.NotFound());
    }

    static IResult? SetTime(ApplyStore apply, string? time)
    {
        if (string.IsNullOrEmpty(time)) return null;
        if (!TimeSpan.TryParseExact(time, @"hh\:mm", CultureInfo.InvariantCulture, out var t) || t.TotalHours >= 24) return Problem("Write the time like 08:30.");
        apply.Time = t;
        return null;
    }
}
