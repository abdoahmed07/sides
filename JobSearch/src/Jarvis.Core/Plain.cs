using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>What I type in a hurry, spelled the way the rules know it: "whats today", "dentist tmrw 3pm", "gym fri at 6".</summary>
public static class Plain
{
    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    static readonly Dictionary<string, string> Words = Table(
        "tomorrow: tmrw tmr tmrrw tmw tmmrw tmrow tmorrow 2moro 2morrow tomoro tomorow tommorow tommorrow tommorw tomorrrow tomrrow tomorro tomorrw tommorro",
        "tonight: tonite 2nite 2night tnite",
        "imorgon: imorrn imorron imoron imorgn immorgon imorogn",
        "I'm: im", "I've: ive", "what's: whats", "where's: wheres", "when's: whens", "how's: hows", "who's: whos", "let's: lets", "that's: thats", "there's: theres", "you're: youre",
        "don't: dont", "can't: cant", "didn't: didnt", "doesn't: doesnt", "haven't: havent", "won't: wont", "isn't: isnt",
        "going to: gonna", "want to: wanna", "give me: gimme", "let me: lemme",
        "please: pls plz plss pleas plis", "before: b4", "about: abt", "birthday: bday", "appointment: appt", "meeting: mtg", "now: rn");

    static readonly Regex Word = new($@"(?<![\p{{L}}\d'@/:_.-])(?:{string.Join('|', Words.Keys)})(?![\p{{L}}\d'@/:_-]|\.\p{{L}})", Any);

    static readonly (Regex From, string To)[] More =
    [
        (new(@"(?<=\b(?:can|could|will|would|do|did|are|have|should|thank|if|what|when|see)\s)u\b", Any), "you"),
        (new(@"\bi(?:'ve| have)? gotta\b|^gotta\b", Any), "I have to"),
        (new(@"^(?=(?:need|have) to\s)", Any), "I "),
        (new(@"(?<=\b(?:at|kl\.?|klockan)\s)([01]?\d|2[0-3])([0-5]\d)\b(?!\s*kr)", Any), "$1:$2"),
        (new(@"(?<=\s)w/\s?(?=\p{L})", Any), "with "),
        (new(@"(?<=\b(?:lunch|dinner|breakfast|brunch|coffee|fika|drinks|meeting|call|gym|party|training|movie|bio|middag|träning|möte)\s)w(?=\s\p{L})", Any), "with"),
        (new(@"\bi morr(?:o)?n\b", Any), "imorgon"),
        (new(@"^its\b", Any), "It's"),
        (new($@"(?<=\b\d{{1,2}})\.(?=\s+(?:(?:of\s+)?(?:{Quick.Month})|kl)\b)", Any), ""), // "the 14. of January" isn't two sentences
    ];

    // "Mon", "fri" and "sun" are words too, so a short day needs a word before it that goes with days, or a time after it.
    static readonly Dictionary<string, string> Days = Table("monday: mon", "tuesday: tue tues", "wednesday: wed weds", "thursday: thu thur thurs", "friday: fri", "saturday: sat", "sunday: sun",
        "måndag: mån", "tisdag: tis", "onsdag: ons", "torsdag: tors tor", "fredag: fre", "lördag: lör", "söndag: sön");
    static readonly string Short = string.Join('|', Days.Keys);
    static readonly Regex Day = new($@"(?<=\b(?:on|next|this|every|until|till|på|nästa|varje)\s)(?:{Short})\b(?!')|(?<![\p{{L}}'-])(?:{Short})(?=\.?\s+(?:(?:at|kl\.?|from)\s+)?\d{{1,2}}(?!\d))" +
        $@"|(?<!\b(?:the|a|i|we|he|she|they|you|jag|är|vara|du|helt|vi)\s)(?<=\p{{L}}\s)(?:{Short})$", Any);

    public static string Of(string message)
    {
        var s = Word.Replace(message.Replace('’', '\''), m => Like(m.Value, Words[m.Value]));
        foreach (var (from, to) in More) s = from.Replace(s, to);
        return Day.Replace(s, m => Like(m.Value, Days[m.Value]));
    }

    /// <summary>With a capital if the other word had one.</summary>
    internal static string Like(string was, string now) => char.IsUpper(was[0]) ? char.ToUpperInvariant(now[0]) + now[1..] : now;

    static Dictionary<string, string> Table(params string[] lines) =>
        lines.Select(l => l.Split(": ")).SelectMany(l => l[1].Split(' ').Select(w => (Short: w, Long: l[0]))).ToDictionary(x => x.Short, x => x.Long, StringComparer.OrdinalIgnoreCase);
}
