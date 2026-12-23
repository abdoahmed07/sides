using System.Diagnostics;
using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Mail;
using JobSearch.Core.People;
using JobSearch.Core.Storage;

namespace JobSearch.Web;

/// <summary>Sends the emails I've said yes to, one at a time, for as long as the website runs.</summary>
public sealed class SendLoop(IConfiguration config, ILogger<SendLoop> log) : BackgroundService
{
    readonly Refusals _refusals = new();
    DateTime _waitUntil;

    /// <summary>Why nothing goes out right now, in plain words, or null.</summary>
    public string? Problem { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var every = TimeSpan.FromSeconds(config.GetValue("SendEvery", 15)); // 0 in the tests: never
        if (every <= TimeSpan.Zero) return;
        using (var outreach = OutreachStore.OpenFile(JobHome.DatabasePath)) outreach.CloseUnfinished();
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, stopping);
                await StepAsync(DateTime.Now, stopping);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                // Tell me the first time. The emails keep their place in the queue.
                if (Problem is null) Notice.Show("Your emails to people are waiting", e.Message);
                bool known = e is MailException or AdSourceException or InvalidDataException;
                Problem = known ? e.Message : "Something went wrong while sending.";
                _waitUntil = _refusals.TooMany ? DateTime.Today.AddDays(1) : DateTime.Now.AddMinutes(10);
                log.LogError(known ? null : e, "Sending stopped: {Problem}", Problem);
            }
        }
    }

    async Task StepAsync(DateTime now, CancellationToken ct)
    {
        using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
        if (now < _waitUntil || outreach.NextDue(now) is null) return;
        using var ads = AdStore.OpenFile(JobHome.DatabasePath);
        using var http = JobFinder.MakeHttp();
        var settings = Settings.Load(JobHome.SettingsPath);
        var me = Profile.Load(JobHome.Dir);
        var places = JobFinder.Places(settings, ads);
        var sent = await OutreachRun.SendNextAsync(ads, outreach, OutreachFacts.Load(JobHome.Dir), me, MailWatcher.Account(settings, me),
            MailSender.For(settings, me), (job, c) => JobFinder.ReadAsync(http, places, job, c), now, ct);
        if (sent is not null) _refusals.Add(outreach.Find(sent));
        if (_refusals.TooMany) throw new MailException("iCloud refused several emails in a row, so the rest wait until tomorrow. They're under Not sent.");
        Problem = null;

        // The Mac shouldn't fall asleep between two emails. This one ends by itself after five minutes.
        if (OperatingSystem.IsMacOS() && outreach.NextDue(now.AddMinutes(5)) is not null)
            Process.Start("/usr/bin/caffeinate", ["-i", "-t", "300"]);
    }
}

public static class PeopleApi
{
    record Ids(List<string>? Items);
    record NewStatus(List<string>? Items, OutreachStatus Status);
    record NewText(string? Subject, string? Body);
    record Switch(bool On);

    static AdStore Ads() => AdStore.OpenFile(JobHome.DatabasePath);
    static OutreachStore Outreach() => OutreachStore.OpenFile(JobHome.DatabasePath);
    static IResult Problem(string text, int status = 400) => Results.Json(new { problem = text }, statusCode: status);

    /// <summary>The emails to people behind the jobs.</summary>
    public static void MapPeople(this WebApplication app)
    {
        app.MapGet("/api/people", (SendLoop loop) =>
        {
            var settings = Settings.Load(JobHome.SettingsPath);
            var account = MailWatcher.Account(settings, Profile.Load(JobHome.Dir));
            using var ads = Ads();
            using var outreach = Outreach();
            using var mails = MailStore.OpenFile(JobHome.DatabasePath);
            var newest = mails.NewestByAd();
            var all = outreach.All();
            var now = DateTime.Now;
            var plan = OutreachRun.Plan(ads, outreach, all.Where(o => o.Status == OutreachStatus.Ready).Select(o => o.AdId).ToHashSet(), now);
            return new
            {
                account,
                connected = settings.SendToFolder.Length > 0 || Keychain.Has(account),
                auto = outreach.Auto,
                loop.Problem,
                emails = all.Select(o =>
                {
                    var job = ads.Find(o.AdId);
                    return new
                    {
                        id = o.AdId, o.Kind, o.Status, o.Subject, o.Body, o.Cv, o.Problem,
                        at = o.SentAt ?? o.SendAt ?? (plan.TryGetValue(o.AdId, out var t) ? t : null),
                        hurry = job is not null && SendPlan.CantWait(job.Deadline, now),
                        answer = o.SentAt is { } sent && newest.TryGetValue(o.AdId, out var m) && m.Received > sent ? new { m.Id, m.Kind, m.Summary, m.Received, m.Done } : null,
                        job?.Headline, job?.Employer, job?.Municipality, job?.Link,
                    };
                }).ToList(), // now, while the database is open
            };
        });

        // Who it goes to, read from the ad right now. The name and address are only shown, never saved.
        app.MapGet("/api/people/to/{id}", async (string id, CancellationToken ct) =>
        {
            using var outreach = Outreach();
            if (outreach.Find(id) is not { } o) return Problem("There's no email for that job.", 404);
            try
            {
                if (await PersonAsync(o, ct) is not { } to)
                    return Problem($"{(JobSite.IsOpenApplication(id) ? "Their page" : "The ad")} is gone or doesn't give this address any more, so this one can't be sent.", 404);
                return Results.Ok(new { to.Email, greeting = MailSender.Greeting(o.Language, to.FirstName), signOff = MailSender.SignOff(o.Language, Profile.Load(JobHome.Dir)) });
            }
            catch (AdSourceException e) { return Problem(e.Message, 502); }
        });

        app.MapPost("/api/people/send", async (Ids ids, CancellationToken ct) =>
        {
            var settings = Settings.Load(JobHome.SettingsPath);
            // Sign in now, so a wrong password shows here and not when the first email should go.
            try { await MailSender.For(settings, Profile.Load(JobHome.Dir)).CheckAsync(ct); }
            catch (MailException e) { return Problem(e.Message, 502); }
            using var ads = Ads();
            using var outreach = Outreach();
            var ready = outreach.All().Where(o => o.Status == OutreachStatus.Ready).Select(o => o.AdId).Intersect(ids.Items ?? []).ToHashSet();
            return Results.Ok(new { queued = OutreachRun.Queue(ads, outreach, ready, DateTime.Now) });
        });

        // Skip some, get them back, or take them off the queue.
        app.MapPost("/api/people/set", (NewStatus s) =>
        {
            if (s.Status is not (OutreachStatus.Ready or OutreachStatus.Skipped)) return Problem("That happens by itself.");
            using var outreach = Outreach();
            return Results.Ok(new { done = (s.Items ?? []).Count(id => outreach.Set(id, s.Status)) });
        });

        app.MapPost("/api/people/text/{id}", (string id, NewText t) =>
        {
            if (string.IsNullOrWhiteSpace(t.Subject) || string.IsNullOrWhiteSpace(t.Body)) return Problem("It needs a subject and a text.");
            using var outreach = Outreach();
            return outreach.Find(id) is { } o && outreach.SetText(id, o.Kind, t.Subject.Trim(), t.Body.Trim()) ? Results.Ok() : Problem("This one has gone already.", 409);
        });

        // The one most people get, just as it would look, but to my own address.
        app.MapPost("/api/people/test", async (CancellationToken ct) =>
        {
            var settings = Settings.Load(JobHome.SettingsPath);
            var me = Profile.Load(JobHome.Dir);
            using var outreach = Outreach();
            if (outreach.All().Where(o => o.Status is OutreachStatus.Ready or OutreachStatus.Queued).GroupBy(o => o.Subject).MaxBy(g => g.Count())?.First() is not { } o) return Problem("There's no email to try with.");
            var account = MailWatcher.Account(settings, me);
            try
            {
                var to = await PersonAsync(o, ct);
                var message = MailSender.Compose(o with { Subject = "Test: " + o.Subject }, account, to?.FirstName, me, account);
                var problem = await MailSender.For(settings, me).SendAsync(message, CancellationToken.None);
                return problem is null ? Results.Ok(new { to = account }) : Problem(problem, 502);
            }
            catch (Exception e) when (e is MailException or AdSourceException) { return Problem(e.Message, 502); }
        });

        app.MapPost("/api/people/auto", (Switch s) =>
        {
            using var outreach = Outreach();
            outreach.Auto = s.On;
            return Results.Ok();
        });
    }

    static async Task<Person?> PersonAsync(Outreach o, CancellationToken ct)
    {
        SwedishPlaces places;
        SavedAd? job;
        using (var ads = Ads()) (places, job) = (JobFinder.Places(Settings.Load(JobHome.SettingsPath), ads), ads.Find(o.AdId));
        using var http = JobFinder.MakeHttp();
        return job is not null && await JobFinder.ReadAsync(http, places, job, ct) is { } ad ? AdPeople.Known(ad, o.Person) : null;
    }
}
