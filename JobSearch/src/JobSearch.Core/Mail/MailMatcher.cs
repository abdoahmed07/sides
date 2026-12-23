using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using JobSearch.Core.Storage;

namespace JobSearch.Core.Mail;

/// <summary>
/// A job an email is about, and why I think so. Sure is false when I applied
/// to more than one job at the company and the email doesn't say which.
/// </summary>
public sealed record MailMatch(SavedAd Ad, string Why, bool Sure = true);

/// <summary>Tells which emails are about jobs, and which saved or applied job each one is about.</summary>
public static class MailMatcher
{
    /// <summary>Sites companies use to send applicant emails.</summary>
    static readonly string[] Recruiting =
    [
        "teamtailor", "varbi", "jobylon", "reachmee", "myworkday", "workday", "successfactors", "greenhouse",
        "lever.co", "smartrecruiters", "recman", "hr-manager", "jobvite", "icims", "talentech", "emply",
        "webcruiter", "homerun", "recruitee", "workable", "ashbyhq", "personio", "pinpointhq", "lumesse",
        "softgarden", "jobbadmin", "intelliplan", "alvalabs", "codility", "hackerrank", "testgorilla",
    ];

    static readonly Regex JobWords = new(
        @"ansökan|ansokan|application|applying|applied|intervju|interview|rekryter|recruit|tjänsten|kandidat|candidate|" +
        @"anställning|job offer|erbjudande|assessment|kodtest|coding (test|challenge)|nästa steg|next step|\bposition\b|\brollen\b|\byour role\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Words in company names that say nothing about which company it is.</summary>
    static readonly HashSet<string> Generic =
    [
        "sverige", "sweden", "swedish", "group", "gruppen", "nordic", "nordics", "europe", "international", "global",
        "consulting", "consultants", "solutions", "technology", "technologies", "tech", "systems", "services",
        "digital", "data", "software", "kommun", "region", "holding", "partners", "company", "aktiebolag", "the",
        "och", "and", "för", "for", "publ", "sverige", "scandinavia", "management", "network", "networks",
    ];

    public static bool FromRecruitingSite(MailHeader h) =>
        Recruiting.Any(r => Domain(h.FromAddress).Contains(r) || (h.ReplyTo is { } rt && Domain(rt).Contains(r)));

    public static bool HasJobWords(string text) => JobWords.IsMatch(text);

    /// <summary>
    /// Worth reading the whole email: it's about one of my jobs, or it comes from a
    /// recruiting site, or it's a personal email (not a newsletter) with job words in the subject.
    /// </summary>
    public static bool Worth(MailHeader h, MailMatch? match) =>
        match is not null || FromRecruitingSite(h) || (!h.IsBulk && HasJobWords(h.Subject));

    /// <summary>The job this email is about, from the jobs I saved or applied to. Body is optional.</summary>
    public static MailMatch? Match(MailHeader h, string? body, IEnumerable<SavedAd> jobs)
    {
        var domains = new[] { Domain(h.FromAddress), h.ReplyTo is { } rt ? Domain(rt) : "" };
        var from = Fold(h.FromName ?? "");
        var subject = Fold(h.Subject);
        var text = body is null ? "" : Fold(body);
        bool jobish = FromRecruitingSite(h) || HasJobWords(h.Subject) || (body is not null && HasJobWords(body));
        var named = NamedRole(h.Subject + "\n" + (body ?? ""));

        var candidates = new List<(SavedAd Ad, int Score, string Why, bool TitleFits)>();
        foreach (var ad in jobs.OrderByDescending(a => a.Mark == Mark.Applied).ThenByDescending(a => a.MarkedAt))
        {
            var (full, compact, tokens) = Names(ad.Employer);
            if (full.Length == 0) continue;

            int score = 0;
            string why = "";
            if (domains.Any(d => d.Length > 0 && (d.Contains(compact) || tokens.Any(t => d.Contains(Ascii(t))))))
                (score, why) = (3, $"it came from {Domain(h.FromAddress)}");
            else if (Has(from, full) || tokens.Any(t => Has(from, t)))
                (score, why) = (3, $"it was sent by {h.FromName}");
            else if (Has(subject, full))
                (score, why) = (2, $"the subject names {ad.Employer}");
            else if (text.Length > 0 && Has(text, full))
                (score, why) = (1, $"the email names {ad.Employer}");

            // A newsletter that only names the company isn't about my application.
            if (h.IsBulk && score < 3) score = 0;
            if (score == 1 && !jobish) score = 0;
            if (score == 0) continue;

            // The email names a role, and it isn't this one: it's about another job there.
            bool titleFits = TitleIn(ad.Headline, subject + "\n" + text) || (named is not null && SameRole(ad.Headline, named));
            if (named is not null && !titleFits) continue;
            candidates.Add((ad, score, why, titleFits));
        }
        if (candidates.Count == 0) return null;

        var best = candidates.OrderByDescending(c => c.Score).ThenByDescending(c => c.TitleFits).First();
        int sameCompany = candidates.Count(c => c.Score == best.Score);
        bool sure = best.TitleFits || sameCompany == 1;
        var why2 = best.TitleFits ? $"{best.Why} and names the role" : best.Why;
        if (!sure) why2 += $", but I applied to {sameCompany} jobs there and it doesn't say which";
        return new MailMatch(best.Ad, why2, sure);
    }

    // Words in job titles that don't tell one role from another.
    static readonly HashSet<string> TitleFiller =
    [
        "entry", "level", "junior", "senior", "trainee", "graduate", "till", "för", "for", "the", "and", "och", "med",
        "with", "remote", "hybrid", "sweden", "sverige", "stockholm", "göteborg", "gothenburg", "luleå", "malmö",
        "heltid", "deltid", "full", "time", "part", "new", "nyexaminerad", "konfidentiell", "arbetsgivare",
    ];

    static List<string> TitleWords(string title) =>
        Regex.Matches(Fold(title), @"[\p{L}\d#+]+").Select(m => m.Value)
            .Where(w => w.Length >= 3 && !TitleFiller.Contains(w)).Distinct().ToList();

    /// <summary>True if every telling word of the job title is in the text.</summary>
    public static bool TitleIn(string title, string text)
    {
        var words = TitleWords(title);
        return words.Count > 0 && words.All(w => Has(Fold(text), w));
    }

    static bool SameRole(string a, string b) => TitleIn(a, b) || TitleIn(b, a);

    // "the position Entry Level: DPD Developer", "for the role of Software Engineer", "tjänsten som Systemutvecklare".
    static readonly Regex RoleNamed = new(
        @"(?i:\b(?:position|role|tjänsten|rollen|befattningen))(?:\s+(?i:of|as|som|för|for|title))?\s*[:\-–]?\s*[""“'«]?" +
        @"(?<t>[A-ZÅÄÖ0-9][\w#+/&-]*(?:\.[\w#+/&-]+)*:?(?:\s+(?:[A-ZÅÄÖ0-9][\w#+/&-]*(?:\.[\w#+/&-]+)*:?|-|–|&|of|för|i|in|and|och)){0,7})",
        RegexOptions.CultureInvariant);

    /// <summary>The role an email names, if it names one with capital letters, or null.</summary>
    public static string? NamedRole(string text)
    {
        foreach (Match m in RoleNamed.Matches(text))
        {
            var t = Regex.Replace(m.Groups["t"].Value, @"(\s+(-|–|&|of|för|i|in|and|och))+$", "").TrimEnd(':').Trim();
            if (TitleWords(t).Count > 0) return t;
        }
        return null;
    }

    static bool Has(string text, string name) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\d]){Regex.Escape(name)}(?![\p{{L}}\d])");

    /// <summary>The company name in lower case without "AB", "(publ)" and the like, the same with no spaces, and its telling words.</summary>
    public static (string Full, string Compact, List<string> Tokens) Names(string? employer)
    {
        var e = Fold(employer ?? "");
        e = Regex.Replace(e, @"\((publ|ab)\)|\b(ab|aktiebolag|oy|as|a/s|asa|gmbh|inc|ltd|llc|hb|kb)\b\.?", " ");
        e = Regex.Replace(e, @"[^\p{L}\d&\- ]", " ");
        e = Regex.Replace(e, @"\s+", " ").Trim();
        var tokens = e.Split(' ', '-').Where(t => t.Length >= 4 && !Generic.Contains(t)).Distinct().ToList();
        return (e, Ascii(e.Replace(" ", "").Replace("-", "").Replace("&", "")), tokens);
    }

    static string Domain(string address) => address.Contains('@') ? address[(address.IndexOf('@') + 1)..].ToLowerInvariant() : "";

    static string Fold(string s) => s.ToLowerInvariant();

    /// <summary>"Göteborg" becomes "goteborg", the way it looks in a web address.</summary>
    internal static string Ascii(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
