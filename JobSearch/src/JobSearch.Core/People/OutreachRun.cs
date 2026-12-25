using System.Text.RegularExpressions;
using JobSearch.Core.Fetching;
using JobSearch.Core.Mail;
using JobSearch.Core.Storage;

namespace JobSearch.Core.People;

/// <summary>Writes emails to the people behind new jobs, and sends the ones I've said yes to.</summary>
public static class OutreachRun
{
    /// <summary>I ask how it's going this long after I applied.</summary>
    static readonly TimeSpan FollowUpAfter = TimeSpan.FromDays(7);

    // They have to advertise every job, so asking them about others gives nothing.
    static readonly Regex Public = new(
        @"kommun|\bregion|regionen\b|\bstad\b|verket\b|prövningsverk|myndighet|universitet|university|högskol|länsstyrelse|polis|försvars|domstol|riksdag|riksbank|riksrevision|riksarkiv|regering|statens|statistiska|inspektion|museum|bibliotek|nämnden|styrelsen\b|rådet\b|sjukhus|institutet\b|kassan\b|förmedlingen|kriminalvård|räddningstjänst|förbundet\b|kyrka|\bsida\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // For "can you help me find a job?": a company with one of these jobs has others like it.
    // Not every "utvecklare" builds software, and QA is also a word for medicine and construction.
    static readonly Regex Related = new(
        @"\butvecklare\b|(system|mjukvaru|program|app|webb|web|front-?end|back-?end|full-?stack|java|\.net|python|spel|c\+\+|c#|sql|\bbi|test|integrations?)[- ]?\w*utveckl|(?<!product )developer|(?<!cam-|cnc-)programm" +
        @"|software|mjukvar|\bit\b|\bit-|system|\bdata|test|\bqa[- ](engineer|test|lead|analyst|automation)|support|service ?desk|helpdesk|drift|devops|cloud|moln|nätverk|network|linux|embedded|inbyggd|firmware|front-?end|back-?end|full-?stack|cyber|\bai\b|\bml\b|\bplc\b|robot|(?<!qc )engineer",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A tech job at a company in Sweden that doesn't have to advertise everything.</summary>
    static bool CanAsk(SavedAd a) =>
        Related.IsMatch(a.Headline) && !Public.IsMatch(a.Employer ?? "") && (a.Region is not null || JobSite.IsPlatsbanken(a.Id));

    /// <summary>Reads one ad again, or gives null if it's been taken down.</summary>
    public delegate Task<Ad?> ReadAd(SavedAd job, CancellationToken ct);

    /// <summary>
    /// Writes an email for every job that came since the last time and names someone: the ones that fit,
    /// one for each other company with tech jobs, and jobs I applied to a week ago. Returns the ids.
    /// </summary>
    public static async Task<List<string>> WriteNewAsync(
        Settings settings, AdStore ads, MailStore mails, OutreachStore outreach, OutreachFacts facts, ReadAd read, DateTime now, CancellationToken ct = default)
    {
        PutAwayClosed(ads, outreach, now);
        var since = outreach.LastLook ?? now.AddDays(-1);
        // They've answered already, so there's nothing to ask.
        var talking = mails.All().Where(m => m.Kind is not (MailKind.Received or MailKind.Other)).Select(m => m.AdId).ToHashSet();
        var jobs = ads.Marked(Mark.Applied).Where(a => a.MarkedAt + FollowUpAfter is { } t && t > since && t <= now && !talking.Contains(a.Id)).Select(a => (Job: a, Kind: OutreachKind.FollowUp))
            .Concat(ads.Open(now, int.MinValue, seenAfter: since)
                .Where(a => a.Points >= settings.MinPoints || CanAsk(a))
                .Select(a => (Job: a, Kind: a.Points >= settings.MinPoints ? OutreachKind.Ask : OutreachKind.Other)))
            .Where(j => JobSite.IsPlatsbanken(j.Job.Id) || JobSite.IsCompany(j.Job.Id));

        // "Can you help me find a job?" is asked once per company, not to every recruiter there, and not after an open application.
        var asked = outreach.All().Where(o => o.Kind is OutreachKind.Other or OutreachKind.Open && o.Status != OutreachStatus.Skipped)
            .Select(o => SendPlan.Company(ads.Find(o.AdId)?.Employer)).ToHashSet();

        var written = new List<string>();
        foreach (var (job, kind) in jobs.ToList())
        {
            var company = SendPlan.Company(job.Employer);
            if (outreach.Find(job.Id) is not null || (kind == OutreachKind.Other && asked.Contains(company)) || await read(job, ct) is not { } ad) continue;
            var apply = kind == OutreachKind.Ask ? AdPeople.ForApplying(ad) : null;
            if ((apply ?? AdPeople.Find(ad).FirstOrDefault()) is not { } to) continue;
            if (!outreach.Add(OutreachText.Write(ad, job, apply is null ? kind : OutreachKind.Apply, to, facts), now)) continue;
            written.Add(job.Id);
            if (kind == OutreachKind.Other) asked.Add(company);
        }
        outreach.LastLook = now;
        return written;
    }

    /// <summary>When each of these would go if I pressed Send now.</summary>
    public static Dictionary<string, DateTime> Plan(AdStore ads, OutreachStore outreach, IReadOnlySet<string> ids, DateTime now)
    {
        var all = outreach.All();
        var taken = all.Where(o => o.Status == OutreachStatus.Queued && !ids.Contains(o.AdId)).Select(o => (ads.Find(o.AdId)?.Employer, o.SendAt!.Value))
            .Concat(all.Where(o => o.SentAt > now.AddDays(-7)).Select(o => (ads.Find(o.AdId)?.Employer, o.SentAt!.Value)));
        var jobs = all.Where(o => ids.Contains(o.AdId)).Select(o => (o.Kind, Job: ads.Find(o.AdId))).Where(o => o.Job is not null).ToList();
        var early = jobs.Where(o => o.Kind is OutreachKind.Apply or OutreachKind.Ask).Select(o => o.Job!.Id).ToHashSet();
        return SendPlan.Make(jobs.OrderBy(o => o.Kind).ThenBy(o => o.Job!.Deadline ?? DateTime.MaxValue).Select(o => o.Job!), taken, now, early);
    }

    /// <summary>I pressed Send: gives each email its time. Returns how many.</summary>
    public static int Queue(AdStore ads, OutreachStore outreach, IReadOnlySet<string> ids, DateTime now)
    {
        PutAwayClosed(ads, outreach, now);
        return Plan(ads, outreach, ids, now).Count(p => outreach.Queue(p.Key, p.Value));
    }

    /// <summary>When an ad closes the address goes with it, so an email that was never sent can't be any more.</summary>
    static void PutAwayClosed(AdStore ads, OutreachStore outreach, DateTime now)
    {
        foreach (var o in outreach.All().Where(o => o.Status == OutreachStatus.Ready && ads.Find(o.AdId)?.Deadline?.Date < now.Date))
            outreach.Set(o.AdId, OutreachStatus.Skipped, "The ad closed before this was sent.");
    }

    /// <summary>
    /// Sends the next email whose time has come. Returns its id, or null if there's nothing to send yet.
    /// Throws MailException or AdSourceException when it can't send right now; the email keeps its place.
    /// </summary>
    /// <param name="facts">For a new text when I've applied since the email was written.</param>
    public static async Task<string?> SendNextAsync(
        AdStore ads, OutreachStore outreach, OutreachFacts? facts, Profile me, string from, IMailSender sender, ReadAd read, DateTime now, CancellationToken ct = default)
    {
        if (outreach.NextDue(now) is not { } o) return null;
        var job = ads.Find(o.AdId);
        if (job is null or { Mark: Mark.NotInterested or Mark.Rejected })
        {
            outreach.Set(o.AdId, OutreachStatus.Skipped, "You've put this job away since.");
            return o.AdId;
        }
        Ad? ad;
        try { ad = await read(job, ct); }
        catch (AdSourceException e) when (!JobSite.IsPlatsbanken(o.AdId))
        {
            // One company's website is down, or I'm offline and then signing in throws. The others don't wait for a website: it gets one more try.
            await sender.CheckAsync(ct);
            var later = now.AddHours(1);
            if (o.Problem is null) outreach.Queue(o.AdId, SendPlan.CantWait(job.Deadline, later) ? later : SendPlan.NextOpen(later), e.Message);
            else outreach.Set(o.AdId, OutreachStatus.Failed, e.Message);
            return o.AdId;
        }
        if (ad is null || AdPeople.Known(ad, o.Person) is not { } to)
        {
            var page = JobSite.IsOpenApplication(o.AdId) ? "Their page" : "The ad";
            outreach.Set(o.AdId, OutreachStatus.Failed, ad is null ? $"{page} has been taken down, and the address with it." : $"{page} doesn't give this address any more.");
            return o.AdId;
        }
        if (ad.Deadline != job.Deadline) ads.SetDeadline(ad.Id, ad.Deadline);
        // The Mac was asleep at the right time and now it's evening or a day off, or the ad got more time so there's no hurry.
        if (!SendPlan.CantWait(ad.Deadline, now) && SendPlan.NextOpen(now) is var open && open > now)
        {
            outreach.Queue(o.AdId, open);
            return o.AdId;
        }
        if (o.Kind == OutreachKind.Ask && job.Mark == Mark.Applied && facts is not null)
        {
            var newer = OutreachText.Write(ad, job, OutreachKind.FollowUp, to, facts, now);
            outreach.SetText(o.AdId, newer.Kind, newer.Subject, newer.Body);
            o = o with { Kind = newer.Kind, Subject = newer.Subject, Body = newer.Body };
        }

        var message = MailSender.Compose(o, to.Email, to.FirstName, me, from);
        if (!outreach.Start(o.AdId)) return null;
        string? problem;
        try
        {
            // Not stopped halfway when the app closes, or nobody would know if it went.
            problem = await sender.SendAsync(message, CancellationToken.None);
        }
        catch (MailException)
        {
            outreach.Finish(o.AdId, OutreachStatus.Queued, now);
            throw;
        }
        outreach.Finish(o.AdId, problem is null ? OutreachStatus.Sent : OutreachStatus.Failed, now, message.MessageId, problem);
        // Saved jobs are the ones an answer is looked up against.
        if (problem is null && o.IsApplication) ads.SetMark(o.AdId, Mark.Applied, now);
        else if (problem is null && o.Kind == OutreachKind.Ask && job.Mark == Mark.None) ads.SetMark(o.AdId, Mark.Saved, now);
        return o.AdId;
    }
}
