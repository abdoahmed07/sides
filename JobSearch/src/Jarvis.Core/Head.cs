using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>
/// "Empty my head": everything I'm thinking about, said in one go. These rules find where one thing ends and
/// the next one begins, in English and Swedish, and Quick reads what each of them is.
/// </summary>
public static class Head
{
    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;
    static Regex Rx(string pattern) => new(pattern, Any);

    // ---- Asking for it ----

    static readonly Regex Asked = Rx(@"^(?:(?:hey|hi|hej|ok|okay|yo)?,?\s*jarvis\b[,.!]?\s*)?(?:(?:can|could) you |please |help me (?:to )?|let me |let's |i(?: really)? (?:want|need|have)(?: you)? to |i'd like to |i wanna |kan du |hjälp mig (?:att )?|jag (?:vill|behöver|måste|ska) )*" +
        @"(?:(?:empty|clear(?: out)?|unload|sort(?: out)?) my (?:head|mind|brain|thoughts)|(?:(?:do|have) )?(?:a )?brain ?dump" +
        @"|(?:i(?:'ve| have)?(?: got)?|there(?:'s| is)) (?:just )?(?:a lot|so much|too much|lots|(?:so|too) many things)(?: going on)? (?:on|in) my (?:mind|head)" +
        @"|(?:töm|tömma|rensa|sortera)(?: ut)? (?:mitt |mina )?(?:huvud|huvudet|hjärnan|tankar|tankarna)|(?:jag har |det är )(?:så |för )?mycket (?:i huvudet|i skallen|på hjärnan|att tänka på))" +
        @"(?: (?:right now|now|tonight|today|before (?:bed|i (?:go to )?sleep)|please|just nu|nu|ikväll|idag|innan jag (?:sover|somnar|lägger mig)|tack))*(?:\s*$|\s*[:.,;!?\n–-]+\s*(?<rest>.*)$)");

    /// <summary>What came after "empty my head", or an empty text if that's all I said. Null when I asked for something else.</summary>
    public static string? After(string message) => Asked.Match(message.Replace('’', '\'').Trim()) is { Success: true } m ? m.Groups["rest"].Value.Trim() : null;

    static readonly Regex Over = Rx(@"^(?:(?:no(?:pe)?|nah|nej|nä|okay|ok|yeah|and|i think|jag tror)[, ]+)*(?:that(?:'s| is| was) (?:it|all|everything)|nothing(?: else| more)?|no(?:pe)?|no more|enough|stop|never ?mind|forget it|strunta i det|stopp|i(?:'m| am) done|(?:all )?done|det (?:var|är) (?:nog )?(?:allt|det)|inget (?:mer|annat)|nej|(?:jag är )?(?:klar|färdig))" +
        @"(?:,? (?:for (?:now|today|tonight)|i think|now|thanks?|thank you|jarvis|tror jag|för (?:idag|ikväll|nu)|just nu|nu|tack))*$");

    /// <summary>"That's it", "nothing else", "det var allt".</summary>
    public static bool IsOver(string message) => Over.IsMatch(Clean(message.Replace('’', '\'')).TrimEnd('.', '!', '?', ' '));

    // ---- One thing at a time ----

    // Words that come while I think. They aren't part of the thing itself.
    static readonly Regex Filler = Rx(@"^(?:(?:oh(?: yeah| yes| right)?|ah|um+|uh+|eh+m*|hm+|well|so|ok(?:ay)?|yeah|yes|and|also|then|plus|but|(?:first(?:ly)?|second(?:ly)?|next|finally|lastly|right|actually|basically|like|först|sist)(?=,)|another thing(?: is)?|one (?:more|other) thing(?: is)?|the other thing is" +
        @"|what else|let me (?:think|see)|let's see|you know|i guess|ja|jo|just ja|just det|alltså|typ|liksom|sen|sedan|och|också|men(?=\s)|en sak till|en annan sak(?: är)?|vad mer|få se)(?:[\s,.:!?…]+|$))+");

    static readonly Regex Joint = Rx(@",?\s+(?:and|och|but|men|plus|samt|then|sen|sedan|also)\s+|,\s+");

    static readonly Regex Me = Rx(@"^(?:(?:i|jag|we|vi)\s|i'(?:m|ve|d|ll)\s|(?:måste|behöver|ska(?:ll)?|borde) (?:jag|vi)\s)");
    // "The assignment is due on Friday": it has its own subject, so it's a sentence by itself.
    static readonly Regex Stands = Rx(@"^(?:the|my|our|there(?:'s| is| are)?|min|mitt|mina|vår|vårt|våra|den|det)\b.*\b(?:is|are|has|starts?|ends?|closes?|opens?|needs?|hurts?|är|har|börjar|slutar|stänger|öppnar|behöver)\b");
    static readonly Regex Told = Rx(@"^(?:remind|påminn|don'?t (?:let me )?forget|glöm inte|remember|kom ihåg)\b");
    static readonly HashSet<string> More = [.. ("book cancel make do finish study practice practise plan prepare apply meet visit talk look find learn move change update bring pack cook train reply answer invite schedule organize organise sort " +
        "boka avboka göra gör plugga studera öva planera förbereda träffa besöka prata leta hitta lära flytta ändra packa laga träna svara bjuda ordna sortera söka sök").Split(' ')];

    // How a sentence can begin without a capital.
    static readonly string Begins = @"(?:i (?:want|need|have|got|must|should|also|really|still|am|was|think|feel|can|don't|didn't|would|will|wonder|hope|keep|learned|learnt|forgot)|i'(?:m|ve|ll|d)|jag|we|vi|also|oh|but|men|my|min|mitt|mina|maybe|kanske" +
        "|remind|påminn|remember|kom ihåg|need|have to|måste|don't|" + string.Join('|', Quick.Doing.Concat(More)) + @")\b";
    // A new line, or a new sentence. "Kl. 8", "Dr. Berg" and "the 14. of January" go on.
    // After "at 6." and "5 p.m." it's a new one if it begins like one, because I don't always write capitals.
    static readonly Regex Sentences = Rx(@"\s*\r?\n\s*(?:(?:[-*•–]|\d{1,2}[.)])\s+)?|(?<=[.!?…;])(?<!\b(?:kl|ca|nr|st|dr|mr|mrs|ms|ev|bl\.a|t\.ex|e\.g|i\.e)\.)(?<!\d\.|\b[ap]\.m\.)\s+|(?<=\d\.|\b[ap]\.m\.)\s+(?!(?:" + Quick.Month + @")\b)(?=(?-i:\p{Lu})|" + Begins + @")|(?<=\d\.)\s+(?=(?:and|och|then|sen|sedan)\s)");

    // "I have to", which says that it's something to do and isn't part of its name.
    static readonly Regex Must = Rx(@"^(?:maybe |kanske )?(?:(?:i|we) (?:need(?: to)?|(?:have|ought) to|gotta|must|should)|i'(?:ve got to|m going to|m gonna|ll)|(?:jag|vi) (?:måste|behöver|ska(?:ll)?|borde)|remember to|don'?t forget(?: to)?|kom ihåg att|glöm inte(?: att)?)\s+(?=\S)");
    static readonly Regex Wants = Rx(@"^(?:maybe |kanske )?(?:i(?:'ve| have|'m| am| was| keep)?(?: just)?(?: been)? thinking (?:about|of|that)|i (?:want|wanna|would like|'d like)(?: to)?|i'd (?:like|love)(?: to)?|jag (?:vill|skulle vilja)|jag (?:har )?tänk(?:er|t|te) (?:på|att))\s+(?=\S)");

    static readonly Regex Also = Rx(@"^(?<me>(?:maybe |kanske )?(?:(?:i|we)(?:'ve|'d|'m)?(?: (?:need to|have to|must|should|want to))?|(?:jag|vi)(?: (?:måste|behöver|ska(?:ll)?|borde|vill))?)) (?:(?:also|really|still|just|också|även|verkligen) )+");

    static readonly Regex Goes = Rx(@"\b(?:go|try|come|gå|åka|åk|kom|försök|försöka)$");
    static readonly Regex First = Rx(@"^(?:when|if|after|before|because|since|once|while|as soon as|until|unless|när|om|efter|innan|eftersom|medan|så fort|ifall)\b");
    static readonly Regex Booking = Rx(@"^(?:cancel|move|change|reschedule|book|avboka|boka|flytta|ändra)\b");
    static readonly Regex Article = Rx(@"^(?:the|my|an?|en|ett|min|mitt) ");
    static readonly Regex Shopping = Rx(@"^(?:buy|get|order|bring|pack|köpa?|handla|beställ|packa)\b");
    static readonly Regex Of = Rx(@"\b(?:about|with|for|between|from|to|om|med|för|till|mellan|från)\b");

    /// <summary>
    /// The things in it, in order, without the words in between. Those from one sentence have the same number,
    /// because "dentist on Tuesday at 3 and gym at 6" is all on Tuesday.
    /// </summary>
    public static List<(string Text, int Sentence)> Split(string said)
    {
        var all = new List<(string, int)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // the speech model can get stuck and write the same sentence ten times
        var sentences = Sentences.Split(said.Replace('’', '\'').Trim());
        for (var i = 0; i < sentences.Length; i++)
            foreach (var part in Things(Clean(sentences[i])))
                if (Clean(part) is { Length: > 1 } text && !IsOver(text) && seen.Add(text.TrimEnd('.', '!', '?'))) all.Add((text, i));
        return all;
    }

    /// <summary>
    /// Several things at once, all of them clear, like "call the bank tomorrow, buy milk and dentist on Tuesday at 3".
    /// One of them has to be about the calendar: "make it blue and change the font" is about something else.
    /// </summary>
    public static bool Several(string message)
    {
        if (message.TrimEnd().EndsWith('?') || Split(message) is not { Count: >= 2 } things) return false;
        var read = things.Select(t => (Told: Told.IsMatch(t.Text), Is: Read(t.Text))).ToList();
        return read.Any(t => t.Is.Step.Do is "event" or "remind")
            // "Remind me to call mum" says no time, so that one gets a question back.
            && read.All(t => t.Is.Step is { Do: "event" or "remind" or "learnt" } or { LookUp: true } || (t.Is.ToDo && !t.Told));
    }

    static string Clean(string s) => Filler.Replace(s.Trim(' ', ',', ';', '-', '–', '…'), "").TrimEnd(',', ';', ' ');
    static string Bare(string s) => Must.Replace(Clean(s), "");
    static bool OneWord(string s) => !s.Contains(' ');
    static bool Verb(string s) => s.Split(' ', 2)[0].ToLowerInvariant() is var w && (Quick.Doing.Contains(w) || More.Contains(w));

    static List<string> Things(string sentence)
    {
        var things = new List<string>();
        var start = 0;
        var joints = Joint.Matches(sentence);
        for (var i = 0; i < joints.Count; i++)
        {
            var from = joints[i].Index + joints[i].Length;
            var next = i + 1 < joints.Count ? joints[i + 1].Index : sentence.Length;
            if (joints[i].Index < start || !IsNew(sentence[start..joints[i].Index], joints[i].Value.Trim(), sentence[from..next], Maybe.Replace(Clean(sentence[from..]), ""))) continue;
            things.Add(sentence[start..joints[i].Index]);
            start = from;
        }
        things.Add(sentence[start..]);
        return [.. things.SelectMany(List)];
    }

    /// <summary>Whether what comes after "and" or a comma is something else, and not more of the same.</summary>
    static bool IsNew(string left, string joint, string right, string rest)
    {
        var comma = joint == ",";
        if (comma && First.IsMatch(Clean(left))) return false; // "When I get home, I need to…"
        if (DayFirst.IsMatch(rest)) return true; // "… and on Friday I have to"
        if (Me.IsMatch(rest) || Told.IsMatch(rest) || (Verb(rest) && !OneWord(rest)))
        {
            if (Goes.IsMatch(left)) return false; // "go and buy"
            var bare = Bare(left);
            if (!joint.StartsWith(',') && Verb(rest) && Verb(bare) && !Timed(left) && Timed(right)) return false; // "buy milk and call the bank tomorrow"
            return !OneWord(bare) || !(Verb(bare) || Me.IsMatch(rest)); // "wash and fold the clothes", "Omar and I need to"
        }
        if (Stands.IsMatch(right) && (joint.StartsWith(',') || Me.IsMatch(Clean(left)) || Told.IsMatch(Clean(left)) || Verb(Clean(left)) || Stands.IsMatch(Clean(left)))) return true;
        // "Buy milk and dentist on Tuesday at 3": nobody buys a dentist.
        if (Verb(Bare(left)) && !Booking.IsMatch(Bare(left)) && One(right) is { Do: "event", Start: not null } && Twins.Known(Article.Replace(right, "").Split(' ', 2)[0].ToLowerInvariant())) return true;
        // "Dentist on Tuesday at 3, gym at 6, laundry". An address after the time belongs to it.
        if (Timed(left)) return Timed(right) || Timed(rest) || (comma && !Of.IsMatch(right.Split(' ', 2)[0]) && !At.IsMatch(right));
        return comma && Timed(right) && !Shopping.IsMatch(Bare(left));
    }

    static readonly Regex Maybe = Rx(@"^(?:maybe|kanske|probably|förmodligen) ");
    static readonly Regex At = Rx(@"\d|^(?:at|in|on|by|på|i|hos|vid|which|that|who|because|so|som|eftersom|så)\b");

    static bool Timed(string s) => One(Clean(s)) is { Do: "event" or "remind", Title: not null } t && HasTime(t);
    static bool HasTime(Step s) => s.Date is not null || s.Start is not null || s.In is not null || s.Repeat is not null;

    /// <summary>"Laundry, CV and a present" is three things, when nothing in it is a sentence.</summary>
    static IEnumerable<string> List(string thing)
    {
        var parts = Joint.Split(thing);
        var bare = Clean(parts[0]);
        return parts.Length < 3 || Me.IsMatch(bare) || Told.IsMatch(bare) || Verb(bare) || Of.IsMatch(bare) || parts.Any(p => p.Split(' ').Length > 4) ? [thing] : parts;
    }

    // ---- What it is ----

    static readonly Regex DayFirst = Rx($@"^(?<day>(?:on |på |nu på )?(?:tomorrow(?: morning| afternoon| evening| night)?|today|tonight|(?:next |this )?(?:{Quick.Weekday})|next week|imorgon(?: bitti| kväll)?|i morgon|idag|i dag|ikväll|i kväll|nästa vecka)),?\s+(?<rest>(?:i|jag|we|vi|måste|behöver|ska(?:ll)?|borde)\s.+)$");
    static readonly Regex SwedishMust = Rx(@"^(måste|behöver|ska|skall|borde) (jag|vi)\b");
    // Being somewhere is an appointment, also when I have to.
    static readonly Regex Being = Rx(@"^(?:be|work|go|travel|fly|drive|meet|see|visit|attend|stay|vara|jobba|gå|åka|resa|flyga|köra|träffa|möta|besöka|stanna)\b");
    // How it was and how I feel isn't an appointment, even when a day is in it.
    static readonly Regex Talk = Rx(@"\b(?:was|were|wasn't|went|did|didn't|had|felt|feels?|feeling|hurts?|tired|worried|stressed|nervous|anxious|scared|sad|var|gick|hade|kändes|känns|känner|blev|ont|trött|orolig|stressad|nervös|rädd|ledsen)\b");

    static readonly Regex Wake = Rx(@"^(?:wake|väck)\b");

    static Step? One(string s) => Quick.Read(s) is [var one] ? one : null;

    /// <summary>
    /// What one thing is: an appointment or a reminder with its day, something I learnt, or a thought. Whatever
    /// nobody can read is a thought in my own words, so nothing gets lost. ToDo: I have to do it, but didn't say when.
    /// </summary>
    public static (Step Step, bool ToDo) Read(string said)
    {
        var s = One(said);
        if (s is { Do: "learnt" }) return (s, false);
        // "Tomorrow I have to call the bank", and in Swedish the words change places too.
        var text = DayFirst.Match(said) is { Success: true } d ? $"{d.Groups["rest"].Value.TrimEnd('.', '!', ' ')} {d.Groups["day"].Value}" : said;
        text = Also.Replace(SwedishMust.Replace(text, "$2 $1"), "${me} ");
        if (text != said) s = One(text);
        var must = Must.Match(text);
        if (!Talk.IsMatch(text))
        {
            // "I have to hand in the lab on Friday" is something to do, whatever the verb is.
            if (s is not { Do: "event" or "remind" } && must.Success && One(text[must.Length..]) is { Do: "event" or "remind", End: null } todo && HasTime(todo)) s = todo with { Do = "remind" };
            if (must.Success && s is { Do: "event", Start: null, End: null, In: null } && !Being.IsMatch(text[must.Length..])) s = s with { Do = "remind" };
            if (s is { Do: "event" or "remind" } && (s.Before is not null || (s.Title is not null && HasTime(s)))) return (s, false);
        }
        if (s is { Do: "chat" } && Wake.IsMatch(text)) return (s, false);
        // Only what I want looked up. A question can be about anything here, so that one waits for my tap.
        var look = s is { Do: "look" } or { Do: "thought", LookUp: true };
        var name = s is { Do: "thought" or "look" or "answer" or "remind", Title: { } title } ? title : Quick.Short(Quick.Sentence(Wants.Replace(must.Success ? text[must.Length..] : text, "")));
        return (new("thought") { Title = name.Length > 0 ? name : said, Text = said, LookUp = look }, !look && (must.Success || s is { Do: "remind" } || (s is null or { Do: "cancel" or "move" } && Verb(text))));
    }
}
