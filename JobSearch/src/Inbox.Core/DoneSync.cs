namespace Inbox.Core;

/// <summary>
/// Keeps "done" the same here and in the job site, which keeps its own copy of job emails.
/// Ticking one off is sent across right away, but an email can reach one app before the other,
/// and then the tick is lost. So after each check they're compared: done in either is done in both.
/// Unticking still goes across right away, so nothing gets stuck as done.
/// </summary>
public static class DoneSync
{
    /// <param name="jobs">Each job email the job site has, with whether it's done there.</param>
    /// <param name="here">Whether that email is done here, or null if it isn't here (yet).</param>
    /// <returns>The emails to tick off here, and the ones to tick off in the job site.</returns>
    public static (List<string> Here, List<string> Jobs) Compare(IEnumerable<(string MessageId, bool Done)> jobs, Func<string, bool?> here)
    {
        var mine = new List<string>();
        var theirs = new List<string>();
        foreach (var (id, done) in jobs)
        {
            var h = here(id);
            if (h is null || h == done) continue;
            if (done) mine.Add(id); else theirs.Add(id);
        }
        return (mine, theirs);
    }
}
