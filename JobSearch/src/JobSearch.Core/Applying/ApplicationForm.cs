using System.Globalization;
using System.Text.RegularExpressions;
using JobSearch.Core.People;
using JobSearch.Core.Storage;

namespace JobSearch.Core.Applying;

public enum AskKind { YesNo, Choice, Choices, Text, Number, Date, Other }

/// <summary>One of the company's own questions on its form.</summary>
/// <param name="First">The rest of the form is locked until this one is answered.</param>
/// <param name="Long">A big text box.</param>
public sealed record Question(string Id, string Title, string Text, AskKind Kind, bool Required, bool First, bool Long, List<string> Options)
{
    static readonly Regex Why = Words(@"varför|motivera|why |what (made|makes|interests|attracts|motivates)|vad (lockar|intresserar|motiverar)|tell us (about|why)|beskriv kort varför|berätta");

    /// <summary>The same question on another form has the same key, so I only answer it once. "Why us?" is a new one every time.</summary>
    public string Key(string adId) => string.Join("|", Kind, Plain(Title + " " + Text), string.Join(";", Options.Select(Plain))) + (Kind == AskKind.Text && Why.IsMatch(Title) ? "|" + adId : "");

    /// <summary>Yes or no, also when it's made as a list with those two.</summary>
    public bool IsYesNo => Kind == AskKind.YesNo || Kind == AskKind.Choice && Options.Count == 2 && Options.Any(IsYes) && Options.Any(IsNo);

    /// <summary>How the form wants my "yes" or "no": as it is, or the words of the option.</summary>
    public string Say(string answer) => Kind == AskKind.Choice && IsYesNo && answer is "yes" or "no" ? Options.First(answer == "yes" ? IsYes : IsNo) : answer;

    static bool IsYes(string o) => Plain(o) is "yes" or "ja";
    static bool IsNo(string o) => Plain(o) is "no" or "nej";

    /// <summary>The language the company asks in, so a word from me is in the same one.</summary>
    public bool InSwedish => Swedish.IsMatch(Title);
    static readonly Regex Swedish = Words(@"[åäö]|\b(du|och|har|kan|din|ditt|vilken|vilket)\b");

    internal static string Plain(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}+#]+", " ").Trim();
    internal static Regex Words(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

/// <summary>What a form asks for.</summary>
/// <param name="RobotCheck">It checks if a program fills it in. Then I send it myself.</param>
/// <param name="Unknown">What has to be filled in and isn't a question I can answer once.</param>
public sealed record FormShape(bool Open, bool RobotCheck, bool Letter, List<Question> Questions, List<string> Unknown, string Title = "")
{
    /// <summary>A program may fill it in and send it.</summary>
    public bool CanGo => Open && !RobotCheck && Unknown.Count == 0 && !Questions.Any(q => q.Required && q.Kind == AskKind.Other);
}

/// <summary>Where the application form for a job is. Only for companies that use Teamtailor, about a third of all.</summary>
public static partial class FormAddress
{
    [GeneratedRegex(@"^((?:https://[^/]+|http://localhost:\d+)/(?:[a-z]{2}(?:-[A-Za-z]{2})?/)?jobs/\d+[^/?#]*)(?:/applications/new)?/?(?:\?(?:.*&)?(promotion=[^&#]+))?")]
    private static partial Regex Job { get; }

    public static string? Of(SavedAd ad) => Job.Match(ad.ApplyLink ?? ad.Link) is { Success: true } m
        // The promotion says which site I found the job on, so the company still sees that.
        ? m.Groups[1].Value + "/applications/new" + (m.Groups[2].Success ? "?" + m.Groups[2].Value : "") : null;
}

/// <summary>A question many companies ask in their own words. I answer it once, for all of them.</summary>
/// <param name="Kind">Yes or no, or a day.</param>
/// <param name="OnlyYes">My yes counts everywhere. After a no I'm asked for each job, because it can be yes for that one.</param>
public sealed record Topic(string Name, string Question, Regex Words, Regex? Not = null, AskKind Kind = AskKind.YesNo, bool OnlyYes = false)
{
    public string Key => "topic:" + Name;
    bool Fits(string text) => Words.IsMatch(text) && Not?.IsMatch(text) != true;

    static readonly Regex Skill = Core.Applying.Question.Words(@"flytande|behärskar|goda kunskaper|kunskaper i|talar|obehindrat|tal och skrift|tal & skrift|svensktalande|fluent|proficient|speak|written and spoken|spoken and written|understand|förstår");
    static readonly Regex Swedish = Core.Applying.Question.Words(@"svenska\b|svensktalande|\bswedish\b"), English = Core.Applying.Question.Words(@"engelska\b|\benglish\b");
    static readonly Regex OtherLanguage = Core.Applying.Question.Words(@"finska|finnish|tyska|german|franska|french|spanska|spanish|arabiska|arabic");

    static readonly Topic SpeaksSwedish = new("swedish", "Are you fluent in Swedish, spoken and written?", Swedish);
    static readonly Topic SpeaksEnglish = new("english", "Are you fluent in English, spoken and written?", English);

    public static readonly Topic WorksThere = new("there", "Do you already work at the company you're applying to?",
        Core.Applying.Question.Words(@"(jobbar|arbetar) du (redan )?(på|hos)|är du (redan )?anställd (på|hos|av|i)|do you (currently |already )?work (at|for)|are you (currently |already )?(employed|an employee)"));

    static readonly Topic Citizen = new("citizen", "Are you a Swedish citizen?", Core.Applying.Question.Words(@"\bsvensk\w* medborg|\bswedish citizen"), Core.Applying.Question.Words(@"\beller\b|\bor\b|dubbel|dual"));

    static Topic Near(string name, string city, string words) => new("near-" + name, $"Do you live in {city}, or close enough to travel there every day?",
        Core.Applying.Question.Words($@"\b(bor|bosatt|live|living|based|located|resid\w+|commuting distance)\b.*\b({words})"),
        Core.Applying.Question.Words(@"villig|willing|able|open to|kan du|can you|could you|flytta|relocat|\bmov(e|ing)\b|planer|plan to|office|kontor"));
    static readonly Topic[] NearTo = [Near("stockholm", "Stockholm", "stockholm"), Near("goteborg", "Göteborg", "göteborg|gothenburg")];

    static readonly Topic Office = new("office", "Can you work from the company's office most days, wherever in Sweden it is?",
        Core.Applying.Question.Words(@"(?=.*(\boffice\b|\bkontoret?\b|\bon-?site\b|\bpå plats\b)).*(\bable to\b|\bcan you\b|\bare you (ok|okay|comfortable|open|willing|happy)\b|\bwork for you\b|\bokej\b|\bmöjlighet\b|\bfungerar det\b|\bkan du\b)"),
        Core.Applying.Question.Words(@"svenska|swedish|engelska|english|office 365|microsoft|\bon-?call\b|\bjour|\bres(a|or)\b|travel|\bnatt|night|helg|weekend|kund|customer|client|abroad|utomlands|köpenhamn|copenhagen|oslo|helsin|berlin|london|danmark|denmark|norge|norway|finland|german|tyskland"), OnlyYes: true);

    static readonly Topic Starts = new("start", "From which day can you start a new job?",
        Core.Applying.Question.Words(@"\bnär (är du tillgänglig|kan du (börja|starta|tillträda))|\bwhen (can|could|would|are) you\b.{0,30}\b(start|begin|available|join)|\bstart(ing)? date\b|\bstartdatum\b|\btillträdesdatum\b"),
        Core.Applying.Question.Words(@"uppsägning|notice|varför|why"), AskKind.Date);

    // My yes in a list: "I'm a Swedish citizen", or "Fluent". Not when two of them could be it.
    static readonly Regex ByCitizenship = Core.Applying.Question.Words(@"\bswedish citizen|\bsvensk\w* medborg|\b(through|genom) (\w+ )?(citizenship|medborgarskap)|^\W*(swedish|svensk\w?)\W*$");
    static readonly Regex Fluent = Core.Applying.Question.Words(@"^\W*(flytande|fluent)\b"), No = Core.Applying.Question.Words(@"\b(not|no|non|inte|ej|icke)\b");
    static readonly Regex HowMany = Core.Applying.Question.Words(@"\b(endast|enbart|bara|only|dubbelt?|dual|flera|både|both|samt)\b");
    static readonly Regex Papers = Core.Applying.Question.Words(@"medborg|citizen|\bvisa\b|\bvisum\b|right to work|rätt att arbeta|work permit|arbetstillstånd");
    static readonly Regex AsksYesOrNo = Core.Applying.Question.Words(@"^\W*(är|har|kan|talar|pratar|behärskar|do|are|can) [^?]{0,80}\?\W*$");

    /// <summary>
    /// The option in a list that says the same as my yes, or null when it isn't clear which one that is. "Only Swedish" says
    /// more than I have: that I have no other citizenship.
    /// </summary>
    public string? Option(Question q) => q.Options.Any(HowMany.IsMatch) ? null :
        q.Options.Where(o => (this == Citizen ? ByCitizenship : Fluent).IsMatch(o) && !No.IsMatch(o)).Take(2).ToList() is [var one] ? one : null;

    /// <summary>The language, when that's all an option says.</summary>
    public static Topic? Language(string option) => Core.Applying.Question.Plain(option) switch
    {
        "svenska" or "swedish" => SpeaksSwedish,
        "engelska" or "english" => SpeaksEnglish,
        _ => null,
    };

    /// <summary>The words are narrow on purpose: a question that isn't recognised is asked, a wrong match would be a wrong answer.</summary>
    public static readonly Topic[] All =
    [
        new("visa", "Do you need a visa or a work permit to work in Sweden?", Core.Applying.Question.Words(@"\b(need|require|behöver)\b.{0,60}\b(visa|sponsor\w*|permit|visum|\w*tillstånd)"),
            Core.Applying.Question.Words(@"\bwithout\b|\butan\b|right to work|rätt att arbeta")),
        Citizen,
        new("permit", "Are you allowed to work in Sweden?",
            Core.Applying.Question.Words(@"\b(har du|do you( currently)? have|are you|have you)\b.{0,50}(arbetstillstånd|rätt att arbeta|work permit|right to work|(authori[sz]ed|eligible|allowed|entitled) to work).*\b(sweden|sverige)|\b(sweden|sverige)\b.*(right to work|rätt att arbeta)")),
        new("sweden", "Do you live in Sweden?", Core.Applying.Question.Words(@"\bbo(r|satt)\b.{0,30}\bi sverige|\b(live|living|based|located|resid\w+)( \w+)? in sweden"), Core.Applying.Question.Words(@"\beller\b|\bor\b|villig|willing|open to")),
        new("licence", "Do you have a driving licence?", Core.Applying.Question.Words(@"körkort|driv(er'?s?|ing) licen[cs]e"), Core.Applying.Question.Words(@"\b[c-e]e?-?(kort|körkort|behörighet)|truck|egen bil|own car")),
        SpeaksSwedish, SpeaksEnglish, WorksThere, .. NearTo, Office, Starts,
    ];

    /// <summary>What the company is called, by its ad and its web address: "karriar.skandia.se" is Skandia.</summary>
    static IEnumerable<string> Names(string? employer, string url) =>
        new[] { SendPlan.Company(employer) }.Concat(new Uri(url).Host.Split('.').SkipLast(1)).Select(n => n.ToLowerInvariant())
            .Where(n => n.Length > 2 && n is not ("www" or "teamtailor" or "karriar" or "karriär" or "career" or "careers" or "jobb" or "jobs" or "job" or "work" or "join"));

    /// <summary>The topics this question is about.</summary>
    public static List<Topic> Of(Question q, string? employer, string url)
    {
        var text = $"{q.Title} {q.Text}";
        // Swedish and English in one question is a yes only when both are. "Swedish or English": the first yes is enough, so ask me instead of guessing.
        var spoken = Skill.IsMatch(text) && !OtherLanguage.IsMatch(text) ? new[] { SpeaksSwedish, SpeaksEnglish }.Where(t => t.Words.IsMatch(text)).ToList() : [];
        if (spoken.Count == 2 && Core.Applying.Question.Words(@"\beller\b|\bor\b").IsMatch(text)) spoken = [];
        if (!q.IsYesNo) return q.Kind switch
        {
            AskKind.Text or AskKind.Date when Starts.Fits(text) => [Starts],
            AskKind.Text when AsksYesOrNo.IsMatch(q.Title) => spoken,
            AskKind.Choice when spoken.Count == 1 && spoken[0].Option(q) is not null => spoken,
            AskKind.Choice when Papers.IsMatch(text) && Citizen.Option(q) is not null => [Citizen],
            AskKind.Choices when q.Options.Count > 0 && q.Options.All(o => Language(o) is not null) => [SpeaksSwedish, SpeaksEnglish],
            _ => [],
        };
        // The company's own name has to be in it: "do you work at a startup today?" is about something else.
        if (WorksThere.Words.IsMatch(text))
        {
            var said = Core.Applying.Question.Plain(text).Split(' ').ToHashSet();
            return Names(employer, url).Any(said.Contains) ? [WorksThere] : [];
        }
        if (spoken.Count > 0) return spoken;
        // Some write the question under a short heading, and some write why they ask under the question.
        var asked = q.Title.Contains('?') || !q.Text.Contains('?') ? q.Title : q.Text;
        if (NearTo.FirstOrDefault(t => t.Fits(asked)) is { } near) return [near];
        return All.Where(t => t != SpeaksSwedish && t != SpeaksEnglish && t != WorksThere && t != Starts && !NearTo.Contains(t) && t.Fits(text)).Take(1).ToList();
    }
}

/// <summary>Finds my answer to a question, from what I've answered before or from my details. Null when I have to answer it.</summary>
public sealed class MyAnswers(IReadOnlyDictionary<string, string> saved, Profile me, DateTime now)
{
    static readonly Regex LinkedIn = Question.Words(@"linkedin");
    // "Git och GitHub" asks what I know, "Länk till GitHub" asks for my page.
    static readonly Regex GitHub = Question.Words(@"^\W*((din|your) )?git ?hub\W*$|\b(link|länk|url|profil|profile|konto|account)\b.*\bgit ?hub\b|\bgit ?hub\b.*\b(link|länk|url|profil|profile|konto|account)\b");
    static readonly Regex Salary = Question.Words(@"löneanspråk|lönekrav|önska\w* (månads)?lön|löneförvänt|salary (expect|requirement|wish|claim)|(expected|desired)( \w+){0,3} salary|compensation expect");
    static readonly Regex Address = Question.Words(@"\b(bostads|hem)adress|\b(home|street|postal) address|^\W*((din|your) )?add?ress\W*$");
    static readonly Regex FoundIt = Question.Words(@"\b(hur|var) (fick|såg|hittade|hörde|fann) du\b|\b(how|where) did you (hear|see|find|learn|discover)\b");
    static readonly Regex JobCentre = Question.Words(@"arbetsförmedlingen|platsbanken"), OwnPage = Question.Words(@"\b(web ?site|webbplats|webbsida|karriärsida|careers? (site|page))\b|hemsida\b|^\s*[\w-]+\.(se|com|io|nu|eu|net)\s*$");

    public string? To(Question q, string adId, string? employer, string url)
    {
        if (saved.GetValueOrDefault(q.Key(adId)) is { Length: > 0 } exact) return q.Say(exact);
        if (FromMe(q, adId) is { } known) return known;
        var topics = Topic.Of(q, employer, url);
        if (topics.Count == 0 || topics.Any(t => !saved.ContainsKey(t.Key))) return null;
        if (topics[0].Kind == AskKind.Date) return Day(saved[topics[0].Key], q);
        if (q.Kind == AskKind.Choices) return Empty(string.Join("\n", q.Options.Where(o => saved[Topic.Language(o)!.Key] == "yes")));
        var yes = topics.All(t => saved[t.Key] == "yes");
        if (q.IsYesNo && (yes || !topics[0].OnlyYes)) return q.Say(yes ? "yes" : "no");
        // In a list or a text box only a yes is clear. A no needs my own words.
        return !yes ? null : q.Kind == AskKind.Choice ? topics[0].Option(q) : q.InSwedish ? "Ja" : "Yes";
    }

    /// <summary>What's in my details, or what the app knows by itself.</summary>
    string? FromMe(Question q, string adId)
    {
        if (q.Kind is AskKind.Choice or AskKind.Choices && FoundIt.IsMatch(q.Title))
        {
            // The app found the ad, so it knows where: at Arbetsförmedlingen, or on the company's own page.
            var place = adId.All(char.IsDigit) ? JobCentre : adId.StartsWith("teamtailor:") ? OwnPage : null;
            return place is not null && q.Options.Where(o => place.IsMatch(o)).Take(2).ToList() is [var one] ? one : null;
        }
        if (q.Kind is not (AskKind.Text or AskKind.Number)) return null;
        var text = $"{q.Title} {q.Text}";
        if (Salary.IsMatch(text)) return Empty(q.Kind == AskKind.Number ? Regex.Match(Regex.Replace(me.SalaryWish, @"(?<=\d)[\s.,](?=\d{3})", ""), @"\d{4,6}").Value : me.SalaryWish);
        if (q.Kind == AskKind.Number) return null;
        if (LinkedIn.IsMatch(text)) return Empty(me.LinkedIn);
        if (GitHub.IsMatch(q.Title)) return Empty(me.GitHub);
        // Where I live is only for a form that can't be sent without it.
        return q.Required && (q.Id == "address" || Address.IsMatch(q.Title))
            && Empty(me.Address) is { } street && Empty(me.PostalCode) is { } code && Empty(me.City) is { } city ? $"{street}, {code} {city}" : null;
    }

    /// <summary>The day I can start. A day that has passed means now.</summary>
    string? Day(string saved, Question q)
    {
        if (!DateTime.TryParseExact(saved, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
        if (q.Kind == AskKind.Date) return (day > now.Date ? day : now.Date.AddDays(1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (day <= now.Date) return q.InSwedish ? "Omgående" : "Immediately";
        return day.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo(q.InSwedish ? "sv-SE" : "en-GB"));
    }

    static string? Empty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
