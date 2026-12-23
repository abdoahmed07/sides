using System.Text.RegularExpressions;
using JobSearch.Core.Applying;
using JobSearch.Core.Mail;

namespace JobSearch.Core.People;

/// <summary>Who to write to about a job. Read from the ad when it's needed.</summary>
/// <param name="FirstName">For "Hej Anna,". Null when the ad doesn't clearly give one.</param>
public sealed record Person(string Email, string? FirstName)
{
    /// <summary>Saved instead of the address, enough to know them again.</summary>
    public string Fingerprint => MailStore.Fingerprint(Email.ToLowerInvariant());
}

/// <summary>Finds who to write to in an ad.</summary>
public static class AdPeople
{
    const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    static readonly Regex Address = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);

    // Many ads name the union's people too. They don't hire.
    static readonly Regex Union = new(
        @"fack|union|saco|\bvision\b|\bst\b|\bseko\b|\bofr\b|\btco\b|ingenj.rer|akademiker|ledarna|\bkommunal\b|\bsef\b|\bjusek\b|\bdik\b|förtroende|\bssr\b|naturvetarna", Rx);

    // What's close to an address in the text says what it's for.
    static readonly Regex Asking = new(@"fr[åa]g|kontakt|question|contact|h[öo]r av|reach out|mejla|maila|\bring\b", Rx);
    static readonly Regex NotForJobs = new(@"gdpr|dataskydd|privacy|\bdpo\b|personuppgift|accommodat|no-?reply", Rx);

    /// <summary>Everyone the ad gives, best first: the people it says to contact, then addresses for questions in its text.</summary>
    public static List<Person> Find(Ad ad)
    {
        var named = ad.Contacts
            .Where(c => Address.IsMatch(c.Email) && !Union.IsMatch($"{c.Name} {c.Role} {Domain(c.Email)}"))
            .Select(c => { var e = Tidy(Address.Match(c.Email).Value); return new Person(e, FirstName(c.Name, e, ad.Employer) ?? NameInText(e, ad)); });

        var inText = new List<Person>();
        foreach (Match m in Address.Matches(ad.Text))
        {
            var before = ad.Text[Math.Max(0, m.Index - 160)..m.Index];
            var around = before + m.Value + ad.Text[(m.Index + m.Length)..Math.Min(ad.Text.Length, m.Index + m.Length + 60)];
            if (!Asking.IsMatch(around) || NotForJobs.IsMatch(around) || Union.IsMatch(before[Math.Max(0, before.Length - 60)..] + " " + Domain(m.Value))) continue;
            var email = Tidy(m.Value);
            inText.Add(new Person(email, NameInText(email, ad)));
        }
        return named.Concat(inText).DistinctBy(p => p.Fingerprint).ToList();
    }

    /// <summary>The address that takes applications by email, or null if the ad wants a form.</summary>
    public static Person? ForApplying(Ad ad)
    {
        // A company's own site always has a form. An address in its ad is for questions.
        if (JobSite.IsCompany(ad.Id) || EmailApplication.FindEmail(ad) is not { } email) return null;
        var person = new Person(Tidy(email), null);
        return Find(ad).FirstOrDefault(p => p.Fingerprint == person.Fingerprint) ?? person;
    }

    /// <summary>The person with this fingerprint, if the ad still names them.</summary>
    public static Person? Known(Ad ad, string fingerprint) =>
        Find(ad).Append(ForApplying(ad)).FirstOrDefault(p => p?.Fingerprint == fingerprint);

    // Words that stand where a name should be.
    static readonly HashSet<string> NotNames =
    [
        "rekryterande", "rekryterare", "rekrytering", "rekryteringsteamet", "chef", "enhetschef", "sektionschef", "gruppchef", "avdelningschef",
        "teamchef", "konsultchef", "projektledare", "kontakt", "kontaktperson", "ansvarig", "ansökan", "jobb", "frågor", "team", "talent",
        "manager", "recruiter", "recruitment", "recruiting", "hiring", "contact", "head", "career", "careers", "people", "human", "info", "support",
        "hej", "hello", "work", "join", "apply", "office", "kontor", "kontoret", "service", "sales", "admin",
    ];

    /// <summary>"Anna" from "Anna Andersson". Null for titles, company names and anything else that isn't clearly a name.</summary>
    public static string? FirstName(string? name, string email, string? employer)
    {
        name = (name ?? "").Trim();
        // "Andersson, Anna"
        if (Regex.Match(name, @"^[\p{L}-]+,\s*(\p{Lu}[\p{Ll}-]+)$") is { Success: true } turned) name = $"{turned.Groups[1].Value} {name.Split(',')[0]}";
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !Regex.IsMatch(words[0], @"^\p{Lu}\p{Ll}+(-\p{Lu}\p{Ll}+)?$")) return null;
        var first = Plain(words[0]);
        if (NotNames.Contains(words[0].ToLowerInvariant()) || Plain(employer ?? "").Split(' ').Contains(first)) return null;
        // One word could be anything, unless the address starts with it too.
        return words.Length > 1 || Plain(email).StartsWith(first) ? words[0] : null;
    }

    /// <summary>"Anna" for anna.andersson@... or anna@... when the text also says "Anna Andersson".</summary>
    static string? NameInText(string email, Ad ad)
    {
        var parts = email.Split('@')[0].Split('.', '_', '-');
        var m = Regex.Matches(ad.Text, @"\b(\p{Lu}[\p{L}-]+)(?=\s+(\p{Lu}[\p{L}-]+))")
            .FirstOrDefault(m => Plain(m.Groups[1].Value) == Plain(parts[0]) && (parts.Length == 1 || Plain(m.Groups[2].Value) == Plain(parts[^1])));
        return m is null ? null : FirstName($"{m.Groups[1].Value} {m.Groups[2].Value}", email, ad.Employer);
    }

    /// <summary>Without the next sentence, when the text has no space before it: "anna@firma.se.Vi ser fram emot".</summary>
    static string Tidy(string email) => Regex.Replace(email, @"(?<=\.[a-z]{2,})\.\p{Lu}\p{Ll}+$", "").TrimEnd('.');

    static string Domain(string email) => email[(email.IndexOf('@') + 1)..];
    static string Plain(string s) => MailMatcher.Ascii(s.ToLowerInvariant()).Replace("-", "");
}
