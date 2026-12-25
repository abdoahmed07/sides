using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Letters;
using JobSearch.Core.Storage;

namespace JobSearch.Core.People;

/// <summary>Something I've done, and the words in an ad that make it worth telling.</summary>
public sealed class Proof
{
    public List<string> Words { get; set; } = [];
    public string Swedish { get; set; } = "";
    public string English { get; set; } = "";
}

/// <summary>What I say about moving there, for the regions it's for. The one without regions is for the rest.</summary>
public sealed class PlaceLine
{
    public List<string> Regions { get; set; } = [];
    public string Swedish { get; set; } = "";
    public string English { get; set; } = "";
}

/// <summary>
/// The only sentences about me that the emails use. I write them in ~/.jobsearch/outreach.json, so they're
/// true and stay out of the repo. In Swedish and English, {hours} becomes "heltid" or "deltid" ("full time" or
/// "part time"), and {place} the sentence for the job's region.
/// </summary>
public sealed class OutreachFacts
{
    public string Swedish { get; set; } = "";
    public string English { get; set; } = "";
    public List<Proof> Proof { get; set; } = [];
    public List<PlaceLine> Places { get; set; } = [];

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    /// <summary>Null if I haven't written the file. Then no emails are written.</summary>
    public static OutreachFacts? Load(string dir)
    {
        var path = Path.Combine(dir, "outreach.json");
        if (!File.Exists(path)) return null;
        OutreachFacts? facts;
        try { facts = JsonSerializer.Deserialize<OutreachFacts>(File.ReadAllText(path), Options); }
        catch (JsonException e) { throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}."); }
        return facts is { Swedish.Length: > 0, English.Length: > 0, Proof.Count: > 0 } ? facts
            : throw new InvalidDataException($"{path} needs \"swedish\", \"english\" and at least one \"proof\".");
    }
}

/// <summary>Writes the emails to people behind jobs: set sentences, the ad's title and my own facts. No AI, so nothing is made up.</summary>
public static class OutreachText
{
    static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE"), En = CultureInfo.GetCultureInfo("en-GB");

    public static Outreach Write(Ad ad, SavedAd job, OutreachKind kind, Person to, OutreachFacts facts, DateTime? now = null)
    {
        var language = LetterPrompt.ForAd(ad.Text);
        bool sv = language == Language.Swedish;
        // Without emoji, like the rocket in "Developer to a new team 🚀".
        var title = Regex.Replace(Regex.Replace(ad.Headline, @"[\p{So}\p{Cs}\uFE0F\u200D]", " ").Trim().TrimEnd('!', '.', ' '), @"\s+", " ");

        // What I tell is what the ad asks for most, and its title says more than the rest. The first one when it asks for none of it.
        var (proof, found) = facts.Proof.Select(p => (Proof: p, Found: p.Words.Where(w => Has(ad.Headline + "\n" + ad.Text, w)).ToList()))
            .OrderByDescending(x => x.Found.Count + (x.Proof.Words.Any(w => Starts(ad.Headline, w)) ? 3 : 0)).First();
        // When it's not about that job, one word in the ad says little.
        if (kind == OutreachKind.Other && found.Count < 2) proof = facts.Proof[0];
        var shown = (sv ? proof.Swedish : proof.English).Trim();
        // Names like C# and React. "You mention support" says nothing.
        var names = found.Where(w => w.Any(char.IsUpper)).Take(3).ToList();
        var asks = names.Count == 0 || kind is OutreachKind.FollowUp or OutreachKind.Other ? "" : (sv ? "Ni nämner " : "You mention ") + And(names, sv ? "och" : "and") + ". ";
        bool part = job.WorkingHours == "Deltid" && kind != OutreachKind.Other;
        var place = facts.Places.FirstOrDefault(p => p.Regions.Contains(job.Region ?? "")) ?? facts.Places.FirstOrDefault(p => p.Regions.Count == 0);
        var me = (sv ? facts.Swedish.Replace("{hours}", part ? "deltid" : "heltid") : facts.English.Replace("{hours}", part ? "part time" : "full time"))
            .Replace("{place}", sv ? place?.Swedish : place?.English);
        var field = Fields.FirstOrDefault(f => f.Title.IsMatch(ad.Headline)) ?? AnyField;
        // Consultants and recruiters have customers who may need someone.
        bool agency = Agency.IsMatch(ad.Employer ?? "");
        bool cv = kind == OutreachKind.Apply || !NotByEmail.IsMatch(ad.Text);
        var attached = !cv ? "" : sv ? " Mitt CV är bifogat." : " My CV is attached.";
        var applied = job.MarkedAt?.ToString("d MMMM", sv ? Sv : En);
        var reference = kind == OutreachKind.Apply && ad.ApplyReference is { } r && !title.Contains(r, StringComparison.OrdinalIgnoreCase) ? $" (ref. {r})" : "";

        // Applied through the form today or yesterday: "still interested" would sound odd.
        bool justNow = kind == OutreachKind.FollowUp && job.MarkedAt > (now ?? DateTime.Now).AddDays(-2);

        var (subject, start, end) = (kind, sv) switch
        {
            (OutreachKind.FollowUp, true) when justNow => ($"Min ansökan: {title}", $"Jag har precis sökt tjänsten \"{title}\" hos er och vill gärna presentera mig.",
                $"Säg till om ni behöver något mer från mig.{attached}"),
            (OutreachKind.FollowUp, false) when justNow => ($"My application: {title}", $"I've just applied for \"{title}\" and would like to introduce myself.",
                $"Let me know if you need anything more from me.{attached}"),
            (OutreachKind.FollowUp, true) => ($"Min ansökan: {title}", $"Jag sökte tjänsten \"{title}\" hos er den {applied} och är fortfarande intresserad.",
                $"Hur ser tidsplanen ut, och behöver ni något mer från mig?{attached}"),
            (OutreachKind.FollowUp, false) => ($"My application: {title}", $"I applied for \"{title}\" on {applied} and I'm still interested.",
                $"What does the timeline look like, and do you need anything more from me?{attached}"),
            (OutreachKind.Apply, true) => ($"Ansökan: {title}{reference}", $"Här är min ansökan till tjänsten \"{title}\".",
                "Mitt CV är bifogat. Jag berättar gärna mer, ring eller mejla när det passar."),
            (OutreachKind.Apply, false) => ($"Application: {title}{reference}", $"Here is my application for \"{title}\".",
                "My CV is attached. I'm happy to tell you more, call or email whenever it suits you."),
            (OutreachKind.Ask, true) => ($"Fråga om tjänsten: {title}", $"Jag såg er annons \"{title}\" och tror att jag kan passa.",
                $"Kan min profil passa? Då söker jag via annonsen. Om inte, känner du någon annan som kan hjälpa mig att hitta ett jobb?{attached}"),
            (OutreachKind.Ask, false) => ($"Question about the job: {title}", $"I saw your ad \"{title}\" and think I could be a fit.",
                $"Could my profile be a match? If so I'll apply through the ad. If not, do you know someone else who can help me find a job?{attached}"),
            (_, true) => ($"Jag söker jobb {field.SubjectSv}, kan du hjälpa mig?",
                $"Jag letar efter mitt första heltidsjobb {field.Swedish}. Kan du hjälpa mig, eller känner du någon som kan det? Jag hittade mejladressen i er annons \"{title}\".",
                $"All hjälp är välkommen: ett jobb hos er{(agency ? " eller hos en kund" : "")}, någon jag borde prata med eller ett företag som tar in juniorer. Skicka gärna mejlet vidare.{attached} Tack på förhand!"),
            (_, false) => ($"I'm looking for a job {field.SubjectEn}, can you help?",
                $"I'm looking for my first full-time job {field.English}. Can you help me, or do you know someone who can? I found this address in your ad \"{title}\".",
                $"Any help is welcome: a job at your company{(agency ? " or with a client" : "")}, someone I should talk to or a company that takes juniors. Feel free to forward this.{attached} Thanks in advance!"),
        };
        // Someone I ask for help reads the question first, then who I am, then what I've built.
        var body = kind == OutreachKind.Other ? $"{start}\n\n{me.Trim()}\n\n{shown}\n\n{end}" : $"{start} {asks}{shown}\n\n{me.Trim()}\n\n{end}";
        return new Outreach(ad.Id, kind, language, subject, body, to.Fingerprint, cv);
    }

    sealed record Field(Regex Title, string SubjectSv, string Swedish, string SubjectEn, string English);
    static Regex Words(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // What to ask for, by the title of the job they have. The first that matches.
    static readonly Field[] Fields =
    [
        new(Words(@"test|\bqa\b|quality|verifi|validation"), "inom test", "inom programmering eller test", "in testing", "in programming or testing"),
        new(Words(@"(it|cyber|informations?|nätverks)-?säkerhet|säkerhetsanaly|dataskydd|secur|cyber|\bsoc\b"), "inom IT-säkerhet", "inom programmering eller IT-säkerhet", "in IT security", "in programming or IT security"),
        new(Words(@"embedded|inbyggd|firmware|elektroni|electronic|hårdvar|hardware|\bplc\b|automation(?!.*(uipath|\brpa\b|power automate))|styrsystem|me[ck]h?atron|robot|sensor|\basic\b|\bfpga\b"), "inom inbyggda system", "inom programmering, gärna inbyggda system", "in embedded systems", "in programming, ideally embedded systems"),
        new(Words(@"\butvecklare\b|(system|mjukvaru|program|app|webb|web|front-?end|back-?end|full-?stack|java|\.net|python|spel|integrations?|c\+\+)-?\w*utveckl|uipath|develop|programmer|software|mjukvaru|front-?end|back-?end|full-?stack"), "som utvecklare", "som utvecklare", "as a developer", "as a developer"),
        new(Words(@"\bdata(?![ -]?(cent|bas|hall))|\bbi\b|analy"), "inom data", "inom programmering eller data", "in data", "in programming or data"),
        new(Words(@"support|tekniker|technician|service ?desk|help ?desk|drift|infrastru|nätverk|network|linux|windows|administrat|devops|plattform|platform|cloud|moln|microsoft|m365|data ?cent|datahall"), "inom IT", "inom programmering, drift eller support", "in IT", "in programming, operations or support"),
        new(Words(@"\bai\b|\bml\b|machine learning"), "som utvecklare", "som utvecklare", "as a developer", "as a developer"),
    ];
    static readonly Field AnyField = new(Words(""), "inom IT", "inom programmering eller något närliggande", "in IT", "in programming or something close to it");

    static readonly Regex Agency = Words(@"konsult|consult|rekryt|recruit|bemann|staffing|personal|talent|\bsearch\b|kompetens|\bpeople\b|\bhr\b|academic work|interim");

    // "Vi tar inte emot ansökningar via mejl": then no CV in the email.
    static readonly Regex NotByEmail = new(
        @"\b(inte|ej|not|cannot|can't|unable)\b[^.\n]{0,80}\b(e-?post|e-?mail|mejl|mail)\b|\b(e-?post|e-?mail|mejl|mail)\b[^.\n]{0,60}\b(inte|ej|not)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool Has(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\d]){Regex.Escape(word)}(?![\p{{L}}\d+#])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"support" starts a word in "IT-supporttekniker".</summary>
    static bool Starts(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\d]){Regex.Escape(word)}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string And(List<string> words, string and) =>
        words.Count == 1 ? words[0] : $"{string.Join(", ", words.SkipLast(1))} {and} {words[^1]}";
}
