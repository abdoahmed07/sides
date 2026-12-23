using System.Text.RegularExpressions;
using JobSearch.Core.Fetching;

namespace JobSearch.Core.Scoring;

/// <summary>One reason an ad got or lost points, like "+3 TypeScript".</summary>
public sealed record Reason(int Points, string Why)
{
    public override string ToString() => $"{(Points > 0 ? "+" : "")}{Points} {Why}";
}

public sealed record ScoredAd(Ad Ad, int Points, IReadOnlyList<Reason> Reasons)
{
    /// <summary>How many of the points are for skills the ad asks for.</summary>
    public int Skills { get; init; }
}

/// <summary>
/// Gives each ad points from my settings and keeps the reasons, so I can see
/// why an ad is high or low on the list.
/// </summary>
public sealed class Scorer
{
    /// <summary>Texts shorter than this are only the start of an ad.</summary>
    const int ShortText = 600;

    readonly Settings _s;
    readonly List<(string Word, int Points, Regex Match)> _skills;
    readonly List<(string Word, int Points, Regex Match)> _words;
    readonly List<(string Word, int Points, Regex Match)> _titleWords;

    public Scorer(Settings settings)
    {
        _s = settings;
        _skills = settings.Skills.Select(kv => (kv.Key, kv.Value, WordRegex(kv.Key))).ToList();
        _words = settings.Words.Select(kv => (kv.Key, kv.Value, WordRegex(kv.Key))).ToList();
        _titleWords = settings.TitleWords.Select(kv => (kv.Key, kv.Value, WordRegex(kv.Key))).ToList();
    }

    public ScoredAd Score(Ad ad)
    {
        var reasons = new List<Reason>();
        var text = ad.Headline + "\n" + ad.Text;

        // Place
        if (ad.WorkplaceModel == "Distansarbete" && _s.Remote != 0)
            reasons.Add(new(_s.Remote, "remote"));
        else if (ad.Region is not null && _s.Places.TryGetValue(ad.Region, out var place))
            reasons.Add(new(place, ad.Region));
        else if (_s.OtherPlaces != 0)
            reasons.Add(new(_s.OtherPlaces, ad.Region ?? "unknown place"));

        // Full-time or part-time
        if (ad.WorkingHours == "Heltid" && _s.FullTime != 0) reasons.Add(new(_s.FullTime, "full-time"));
        if (ad.WorkingHours == "Deltid" && _s.PartTime != 0) reasons.Add(new(_s.PartTime, "part-time"));

        // Skills I have, capped so a long list of buzzwords can't win alone
        var skillHits = _skills.Where(s => s.Match.IsMatch(text)).ToList();
        int skillSum = skillHits.Sum(s => s.Points);
        int capped = Math.Min(skillSum, _s.MaxSkillPoints);
        if (ad.Text.Length < ShortText && capped < _s.ShortAd && TechJobs.Is(ad.Headline))
        {
            // LinkedIn emails and some job boards only give a title, so the skills can't be counted.
            reasons.Add(new(_s.ShortAd, "tech job, open it to see the skills"));
        }
        else if (skillHits.Count > 0)
        {
            string names = string.Join(", ", skillHits.Select(s => s.Word));
            reasons.Add(new(capped, capped < skillSum ? $"{names} (capped)" : names));
        }

        // Other good and bad words. In the title they count double: a
        // "Senior" or "Junior" title says more than a word deep in the text.
        foreach (var w in _words)
        {
            if (w.Match.IsMatch(ad.Headline))
                reasons.Add(new(w.Points * _s.TitleTimes, $"{w.Word} (in title)"));
            else if (w.Match.IsMatch(ad.Text))
                reasons.Add(new(w.Points, w.Word));
        }
        foreach (var w in _titleWords.Where(w => w.Match.IsMatch(ad.Headline)))
            reasons.Add(new(w.Points, $"{w.Word} (in title)"));

        // Experience
        int? years = YearsAsked(text);
        if (years > _s.MaxYears && _s.TooManyYears != 0)
            reasons.Add(new(_s.TooManyYears, $"asks for {years} years of experience"));
        else if (ad.ExperienceRequired == false && _s.NoExperienceNeeded != 0)
            reasons.Add(new(_s.NoExperienceNeeded, "no experience needed"));

        reasons.RemoveAll(r => r.Points == 0);
        return new ScoredAd(ad, reasons.Sum(r => r.Points), reasons) { Skills = capped };
    }

    /// <summary>
    /// Matches a word on its own, ignoring case. "Java" doesn't match
    /// "JavaScript", and words like "C#", "C++" and ".NET" work too.
    /// </summary>
    public static Regex WordRegex(string word) =>
        new($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}#+])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Dictionary<string, int> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ett"] = 1, ["en"] = 1, ["one"] = 1, ["två"] = 2, ["two"] = 2, ["tre"] = 3, ["three"] = 3,
        ["fyra"] = 4, ["four"] = 4, ["fem"] = 5, ["five"] = 5, ["sex"] = 6, ["six"] = 6,
        ["sju"] = 7, ["seven"] = 7, ["åtta"] = 8, ["eight"] = 8, ["nio"] = 9, ["nine"] = 9,
        ["tio"] = 10, ["ten"] = 10,
    };

    // "5 års erfarenhet", "minst tre år", "3-5 years of experience", "5+ years".
    // For a range like 3-5 the lower number counts.
    static readonly Regex YearsPattern = new(
        @"(?<![\p{L}\p{N}])(?<n>\d{1,2}|ett|en|one|två|two|tre|three|fyra|four|fem|five|sex|six|sju|seven|åtta|eight|nio|nine|tio|ten)\s*\+?\s*(?:(?:-|–|till|to)\s*\d{1,2}\s*\+?\s*)?(?:års|år|years?|yrs)(?![\p{L}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Words that show a number of years is about experience. "Minst tre års
    // dokumenterad frontendutveckling" counts, "vi har funnits i 20 år" doesn't.
    static readonly Regex ExperienceWord = new(
        @"erfaren|experience|arbetat|worked|bakgrund|background|dokumenterad|documented|professionell|professional|yrkesverksam|arbetsliv",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The most years of experience the ad asks for, or null. A number only
    /// counts when a word about experience is close by, so "we have existed
    /// for 20 years" is ignored.
    /// </summary>
    public static int? YearsAsked(string text)
    {
        int? most = null;
        foreach (Match m in YearsPattern.Matches(text))
        {
            var raw = m.Groups["n"].Value;
            int n = int.TryParse(raw, out var d) ? d : NumberWords[raw];
            if (n < 1 || n > 15) continue;

            int start = Math.Max(0, m.Index - 60);
            int end = Math.Min(text.Length, m.Index + m.Length + 60);
            if (!ExperienceWord.IsMatch(text[start..end])) continue;

            most = Math.Max(most ?? 0, n);
        }
        return most;
    }
}
