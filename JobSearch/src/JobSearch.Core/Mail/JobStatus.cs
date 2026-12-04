using JobSearch.Core.Storage;

namespace JobSearch.Core.Mail;

/// <summary>Moves a job to Rejected when an email says so, and back when that turns out wrong.</summary>
public static class JobStatus
{
    /// <summary>
    /// Rejected if an email I'm sure is about this job is a rejection. With
    /// <paramref name="undo"/> (a rejection email was just deleted, sorted again or
    /// linked elsewhere) a Rejected job with no such email left goes back to Applied.
    /// Jobs I marked Rejected or Not interested by hand otherwise stay as they are.
    /// </summary>
    public static void Sync(AdStore ads, MailStore mails, string? adId, DateTime now, bool undo = false)
    {
        if (adId is null || ads.Find(adId) is not { } ad) return;
        bool rejected = mails.All().Any(m => m.AdId == adId && m.Sure && m.Kind == MailKind.Rejection);
        if (rejected && ad.Mark is not (Mark.Rejected or Mark.NotInterested))
            ads.SetMark(adId, Mark.Rejected, now);
        else if (undo && !rejected && ad.Mark == Mark.Rejected)
            ads.SetMark(adId, Mark.Applied, now);
    }
}
