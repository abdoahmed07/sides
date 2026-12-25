using System.Globalization;
using System.Text.RegularExpressions;
using Agenda.Core;

namespace Jarvis.Core;

public enum DayPart { Morning, Afternoon, Evening }

/// <summary>How I study. It lives in a note I can read and change: ~/.jarvis/study.md.</summary>
public sealed record StudyHabits
{
    /// <summary>Null when it varies.</summary>
    public DayPart? Best { get; init; }
    /// <summary>Minutes in one go.</summary>
    public int Block { get; init; } = 45;
    /// <summary>The most in one day.</summary>
    public double Hours { get; init; } = 2;
    public IReadOnlyList<DayOfWeek> Off { get; init; } = [];
    /// <summary>One of StudyWords.Ways.</summary>
    public string Helps { get; init; } = "exercises";

    public static StudyHabits? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        string Get(string name) => Regex.Match(text, $@"^\s*-\s*{name}:[ \t]*(.*?)[ \t\r]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
        var usual = new StudyHabits();
        return new()
        {
            Best = StudyWords.Part(Get("Best time")),
            Block = StudyWords.Minutes(Get("One block")) ?? usual.Block,
            Hours = StudyWords.Hours(Get("A day")) ?? usual.Hours,
            Off = StudyWords.Days(Get("Days off")) ?? [],
            Helps = StudyWords.Way(Get("What helps most")) ?? usual.Helps,
        };
    }

    public void Save(string path, IReadOnlyList<string> seen) => File.WriteAllText(path, $"""
        # How I study

        Change a line here and Jarvis follows it the next time it plans.

        - Best time: {Best?.ToString().ToLowerInvariant() ?? "it varies"}
        - One block: {Block} minutes
        - A day: {Hours.ToString("0.#", CultureInfo.InvariantCulture)} hours
        - Days off: {(Off.Count == 0 ? "none" : string.Join(", ", Off))}
        - What helps most: {Helps}

        ## What Jarvis has seen

        {(seen.Count == 0 ? "Nothing yet. It learns from the taps after each block." : string.Join("\n", seen.Select(s => "- " + s)))}

        """);
}

/// <summary>Reads my answers about studying, in English and Swedish.</summary>
public static partial class StudyWords
{
    public static readonly string[] Ways = ["old exams", "exercises", "notes", "questions"];

    public static DayPart? Part(string s) =>
        Evening().IsMatch(s) ? DayPart.Evening : Afternoon().IsMatch(s) ? DayPart.Afternoon : Morning().IsMatch(s) ? DayPart.Morning : null;

    public static bool Varies(string s) => AnyTime().IsMatch(s);

    /// <summary>How long one block is, between 10 minutes and 2 hours.</summary>
    public static int? Minutes(string s) => Hour().IsMatch(s) && Hours(s) is { } h ? Between((int)Math.Round(h * 60)) : Number(s) is { } n ? Between((int)Math.Round(n)) : null;
    static int? Between(int m) => m is >= 10 and <= 120 ? m : null;

    /// <summary>How much in a day, from half an hour to 12 hours.</summary>
    public static double? Hours(string s)
    {
        if (HalfHour().IsMatch(s)) return .5;
        var n = Number(s) ?? (OneHour().IsMatch(s) ? 1 : null);
        if (n is null) return null;
        if (AndHalf().IsMatch(s)) n += .5;
        if (MinutesWord().IsMatch(s)) n /= 60;
        return n is >= .5 and <= 12 ? n : null;
    }

    static double? Number(string s) =>
        Digits().Match(s) is { Success: true } d ? double.Parse(d.Value.Replace(',', '.'), CultureInfo.InvariantCulture)
        : Array.FindIndex(Words, w => Regex.IsMatch(s, $@"\b(?:{w})\b", RegexOptions.IgnoreCase)) is >= 0 and var i ? i + 1 : null;
    static readonly string[] Words = ["one|en|ett", "two|två", "three|tre", "four|fyra", "five|fem", "six|sex", "seven|sju", "eight|åtta"];

    /// <summary>The days in the text. Empty for "none", null when it says nothing about days.</summary>
    public static List<DayOfWeek>? Days(string s)
    {
        var found = new List<DayOfWeek>();
        foreach (var (pattern, days) in Names) if (Regex.IsMatch(s, $@"\b(?:{pattern})\w*", RegexOptions.IgnoreCase)) found.AddRange(days);
        return found.Count > 0 ? [.. found.Distinct().OrderBy(d => ((int)d + 6) % 7)] : NoDays().IsMatch(s) ? [] : null;
    }
    static readonly (string, DayOfWeek[])[] Names =
    [
        ("mon(?:day)?|mån(?:dag)?", [DayOfWeek.Monday]), ("tue(?:sday)?|tis(?:dag)?", [DayOfWeek.Tuesday]), ("wed(?:nesday)?|ons(?:dag)?", [DayOfWeek.Wednesday]),
        ("thu(?:rsday)?|tors(?:dag)?", [DayOfWeek.Thursday]), ("fri(?:day)?|fre(?:dag)?", [DayOfWeek.Friday]), ("sat(?:urday)?|lör(?:dag)?", [DayOfWeek.Saturday]),
        ("sun(?:day)?|sön(?:dag)?", [DayOfWeek.Sunday]), ("weekend|wknd|helg", [DayOfWeek.Saturday, DayOfWeek.Sunday]),
    ];

    public static string? Way(string s) =>
        Exams().IsMatch(s) ? Ways[0] : Tasks().IsMatch(s) ? Ways[1] : Asked().IsMatch(s) ? Ways[3] : Reading().IsMatch(s) ? Ways[2] : null;

    /// <summary>0 hardly started, 1 some of it, 2 most of it.</summary>
    public static int? Level(string s) =>
        Percent().Match(s) is { Success: true } p ? int.Parse(p.Groups[1].Value) switch { < 20 => 0, < 70 => 1, _ => 2 }
        : NotAll().IsMatch(s) ? 1 : Nothing().IsMatch(s) ? 0 : Most().IsMatch(s) ? 2 : Some().IsMatch(s) ? 1 : null;

    /// <summary>"I'm done" is done, and "only half" is half.</summary>
    public static string? Finished(string s) => AllDone().IsMatch(s) ? "done" : HalfDone().IsMatch(s) ? "half" : null;

    /// <summary>"Did you know it?" 2 is yes, 1 almost, 0 no. Null when I say something else.</summary>
    public static int? Knew(string s) => Kinda().IsMatch(s) ? 1 : Didnt().IsMatch(s) ? 0 : Did().IsMatch(s) ? 2 : null;

    /// <summary>"Sorting, graphs and trees" as three parts, at most 15.</summary>
    public static List<string> Parts(string s) =>
        [.. Split().Split(s).Select(p => p.Trim(' ', '.', '-', '•', '*', ':')).Where(p => p.Length is > 1 and < 80 && !Unsure().IsMatch(p)).Select(p => char.ToUpper(p[0]) + p[1..]).Distinct(StringComparer.OrdinalIgnoreCase).Take(15)];

    const RegexOptions I = RegexOptions.IgnoreCase;
    [GeneratedRegex(@"^(?:ok(?:ay)? )?(?:i'?m |i am |jag är )?(?:all )?(?:done|finished|klar|färdig)(?: now| nu)?[.!]*$", I)] private static partial Regex AllDone();
    [GeneratedRegex(@"^(?:i )?(?:only |just )?(?:did |got )?(?:about |like )?(?:half|hälften)(?: of it| done)?[.!]*$", I)] private static partial Regex HalfDone();
    [GeneratedRegex(@"^(?:almost|kinda|kind of|sorta|sort of|half|partly|nearly|close|a (?:bit|little)|some(?:what| of it)?|not (?:quite|fully|all)|nästan|typ|lite|halvt|delvis|sådär)\b", I)] private static partial Regex Kinda();
    [GeneratedRegex(@"^(?:n|no|nope|nah|not (?:really|at all)|(?:i )?(?:didn'?t|don'?t|forgot)|idk|dunno|wrong|nej|nä|inte|glömde|fel)\b", I)] private static partial Regex Didnt();
    [GeneratedRegex(@"^(?:y|ye|yes+|yea|yeah|ya|yh|yep|yup|i (?:did|knew)|knew|correct|right|easy|of course|ofc|ja|japp|jo|jadå|jag (?:visste|kunde)|rätt|lätt)\b", I)] private static partial Regex Did();
    /// <summary>A question that isn't worth asking.</summary>
    [GeneratedRegex(@"^(?:bad|dumb|stupid|weird|dålig|dum)\b", I)] public static partial Regex Bad();
    [GeneratedRegex(@"(\d{1,3})\s*(?:%|percent|procent)", I)] private static partial Regex Percent();
    [GeneratedRegex(@"\b(?:not (?:quite |nearly )?(?:all|everything|most)|inte (?:allt|hela|det mesta))\b", I)] private static partial Regex NotAll();
    [GeneratedRegex(@"\b(?:don'?t know|not sure|idk|dunno|no idea|vet inte|ingen aning)\b", I)] private static partial Regex Unsure();
    [GeneratedRegex(@"\b(?:evenings?|nights?|late|after (?:work|dinner)|kväll\w*|natt\w*|sent|efter (?:jobbet|maten|middagen))\b", I)] private static partial Regex Evening();
    [GeneratedRegex(@"\b(?:afternoons?|mid-?day|lunch|after (?:school|class|lectures?)|eftermiddag\w*|efter (?:skolan|lektionen|föreläsningen))\b", I)] private static partial Regex Afternoon();
    [GeneratedRegex(@"\b(?:mornings?|early|morgon\w*|förmiddag\w*|tidigt)\b", I)] private static partial Regex Morning();
    [GeneratedRegex(@"\b(?:varies|vary|depends|any ?time|whenever|whatever|doesn'?t matter|don'?t (?:know|care|mind)|idk|idc|dunno|no idea|not sure|varierar|beror|när som helst|vet inte|ingen aning|spelar ingen roll)\b", I)] private static partial Regex AnyTime();
    [GeneratedRegex(@"(?<![a-zåäö])(?:hours?|hrs?|timm\w*|tim|h)\b", I)] private static partial Regex Hour();
    [GeneratedRegex(@"\b(?:half an (?:hour|hr)|(?<!and a )half hour|halvtimme)\b", I)] private static partial Regex HalfHour();
    [GeneratedRegex(@"\b(?:an? (?:hour|hr)|en timme)\b", I)] private static partial Regex OneHour();
    [GeneratedRegex(@"\b(?:and a half|och en halv)\b", I)] private static partial Regex AndHalf();
    [GeneratedRegex(@"(?<![a-zåäö])(?:min|mins|minutes?|minuter|m)\b", I)] private static partial Regex MinutesWord();
    [GeneratedRegex(@"\d+(?:[.,]\d+)?")] private static partial Regex Digits();
    [GeneratedRegex(@"\b(?:none|no|nope|nah|nothing|not (?:really|any)|every ?day|nej|nä|ingen|inga|varje dag|alla dagar|inte direkt)\b", I)] private static partial Regex NoDays();
    [GeneratedRegex(@"\b(?:exams?|papers?|tent\w*|gamla)\b", I)] private static partial Regex Exams();
    [GeneratedRegex(@"\b(?:exercises?|problems?|tasks?|doing|uppgift\w*|övning\w*|räkna)\b", I)] private static partial Regex Tasks();
    [GeneratedRegex(@"\b(?:questions?|quiz\w*|ask\w*|flash ?cards?|anki|frågor|förhör\w*)\b", I)] private static partial Regex Asked();
    [GeneratedRegex(@"\b(?:notes?|read\w*|writ\w*|summar\w*|slides?|lectures?|video\w*|youtube|watch\w*|föreläsning\w*|anteckn\w*|läs\w*|skriv\w*|sammanfatt\w*)\b", I)] private static partial Regex Reading();
    [GeneratedRegex(@"\b(?:hardly|barely|nothing|nthn|none|haven'?t|not (?:(?:that |so |very |really )?much|a lot|good|started|at all|really)|don'?t know (?:anything|much|any)|zero|knappt|inget|ingenting|inte (?:börjat|(?:så )?(?:jätte)?mycket)|noll)\b", I)] private static partial Regex Nothing();
    [GeneratedRegex(@"\b(?:most|mostly|almost|nearly|all|everything|a lot|pretty (?:much|good|well)|det mesta|nästan|allt|mycket)\b", I)] private static partial Regex Most();
    [GeneratedRegex(@"\b(?:some|half|bits?|a little|basics|ok(?:ay)?|idk|dunno|don'?t know|not sure|lite|hälften|en del|halva|grunderna|vet inte)\b", I)] private static partial Regex Some();
    [GeneratedRegex(@"\s*(?:[,;\n]|(?<!\d)\.\s|\s+(?:and|och|samt)\s+)\s*", I)] private static partial Regex Split();
}

/// <summary>An exam I study for. Level is what I knew when I started: 0 hardly anything, 1 some of it, 2 most of it.</summary>
public sealed record StudyExam(string Key, string Name, DateTime Start, DateTime End, int Level, IReadOnlyList<string> Parts)
{
    public DateOnly Day => DateOnly.FromDateTime(Start);
    public bool AllDay => End - Start >= TimeSpan.FromHours(20);
    /// <summary>Minutes to get ready, by a rule of thumb. It's for sharing the time between exams and for seeing when it gets tight.</summary>
    public int Need => Level switch { 0 => 36 * 60, 1 => 22 * 60, _ => 10 * 60 };
}

/// <summary>One stretch of studying. Kind is learn, practice, exam or repeat. State is planned, on, done, half or missed, and open when I never said how it went.</summary>
public sealed record StudyBlock(long Id, string Exam, DateTime Start, int Minutes, string Kind, string? Part, string State = "planned", DateTime? Began = null)
{
    public DateTime End => Start.AddMinutes(Minutes);
    public DateOnly Day => DateOnly.FromDateTime(Start);
    public bool Answered => State is "done" or "half" or "missed";
    /// <summary>The minutes that count.</summary>
    public double Credit => State switch { "done" => Minutes, "half" => Minutes / 2.0, _ => 0 };
}

/// <summary>What my taps have shown: when it works best, and how long I can keep going.</summary>
public sealed record StudySeen(IReadOnlyList<DayPart> Order, int Block, IReadOnlyList<string> Lines)
{
    public static StudySeen From(StudyHabits habits, IEnumerable<StudyBlock> blocks)
    {
        var answered = blocks.Where(b => b.Answered).OrderBy(b => b.Start).ToList();
        var lines = new List<string>();

        // My own answer counts as four blocks, so it takes a few real ones to change it.
        double Score(DayPart p)
        {
            var there = answered.Where(b => StudyPlan.PartOf(b.Start) == p).TakeLast(20).ToList();
            return (4 * (habits.Best is null ? .6 : habits.Best == p ? .8 : .5) + there.Sum(b => b.Credit / b.Minutes)) / (4 + there.Count);
        }
        var usual = habits.Best is { } best ? Enum.GetValues<DayPart>().OrderBy(p => Math.Abs(p - best)) : new[] { DayPart.Afternoon, DayPart.Morning, DayPart.Evening }.AsEnumerable();
        var order = usual.OrderByDescending(p => Math.Round(Score(p), 3)).ToList();
        foreach (var p in order)
        {
            var there = answered.Where(b => StudyPlan.PartOf(b.Start) == p).TakeLast(20).ToList();
            if (there.Count > 0) lines.Add($"{p}: {there.Count(b => b.State == "done")} of {there.Count} blocks done{(there.Count(b => b.State == "half") is > 0 and var half ? $", {half} half" : "")}.");
        }
        if (habits.Best is { } said && order[0] != said) lines.Add($"The {order[0].ToString().ToLowerInvariant()} works better for you than the {said.ToString().ToLowerInvariant()}, so that's where I plan first now.");

        var block = habits.Block;
        var last = answered.Where(b => b.Minutes == habits.Block).TakeLast(6).ToList();
        if (last.Count >= 5 && last.Count(b => b.State == "half") >= 4 && habits.Block > 25)
        {
            block = habits.Block > 45 ? 45 : 25;
            lines.Add($"{last.Count(b => b.State == "half")} of your last {last.Count} blocks were half done, so they're {block} minutes now instead of {habits.Block}.");
        }
        return new(order, block, lines);
    }
}

/// <summary>
/// Makes the plan with plain rules: how much is left for each exam, how many days there are, and when I'm free.
/// Only today's blocks are saved. The days after are worked out again every time, so a missed block moves by itself.
/// </summary>
public static class StudyPlan
{
    static readonly Dictionary<DayPart, (TimeOnly From, TimeOnly To)> Windows = new()
    {
        [DayPart.Morning] = (new(9, 0), new(12, 15)), [DayPart.Afternoon] = (new(13, 0), new(17, 30)), [DayPart.Evening] = (new(18, 0), new(22, 0)),
    };

    public static DayPart PartOf(DateTime at) => at.Hour < 12 ? DayPart.Morning : at.Hour < 17 ? DayPart.Afternoon : DayPart.Evening;

    public static int Break(int block) => block <= 30 ? 5 : block <= 60 ? 15 : 20;

    /// <summary>The blocks from now on, day by day, as if everything planned gets done.</summary>
    /// <param name="before">Everything answered so far, and today's blocks.</param>
    public static List<StudyBlock> Make(DateTime now, DateOnly last, StudyHabits habits, IReadOnlyList<StudyExam> exams, IReadOnlyList<EventItem> events, IReadOnlyList<StudyBlock> before)
    {
        var seen = StudySeen.From(habits, before);
        var made = new List<StudyBlock>();
        var today = DateOnly.FromDateTime(now);
        for (var day = today; day <= last; day = day.AddDays(1))
        {
            var done = before.Where(b => b.State is not ("missed" or "open")).Concat(made).Select(b => b.State == "half" ? b : b with { State = "done" }).ToList();
            made.AddRange(OneDay(day, now, habits, seen, exams, events, done, done.Where(b => b.Day == day).Sum(b => b.Minutes)));
        }
        return made;
    }

    static List<StudyBlock> OneDay(DateOnly day, DateTime now, StudyHabits habits, StudySeen seen, IReadOnlyList<StudyExam> exams, IReadOnlyList<EventItem> events, List<StudyBlock> done, int used)
    {
        var ahead = exams.Where(e => e.Day > day).ToList();
        if (ahead.Count == 0) return [];
        var tomorrow = ahead.Where(e => e.Day == day.AddDays(1)).ToList();
        if (habits.Off.Contains(day.DayOfWeek) && tomorrow.Count == 0) return [];

        // On the day of an exam I'm done after it, unless the next one is close.
        var from = day == DateOnly.FromDateTime(now) ? now : day.ToDateTime(default);
        var most = habits.Hours * 60;
        foreach (var e in exams.Where(e => e.Day == day))
        {
            if (!ahead.Any(a => a.Day <= day.AddDays(3))) return [];
            from = Later(from, e.AllDay ? day.ToDateTime(new(18, 0)) : e.End.AddHours(2));
            most /= 2;
        }

        double Left(StudyExam e, List<StudyBlock> all) => Math.Max(0, e.Need - all.Where(b => b.Exam == e.Key).Sum(b => b.Credit));
        // A fifth of the days is kept for what goes wrong.
        double DaysTo(StudyExam e) => Math.Max(1, .8 * Enumerable.Range(0, e.Day.DayNumber - day.DayNumber).Count(i => !habits.Off.Contains(day.AddDays(i).DayOfWeek)));
        double PerDay(StudyExam e, List<StudyBlock> all) => Left(e, all) / DaysTo(e);

        // No more than it takes, but every day has at least one block. The day before an exam isn't for new things.
        var amount = Math.Min(most, Math.Max(seen.Block, ahead.Sum(e => PerDay(e, done)))) - used;
        if (tomorrow.Count > 0) amount = Math.Min(amount, 120 - used);
        var count = (int)Math.Round(amount / seen.Block + .1);
        if (count == 0 && used == 0) count = 1;
        if (count <= 0) return [];

        var all = done.ToList();
        var blocks = new List<StudyBlock>();
        foreach (var at in Times(day, from, seen, events, exams, count).Order())
        {
            var e = tomorrow.Count > 0 ? tomorrow[blocks.Count % tomorrow.Count] : ahead.MaxBy(x => (PerDay(x, all), -x.Day.DayNumber))!;
            var (kind, part) = What(e, all.Where(b => b.Exam == e.Key).ToList(), e.Day.DayNumber - day.DayNumber);
            var b = new StudyBlock(0, e.Key, at, seen.Block, kind, part);
            blocks.Add(b);
            all.Add(b with { State = "done" });
        }
        return blocks;
    }

    /// <summary>First through all of it, then practice, and a whole old exam or two at the end.</summary>
    static (string Kind, string? Part) What(StudyExam e, List<StudyBlock> done, int days)
    {
        if (days <= 1) return ("repeat", null);
        var learning = e.Need * (e.Level switch { 0 => .5, 1 => .35, _ => .15 });
        double For(string kind, string? part) => done.Where(b => b.Kind == kind && (part is null || b.Part == part)).Sum(b => b.Credit);
        if (days > 3)
        {
            if (e.Parts.Count == 0 && For("learn", null) < learning) return ("learn", null);
            if (e.Parts.FirstOrDefault(p => For("learn", p) < learning / e.Parts.Count) is { } next) return ("learn", next);
        }
        if (days > 2 && done.Sum(b => b.Credit) < e.Need * .85) return ("practice", e.Parts.MinBy(p => For("practice", p)));
        return ("exam", null);
    }

    /// <summary>When I can sit down: in the part of the day that works best first, around what's in my calendar.</summary>
    static IEnumerable<DateTime> Times(DateOnly day, DateTime from, StudySeen seen, IReadOnlyList<EventItem> events, IReadOnlyList<StudyExam> exams, int count)
    {
        var busy = events.Where(e => !e.AllDay && !When.AllDay(e.Start, e.End) && e.End > day.ToDateTime(default) && e.Start < day.AddDays(1).ToDateTime(default))
            .Select(e => (From: e.Start.AddMinutes(-15), To: e.End.AddMinutes(15))).ToList();
        foreach (var part in seen.Order)
        {
            var at = Later(day.ToDateTime(Windows[part].From), Round(from));
            var end = day.ToDateTime(Windows[part].To);
            while (count > 0 && at.AddMinutes(seen.Block) <= end)
            {
                if (busy.Where(b => b.From < at.AddMinutes(seen.Block) && b.To > at).Select(b => (DateTime?)b.To).Max() is { } free) { at = Round(free); continue; }
                yield return at;
                count--;
                at = at.AddMinutes(seen.Block + Break(seen.Block));
            }
        }
    }

    static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
    /// <summary>The next five minutes, so a plan says 18:35 and not 18:32.</summary>
    static DateTime Round(DateTime t) => t.Ticks % TimeSpan.FromMinutes(5).Ticks is 0 ? t : new DateTime(t.Ticks - t.Ticks % TimeSpan.FromMinutes(5).Ticks, t.Kind).AddMinutes(5);

    /// <summary>Hours the plan has room for against what the exam would want.</summary>
    public static (double Has, double Wants) Room(StudyExam e, IEnumerable<StudyBlock> plan, IEnumerable<StudyBlock> before) =>
        (plan.Where(b => b.Exam == e.Key).Sum(b => b.Minutes) / 60.0, Math.Max(0, e.Need - before.Where(b => b.Exam == e.Key).Sum(b => b.Credit)) / 60.0);

    public static string Title(StudyBlock b, StudyHabits h) => b.Kind switch
    {
        "learn" => b.Part ?? "Go through the course",
        "practice" => h.Helps switch { "old exams" => "Old exam questions", "notes" => "Write it down from memory", "questions" => "Questions", _ => "Exercises" } + (b.Part is null ? "" : $": {b.Part}"),
        "exam" => "A whole old exam, with the clock on",
        _ => "Your mistakes, and what you're least sure of",
    };

    /// <summary>One thing so small that it's harder to say no than to do it.</summary>
    public static string FirstStep(StudyBlock b) => b.Kind switch
    {
        "learn" => b.Part is { } p ? $"Open your slides about {p}. Only open them, you don't have to read." : "Open the first lecture. Only open it, you don't have to read.",
        "practice" => "Put one exercise in front of you and read it once. Don't solve it yet.",
        "exam" => "Find an old exam and write today's date at the top of a paper.",
        _ => "Write down three things you remember, without looking.",
    };
}
