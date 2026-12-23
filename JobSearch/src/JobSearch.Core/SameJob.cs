using System.Text.RegularExpressions;
using JobSearch.Core.Mail;
using JobSearch.Core.Storage;

namespace JobSearch.Core;

/// <summary>
/// Finds a job that's already here from another site, so it's in the list once. It's the same job when
/// both links have the same job number, or when the title, company and place are the same.
/// </summary>
public sealed class SameJob
{
    // The job's number on the company's own site. Platsbanken's apply links have the same one.
    static readonly Regex Number = new(
        @"/jobs/(\d{5,})|gh_jid=(\d{5,})|([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    readonly HashSet<string> _onPlatsbanken = [], _elsewhere = [];
    readonly Dictionary<string, List<(string? Employer, string? Place, bool Open)>> _byTitle = [];

    public SameJob(IEnumerable<SavedAd> saved, DateTime today)
    {
        foreach (var a in saved)
            Add(a.Id, a.Headline, a.Employer, a.Municipality, a.ApplyLink, a.Link, a.Deadline is null || a.Deadline >= today.Date);
    }

    public void Add(Ad a) => Add(a.Id, a.Headline, a.Employer, a.Municipality, a.ApplyLink, a.Link, open: true);

    void Add(string id, string title, string? employer, string? place, string? applyLink, string link, bool open)
    {
        foreach (var n in Numbers(applyLink, link)) (JobSite.IsPlatsbanken(id) ? _onPlatsbanken : _elsewhere).Add(n);
        var key = Title(title);
        if (!_byTitle.TryGetValue(key, out var list)) _byTitle[key] = list = [];
        list.Add((employer, place, open));
    }

    /// <summary>
    /// True if this job is already here. Two ads on Platsbanken can have the same number, one for each city, and
    /// it posts a closed job again when it opens again. So there it's only the same as an open one in the same place.
    /// </summary>
    public bool Has(Ad a)
    {
        bool platsbanken = JobSite.IsPlatsbanken(a.Id);
        if (Numbers(a.ApplyLink, a.Link).Any(n => _elsewhere.Contains(n) || (!platsbanken && _onPlatsbanken.Contains(n)))) return true;
        return _byTitle.TryGetValue(Title(a.Headline), out var list)
            && list.Any(x => (x.Open || !platsbanken) && SameCompany(x.Employer, a.Employer) && SamePlace(x.Place, a.Municipality));
    }

    static IEnumerable<string> Numbers(params string?[] links) =>
        links.OfType<string>().SelectMany(l => Number.Matches(l)).Select(m => m.Value[(m.Value.LastIndexOfAny(['/', '=']) + 1)..].ToLowerInvariant());

    static string Title(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}#+]", "");

    /// <summary>
    /// "Knowit" and "Knowit Sverige AB" are the same company, "Stockholms universitet" and "Stockholms stad"
    /// aren't. Without a name on both it can't tell.
    /// </summary>
    static bool SameCompany(string? a, string? b)
    {
        var (_, x, xWords) = MailMatcher.Names(a);
        var (_, y, yWords) = MailMatcher.Names(b);
        if (x.Length == 0 || y.Length == 0) return false;
        return x == y || (xWords.Count > 0 && yWords.Count > 0 && (xWords.All(yWords.Contains) || yWords.All(xWords.Contains)));
    }

    static bool SamePlace(string? a, string? b) =>
        a is null || b is null || a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase)
        // One site says "Remote, Europe" where another says "Remote, 148 countries".
        || (a.StartsWith("Remote") && b.StartsWith("Remote"));
}
