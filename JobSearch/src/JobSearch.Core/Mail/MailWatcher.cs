using JobSearch.Core.Letters;
using JobSearch.Core.People;
using JobSearch.Core.Storage;

namespace JobSearch.Core.Mail;

/// <param name="Jobs">New jobs that fit, from alert emails like LinkedIn's.</param>
public sealed record MailCheck(bool Ok, int Looked, List<StoredMail> New, string? Problem, int Jobs = 0);

/// <summary>Reads new mail, keeps the emails about jobs, links each one to its job and sorts it.</summary>
public static class MailWatcher
{
    /// <summary>The address whose mail is read: MailUser in settings, or my email.</summary>
    public static string Account(Settings settings, Profile me) =>
        string.IsNullOrWhiteSpace(settings.MailUser) ? me.Email : settings.MailUser;

    /// <summary>My real mailbox, with the password from the Keychain.</summary>
    public static ImapMailSource Connect(Settings settings, Profile me)
    {
        var account = Account(settings, me);
        if (string.IsNullOrWhiteSpace(account))
            throw new MailException("Fill in your email under Your details first.");
        return new ImapMailSource(settings.MailHost, settings.MailPort, account, Keychain.Password(account), settings.MailFolders);
    }

    /// <summary>Reads my real mail, sorted by the local AI.</summary>
    public static async Task<MailCheck> CheckMyMailAsync(Settings settings, Profile me, AdStore ads, MailStore mails, OutreachStore outreach, DateTime now, CancellationToken ct = default)
    {
        ImapMailSource source;
        try { source = Connect(settings, me); }
        catch (MailException e) { return new MailCheck(false, 0, [], e.Message); }
        await using (source)
        {
            using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            var sorter = new OllamaMailSorter(ai, settings.OllamaUrl, settings.LetterModel);
            return await CheckAsync(settings, Account(settings, me), ads, mails, source, sorter, now, ct,
                prompt => Ollama.GenerateAsync(ai, settings.OllamaUrl, settings.LetterModel, prompt, json: true, temperature: 0, ct: ct), outreach);
        }
    }

    /// <param name="ask">Asks the local AI and gives its answer, for job alerts with a layout I don't know.</param>
    /// <param name="outreach">The emails I've sent from the People page, to know their answers.</param>
    public static async Task<MailCheck> CheckAsync(
        Settings settings, string me, AdStore ads, MailStore mails, IMailSource source, IMailSorter sorter,
        DateTime now, CancellationToken ct = default, Func<string, Task<string>>? ask = null, OutreachStore? outreach = null)
    {
        ask ??= _ => throw new LetterException("There's no AI to ask.");
        // Two days back from the last check, so mail that arrived while it ran isn't missed.
        var since = mails.LastCheck?.AddDays(-2) ?? now.AddDays(-settings.MailDaysBack);
        var jobs = ads.Marked(Mark.Applied).Concat(ads.Marked(Mark.Rejected)).Concat(ads.Marked(Mark.Saved)).ToList();
        var added = new List<StoredMail>();
        int looked = 0, fits = 0;
        try
        {
            // Replies that came before jobs were made from emails get their job once.
            if (!mails.Flag("outside_jobs"))
            {
                foreach (var m in mails.All().Where(m => m.AdId is null && IsReply(m.Kind)).OrderBy(m => m.Received))
                {
                    var h = new MailHeader(m.Folder, 0, m.MessageId, m.FromName, m.FromAddress, m.ReplyTo, m.Subject, m.Received, false);
                    var sort = await sorter.SortAsync(h, m.Body, null, ct) with { Kind = m.Kind };
                    if (!NeedsJob(sort)) continue;
                    var match = MailMatcher.Match(h, m.Body, jobs);
                    if (match is not null) { mails.Link(m.Id, match.Ad.Id, match.Why); JobStatus.Sync(ads, mails, match.Ad.Id, now); continue; }
                    var ad = OutsideJob(ads, h, sort, jobs, now);
                    mails.Link(m.Id, ad.Id, WhyOutside);
                    JobStatus.Sync(ads, mails, ad.Id, now);
                }
                mails.SetFlag("outside_jobs");
            }

            foreach (var h in (await source.ListAsync(since, ct)).OrderBy(h => h.Received))
            {
                if (mails.Known(h.MessageId) || h.FromAddress.Equals(me, StringComparison.OrdinalIgnoreCase)) continue;
                if (JobAlerts.Site(h) is { } site)
                {
                    var alert = await JobAlerts.ReadAsync(site, h.Subject, await source.WithLinksAsync(h, ct), JobFinder.Places(settings, ads), ask);
                    if (alert is null) continue; // the AI is off, so try this one again at the next check
                    fits += JobFinder.Save(settings, ads, alert, now).Count(a => a.Points >= settings.MinPoints);
                    mails.Skip(h.MessageId);
                    continue;
                }
                if (outreach is not null && FromMailServer(h) && outreach.CameBack(await source.BodyAsync(h, ct)) is { } back)
                {
                    if (back.IsApplication) ads.SetMark(back.AdId, Mark.Saved, now); // they never got my application
                    mails.Skip(h.MessageId);
                    continue;
                }
                var mine = outreach?.AnsweredBy(h);
                if (mine is not null && h.IsAuto) { mails.Skip(h.MessageId); continue; } // out of office
                // If I only asked a company about other jobs, its answer isn't about this one, so it mustn't move it.
                var answers = mine is null || ads.Find(mine.AdId) is not { } about ? null
                    : new MailMatch(about, "it answers the email you sent", Sure: mine.Kind != OutreachKind.Other);
                var match = answers ?? MailMatcher.Match(h, null, jobs);
                if (!MailMatcher.Worth(h, match)) continue;

                looked++;
                var body = await source.BodyAsync(h, ct);
                // With the body it can see which role the email is about, so match again.
                match = answers ?? MailMatcher.Match(h, body, jobs);
                var job = match is null ? null : match.Ad.Employer is null ? match.Ad.Headline : $"{match.Ad.Headline} at {match.Ad.Employer}";
                var sort = mine is null ? await sorter.SortAsync(h, body, job, ct) : await sorter.SortAnswerAsync(h, body, mine, ct);

                if (sort.Kind == MailKind.NotJob && answers is not null) sort = sort with { Kind = MailKind.Other };
                if (sort.Kind == MailKind.NotJob) { mails.Skip(h.MessageId); continue; }

                // A reply about a job that isn't in the list, like one I applied to on another site: add it.
                if (match is null && NeedsJob(sort))
                    match = new MailMatch(OutsideJob(ads, h, sort, jobs, now), WhyOutside);

                var id = mails.Add(h, body, match, sort, now);
                added.Add(mails.Find(id)!);

                // They answered, so I applied, even if I forgot to say so. Not when I had only asked and they say "please apply", "talk to Anna" or "thanks".
                if (match is { Sure: true, Ad.Mark: Mark.Saved or Mark.None }
                    && sort.Kind is not (MailKind.Other or MailKind.Apply or MailKind.Question or MailKind.Contact) && !(mine is not null && sort.Kind == MailKind.Received))
                    ads.SetMark(match.Ad.Id, Mark.Applied, now);
                JobStatus.Sync(ads, mails, match?.Ad.Id, now);
            }
            mails.LastCheck = now;
            return new MailCheck(true, looked, added, null, fits);
        }
        catch (MailException e)
        {
            return new MailCheck(false, looked, added, e.Message, fits);
        }
    }

    static bool FromMailServer(MailHeader h) =>
        new[] { "mailer-daemon@", "postmaster@", "microsoftexchange" }.Any(s => h.FromAddress.StartsWith(s, StringComparison.OrdinalIgnoreCase));

    const string WhyOutside = "it's a reply about a job that wasn't in the list, so it was added from the email";

    /// <summary>A reply about a job: they got my application, want to meet, test me, offer or say no.</summary>
    static bool IsReply(MailKind k) => k is MailKind.Received or MailKind.Interview or MailKind.Test or MailKind.Offer or MailKind.Rejection;

    /// <summary>
    /// A reply worth its own job. "We got your application" only when it names the role: those come from
    /// recruiting sites for other reasons too, like asking to keep my details.
    /// </summary>
    public static bool NeedsJob(MailSort sort) => IsReply(sort.Kind) && (sort.Kind != MailKind.Received || sort.Role is not null);

    /// <summary>
    /// Adds a job for an email about an application made outside this tool, marked Applied, with the role and
    /// company the email names. It joins <paramref name="jobs"/> so later emails about it find it.
    /// </summary>
    public static SavedAd OutsideJob(AdStore ads, MailHeader h, MailSort sort, List<SavedAd> jobs, DateTime now)
    {
        var company = sort.Company ?? h.FromName ?? h.FromAddress;
        var ad = new Ad
        {
            Id = "mail-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(h.MessageId)))[..12].ToLowerInvariant(),
            Headline = sort.Role ?? h.Subject,
            Employer = company,
            Link = "",
        };
        ads.AddNew([new Scoring.ScoredAd(ad, 0, [])], now);
        ads.SetMark(ad.Id, Mark.Applied, now);
        var saved = ads.Find(ad.Id)!;
        jobs.Add(saved);
        return saved;
    }
}
