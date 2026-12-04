using JobSearch.Core.Storage;

namespace JobSearch.Core.Mail;

public sealed record MailCheck(bool Ok, int Looked, List<StoredMail> New, string? Problem);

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
    public static async Task<MailCheck> CheckMyMailAsync(Settings settings, Profile me, AdStore ads, MailStore mails, DateTime now, CancellationToken ct = default)
    {
        ImapMailSource source;
        try { source = Connect(settings, me); }
        catch (MailException e) { return new MailCheck(false, 0, [], e.Message); }
        await using (source)
        {
            using var ai = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            var sorter = new OllamaMailSorter(ai, settings.OllamaUrl, settings.LetterModel);
            return await CheckAsync(settings, Account(settings, me), ads, mails, source, sorter, now, ct);
        }
    }

    public static async Task<MailCheck> CheckAsync(
        Settings settings, string me, AdStore ads, MailStore mails, IMailSource source, IMailSorter sorter,
        DateTime now, CancellationToken ct = default)
    {
        // Two days back from the last check, so mail that arrived while it ran isn't missed.
        var since = mails.LastCheck?.AddDays(-2) ?? now.AddDays(-settings.MailDaysBack);
        var jobs = ads.Marked(Mark.Applied).Concat(ads.Marked(Mark.Rejected)).Concat(ads.Marked(Mark.Saved)).ToList();
        var added = new List<StoredMail>();
        int looked = 0;
        try
        {
            foreach (var h in (await source.ListAsync(since, ct)).OrderBy(h => h.Received))
            {
                if (mails.Known(h.MessageId) || h.FromAddress.Equals(me, StringComparison.OrdinalIgnoreCase)) continue;
                var match = MailMatcher.Match(h, null, jobs);
                if (!MailMatcher.Worth(h, match)) continue;

                looked++;
                var body = await source.BodyAsync(h, ct);
                // With the body it can see which role the email is about, so match again.
                match = MailMatcher.Match(h, body, jobs);
                var job = match is null ? null : match.Ad.Employer is null ? match.Ad.Headline : $"{match.Ad.Headline} at {match.Ad.Employer}";
                var sort = await sorter.SortAsync(h, body, job, ct);

                if (sort.Kind == MailKind.NotJob) { mails.Skip(h.MessageId); continue; }

                var id = mails.Add(h, body, match, sort, now);
                added.Add(mails.Find(id)!);

                // They answered, so I applied, even if I forgot to say so.
                if (match is { Sure: true, Ad.Mark: Mark.Saved or Mark.None } && sort.Kind != MailKind.Other)
                    ads.SetMark(match.Ad.Id, Mark.Applied, now);
                JobStatus.Sync(ads, mails, match?.Ad.Id, now);
            }
            mails.LastCheck = now;
            return new MailCheck(true, looked, added, null);
        }
        catch (MailException e)
        {
            return new MailCheck(false, looked, added, e.Message);
        }
    }
}
