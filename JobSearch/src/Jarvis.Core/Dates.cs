using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>
/// Something with a first and a last day that I mustn't miss, like the exam sign-up.
/// Ring is when the phone should ring about it, as normal alarms in the calendar.
/// </summary>
public sealed record KeyDate(string Title, DateOnly From, DateOnly To, string? Url = null, string? Note = null, List<DateTime>? Ring = null)
{
    public bool Covers(DateOnly from, DateOnly to) => From <= to && To >= from;

    /// <summary>"Opens Thursday 11 February", "Open until Sunday 21 February".</summary>
    public string Sub(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var (from, to) = (From.ToDateTime(default), To.ToDateTime(default));
        return From == To ? When.Day(from, now)
            : From > today ? $"{When.Day(from, now)} to {When.Day(to, now)}"
            : To == today ? "Last day today" : $"Until {When.Day(to, now)}";
    }
}

/// <summary>The dates in ~/.jarvis/dates.json. I can add my own there.</summary>
public static partial class KeyDates
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public static List<KeyDate> Load(string path) => [.. (JsonFile.Read<List<KeyDate>>(path, Options) ?? []).Where(d => !string.IsNullOrWhiteSpace(d.Title)).OrderBy(d => d.From)];

    /// <summary>The ones that aren't over, soonest first. With words, only those that fit them if any do.</summary>
    public static List<KeyDate> Coming(IEnumerable<KeyDate> all, DateTime now, string? words = null)
    {
        var left = all.Where(d => d.To >= DateOnly.FromDateTime(now)).ToList();
        return words is not null && Fitting(left, words) is { Count: > 0 } fits ? fits : left;
    }

    /// <summary>The ones with most of the words in them. "Exam sign-up" is about signing up, not about every line with an exam in it.</summary>
    public static List<KeyDate> Fitting(List<KeyDate> dates, string words)
    {
        var asked = Words(words);
        var hits = dates.Select(d => (Date: d, Score: Hits(asked, $"{d.Title} {d.Note}"))).Where(h => h.Score > 0).ToList();
        return [.. hits.Where(h => h.Score == hits.Max(x => x.Score)).Select(h => h.Date)];
    }

    /// <summary>The one that says least about other things: "exams" is the exams themselves, before the sign-up for them.</summary>
    public static KeyDate Closest(List<KeyDate> dates, string? words) =>
        words is null ? dates[0] : dates.MinBy(d => Words(d.Title) is var title ? title.Count - Hits(title, words) : 0)!;

    static int Hits(HashSet<string> asked, string text) => Words(text) is var there ? asked.Count(w => there.Any(x => Notes.Same(w, x))) : 0;

    /// <summary>The words that mean something, with one word for each thing whatever it's called: "tentaanmälan" is "exam" and "sign".</summary>
    public static HashSet<string> Words(string s) =>
        [.. Word().Matches(s.ToLowerInvariant()).Select(m => m.Value).Where(w => !Small.Contains(w)).SelectMany(w => Meaning.GetValueOrDefault(w, [w]))];

    static readonly Dictionary<string, string[]> Meaning = new[]
    {
        ("exam", "exams examination examinations tenta tentan tentor tentorna tentamen tentaperiod tentaperioden"),
        ("re exam", "omtenta omtentan omtentor omtentorna"),
        ("sign", "signup signing register registration registrera registrerar registrering registreringen anmälan anmäla anmäler"),
        ("exam sign", "tentaanmälan tentaanmälningen"),
        ("course sign", "kursregistrering kursregistreringen kursanmälan"),
        ("course", "courses kurs kursen kurser kurserna"),
        ("term", "terminen termin semester"),
    }.SelectMany(x => x.Item2.Split(' ').Select(w => (w, x.Item1.Split(' ')))).ToDictionary(x => x.w, x => x.Item2);

    static readonly HashSet<string> Small = [.. ("a an the my our your i we you me it is are be do does can will should must have has got get for in on at up of to and or if only when what which how long many day days week weeks date dates " +
        "time first last next until till before after left any anything something there that this s start starts begin begins open opens close closes send " +
        "en ett den det min mitt mina jag mig vi man är har kan ska måste för på i om av och eller när vilken vilket vilka hur länge lång många dag dagar vecka veckor datum tid första sista nästa tills innan efter kvar " +
        "något någon några finns öppnar stänger börjar slutar skriver").Split(' ')];

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
}
