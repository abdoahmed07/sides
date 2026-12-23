using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;

namespace JobSearch.Core.Mail;

/// <summary>
/// Reads the jobs in the alert emails I get from LinkedIn, Indeed and other job sites. Those sites
/// don't let programs read them, but the emails are sent to me.
/// </summary>
public static class JobAlerts
{
    // Apple's Hide My Email turns jobs@linkedin.com into jobs_at_linkedin_com_x1y2_z3@icloud.com.
    static readonly Regex HiddenSender = new(@"^(.+?)_at_(.+?_(?:com|se|net|org|io|eu))_[^@]+@(icloud\.com|privaterelay\.appleid\.com)$", RegexOptions.IgnoreCase);

    // LinkedIn and Indeed send alerts from these addresses only, and write about my applications from others.
    static readonly Regex LinkedInSender = From(@"^(jobs-listings|jobalerts-noreply)@linkedin\.com$");
    static readonly Regex IndeedSender = From(@"@(match|jobalerts?|alerts?)\.indeed\.com$|^alert@indeed\.com$");

    // Other sites that send alerts. There a mailing that isn't about my application counts as one.
    static readonly (string Name, Regex From)[] Others =
        new[] { "Glassdoor", "Jooble", "Careerjet", "Jobbsafari", "Monster", "Academicwork", "Graduateland", "Wellfound" }
            .Select(n => (n, From($@"[@.]{n}\.[a-z]+$"))).ToArray();

    static Regex From(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex AboutMyApplication = new(@"ansökan|application|applied|intervju|interview", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The site this email is a job alert from, or null if it's something else.</summary>
    public static string? Site(MailHeader h)
    {
        var from = h.FromAddress;
        if (HiddenSender.Match(from) is { Success: true } m) from = $"{m.Groups[1].Value}@{m.Groups[2].Value.Replace('_', '.')}";
        if (LinkedInSender.IsMatch(from)) return "LinkedIn";
        if (IndeedSender.IsMatch(from)) return "Indeed";
        return h.IsBulk && !AboutMyApplication.IsMatch(h.Subject) ? Others.FirstOrDefault(s => s.From.IsMatch(from)).Name : null;
    }

    /// <summary>
    /// The jobs in the email. LinkedIn's and Indeed's layouts are known. For any other the local AI reads it, through
    /// <paramref name="ask"/>. Null if the AI is needed but doesn't answer, so the email can be tried again later.
    /// </summary>
    /// <param name="text">The whole email with its links.</param>
    public static async Task<List<Ad>?> ReadAsync(string site, string subject, string text, SwedishPlaces places,
        Func<string, Task<string>> ask)
    {
        var jobs = site switch { "LinkedIn" => LinkedIn(text), "Indeed" => IndeedMatch(subject, text), _ => [] };
        if (jobs.Count == 0)
        {
            try { foreach (var part in Parts(text)) jobs.AddRange(FromAnswer(await ask(Prompt(site, part.Text)), part.Text, part.Links)); }
            catch (LetterException) { return null; }
        }
        return jobs.Select(j => ToAd(site, j, places)).OfType<Ad>().DistinctBy(a => a.Id).ToList();
    }

    public sealed record Job(string Title, string? Company, string? Place, string Link);

    static readonly Regex LinkedInJob = new(@"https?://([\w-]+\.)*linkedin\.com/\S*?jobs/view/(?<id>\d+)\S*", RegexOptions.IgnoreCase);

    /// <summary>LinkedIn puts the title, the company and the place on three lines, and then the link.</summary>
    public static List<Job> LinkedIn(string text)
    {
        var jobs = new List<Job>();
        var block = new List<string>();
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (LinkedInJob.Match(line) is { Success: true } m)
            {
                if (block.Count >= 3) jobs.Add(new Job(block[0], block[1], block[2], $"https://www.linkedin.com/jobs/view/{m.Groups["id"].Value}/"));
                block.Clear();
            }
            // The heading ("Your job alert for...", "30+ new jobs", a link to all jobs) isn't a job, so start over after it.
            else if (Regex.IsMatch(line, @"\bjob alert\b|jobbavisering|jobbevakning|\bnew jobs\b|\bnya jobb\b|https?://", RegexOptions.IgnoreCase)) block.Clear();
            else if (line.Length == 0 || Regex.IsMatch(line, @"^[-–—_=*]{3,}$")) { if (block.Count < 3) block.Clear(); }
            else block.Add(line);
        }
        return jobs;
    }

    static readonly Regex IndeedLink = new(@"https?://([\w-]+\.)*indeed\.com/\S+", RegexOptions.IgnoreCase);

    /// <summary>Indeed's "match" emails have one job: "Title @ Company" in the subject, and the place after the company.</summary>
    public static List<Job> IndeedMatch(string subject, string text)
    {
        if (Regex.Match(subject, @"^(?<t>.+?) @ (?<c>.+)$") is not { Success: true } m) return [];
        string title = m.Groups["t"].Value.Trim(), company = m.Groups["c"].Value.Trim();
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        int at = lines.FindIndex(l => l.Equals(company, StringComparison.OrdinalIgnoreCase));
        var link = lines.Where(l => Regex.IsMatch(l, "^(view job|visa jobb)", RegexOptions.IgnoreCase)).Select(l => IndeedLink.Match(l)).FirstOrDefault(l => l.Success)
            ?? IndeedLink.Match(text);
        if (!link.Success) return [];
        return [new Job(title, company, at >= 0 && at + 1 < lines.Count && !IndeedLink.IsMatch(lines[at + 1]) ? lines[at + 1] : null, link.Value)];
    }

    static readonly Regex AnyLink = new(@"https?://[^\s<>()""]+", RegexOptions.IgnoreCase);

    /// <summary>The email in parts the AI can take in, with each long link as a number.</summary>
    static IEnumerable<(string Text, List<string> Links)> Parts(string text, int size = 5000)
    {
        for (int start = 0; start < text.Length;)
        {
            var links = new List<string>();
            var part = new StringBuilder();
            // Up to a line end, so a job isn't cut in the middle of a line.
            while (start < text.Length && part.Length < size)
            {
                int end = text.IndexOf('\n', start);
                end = end < 0 ? text.Length : end + 1;
                part.Append(AnyLink.Replace(text[start..end], m => { links.Add(m.Value); return $"[{links.Count}]"; }));
                start = end;
            }
            if (links.Count > 0) yield return (part.ToString(), links);
        }
    }

    static string Prompt(string site, string text) => $$"""
        This is a part of a job alert email from {{site}}. List the jobs in it. Links are written as [1], [2] and so on.

        Answer with JSON only: {"jobs": [{"title": "...", "company": "...", "place": "...", "link": 1}]}
        title, company and place: copied exactly the way the email writes them, or null if it doesn't say.
        link: the number of the job's own link.
        Leave out everything that isn't one job, like links to more jobs, settings and unsubscribing.
        No jobs: {"jobs": []}

        {{text}}
        """;

    /// <summary>The jobs in the AI's answer. One counts only if the email has its title word for word and its link.</summary>
    public static List<Job> FromAnswer(string json, string text, IReadOnlyList<string> links)
    {
        static string Plain(string s) => Regex.Replace(s, @"\s+", " ").Trim();
        var email = Plain(text);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var jobs = new List<Job>();
            foreach (var j in doc.RootElement.GetProperty("jobs").EnumerateArray())
            {
                string? InEmail(string name) =>
                    j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && Plain(v.GetString()!) is { Length: > 1 } s && email.Contains(s, StringComparison.OrdinalIgnoreCase) ? s : null;
                if (InEmail("title") is { } title && j.TryGetProperty("link", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) && n >= 1 && n <= links.Count)
                    jobs.Add(new Job(title, InEmail("company"), InEmail("place"), links[n - 1]));
            }
            return jobs;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
    }

    /// <summary>Null if the job is in another country.</summary>
    static Ad? ToAd(string site, Job j, SwedishPlaces places)
    {
        string[] where = j.Place is null ? [] : [j.Place];
        bool remote = Regex.IsMatch($"{j.Title} {j.Place}", @"\b(remote|distans\w*)\b", RegexOptions.IgnoreCase);
        var found = places.Find(where);
        if (where.Length > 0 && found.Count == 0 && !remote && !SwedishPlaces.SaysSweden(where)) return null;
        // LinkedIn numbers its jobs. The others' links change from email to email, so there the job itself is the id.
        var number = LinkedInJob.Match(j.Link).Groups["id"].Value;
        var id = number.Length > 0 ? number : Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{j.Title}|{j.Company}|{j.Place}".ToLowerInvariant())))[..12].ToLowerInvariant();
        return new Ad
        {
            Id = $"{site.ToLowerInvariant()}-{id}",
            Headline = j.Title,
            Employer = j.Company,
            Municipality = found.Count > 0 ? found[0].Municipality : j.Place,
            Region = found.Count > 0 ? found[0].Region : null,
            Link = j.Link,
            WorkplaceModel = remote ? "Distansarbete" : null,
        };
    }
}
