using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>
/// Reads everyday sentences with plain rules, in English and Swedish. It takes no time and gives the
/// same answer every time. Whatever it isn't sure about comes back as null and goes to the AI on this
/// Mac, which understands more but can take half a minute when the memory is full.
/// </summary>
public static class Quick
{
    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static Regex Rx(string pattern) => new(pattern, Any);

    internal const string Weekday = "monday|tuesday|wednesday|thursday|friday|saturday|sunday|måndag|tisdag|onsdag|torsdag|fredag|lördag|söndag";
    internal const string Month = "january|february|march|april|may|june|july|august|september|october|november|december|januari|februari|mars|maj|juni|juli|augusti|oktober|jan|feb|mar|apr|jun|jul|aug|sept|sep|oct|okt|nov|dec";
    const string Part = "morning|afternoon|evening|night|bitti|morgon|förmiddag|eftermiddag|kväll|natt";
    const string Number = "one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|ett|två|tre|fyra|fem|sex|sju|åtta|nio|tio|elva|tolv";
    static readonly string[] Numbers = Number.Split('|');

    // ---- What kind of sentence it is ----

    static readonly Regex Polite = Rx(@"^(?:(?:hey|hi|hej|ok|okay|yo)?,?\s*jarvis\b[,.!:]?\s*|please\s+|snälla\s+|(?:can|could|will|would) you (?:please )?|kan du (?:snälla )?|i(?:'d| would)? (?:want|need|like) you to |jag vill att du )+");
    static readonly Regex PoliteEnd = Rx(@"[, ]+(?:please|thanks|thank you|tack|snälla)$");
    static readonly Regex Help = Rx(@"^(?:help|hjälp|what can (?:you|i) (?:do|say|ask)(?: here| you)?|vad kan (?:du|jag) (?:göra|säga)|what do you do|how do(?:es)? (?:you|this) work|hur funkar (?:du|det))$");
    static readonly Regex Hello = Rx(@"^(?:hi|hello|hey|hej|tjena|hallå|good (?:morning|evening|afternoon)|god ?(?:morgon|kväll)|are you (?:there|on|awake)|är du där|salam|salam aleikum|assalamu alaikum)(?: jarvis| there| där)?$");
    static readonly Regex Morning = Rx(@"^(?:good ?morning|morning|god ?morgon|go ?morron)(?:,? jarvis)?$");
    static readonly Regex Night = Rx(@"^(?:good ?night|night(?:,? night)?|gn|god ?natt|natti(?: natti)?)(?:,? jarvis)?$");
    static readonly Regex WhatNow = Rx(@"^(?:what (?:should|shall|can|do) i do(?: now| next| right now| today)?|(?:what|now) (?:now|what)|vad (?:ska|skall|bör|kan) jag göra(?: nu| härnäst| idag)?|(?:idk|i don'?t know) what to do(?: now| next)?|jag vet inte vad jag ska göra(?: nu)?)$");
    static readonly Regex Bored = Rx(@"^(?:i(?:'m| am) (?:so |a bit )?bored|(?:i have )?nothing to do|(?:jag har |så )?(?:lång)?tråkigt|jag har (?:inget|ingenting|inte något) att göra)$");
    static readonly Regex Never = Rx(@"^(?:never ?mind|nvm|forget (?:it|that)|no(?:pe)?|nah|nothing|glöm det|strunt(?:a i det| samma)|nej|inget|ingenting)$");
    static readonly Regex DateOf = Rx(@"^(?:what(?:'s| is) the date|what date (?:is|was)(?: it)?|vilket datum (?:är|var)(?: det)?|vad är det för datum)\s+(?<rest>.+)$");
    static readonly Regex Thanks = Rx(@"^(?:thanks|thank you|thx|tack|tack så mycket|tackar|great|nice|perfect|perfekt|bra|cool|ok|okay|good job|bra jobbat)(?:[, ]+(?:jarvis|thanks|thank you|tack|so much|a lot|very much))*$");
    static readonly Regex Undo = Rx(@"^(?:undo|ångra)(?: (?:that|it|this|det|den|the last one|det sista))?$|^(?:cancel|remove|delete|ta bort) (?:that|it|this|den|det|the last one|den sista|det sista)$");
    // The daily run in the Jobs app. "Apply for the course" is something else, so jobs or nothing has to follow.
    const string Applying = @"(?:the |my |sending |skicka |med |att |with )*(?:autopilot(?:en)?|(?:job )?applications?|applying|ansökningar(?:na)?|söka|jobbsökningen)(?: (?:for|to))?(?: jobs?| jobb| work)?";
    static readonly Regex JobsStop = Rx($@"^(?:stop|pause|turn off|switch off|sluta|stoppa|pausa|stäng av)\s+{Applying}(?: for (?:now|today|me)| by yourself| själv| åt mig)?$");
    static readonly Regex JobsStart = Rx($@"^(?:start|resume|continue|turn on|switch on|börja|starta|fortsätt|sätt på)\s+{Applying}(?: again| by yourself| for me| igen| själv| åt mig)*$");
    static readonly Regex JobsApply = Rx($@"^(?:(?:start|run|börja|starta|kör)\s+{Applying}|apply(?: (?:for|to))?(?: jobs?| work)?|sök(?: jobb)?)(?: for me| by yourself| åt mig| själv)?$");
    static readonly Regex Yesterday = Rx(@"\s(?:yesterday|igår|i går)$");

    // Studying. Each has to be the whole sentence: "study with Omar at 6" is an appointment.
    const string Studying = @"(?:study|studying|studies|plugga|plugget|pluggandet|studera|studierna|revise|revising)";
    static readonly Regex StudyPlan = Rx($@"^(?:(?:make|create|build|give|show|start|update|open|do|see|gör|skapa|visa|starta|öppna)\s+)?(?:me |mig )?(?:(?:a|an|my|the|en|min)\s+)?(?:new |ny )?(?:study(?:ing)?|revision|exam|plugg|studie|tenta)[ -]?(?:plan(?:en)?|schedule|schema(?:t)?)(?: (?:for|until|before|för|till|inför)\b.*)?$" +
        $@"|^(?:help me (?:to )?(?:{Studying}|plan (?:for )?(?:my |the )?(?:{Studying}|exams?))|hjälp mig (?:att )?(?:{Studying}|planera (?:{Studying}|mina studier|inför tentan))|plan my (?:{Studying}|exams?)|planera (?:mina studier|plugget|mitt plugg))(?: (?:for|before|to|till|inför|för)\b.*)?$");
    static readonly Regex StudyToday = Rx($@"^(?:what (?:should|do|shall|must|can) i (?:have to |need to )?(?:{Studying})|what(?:'s| is) (?:there )?to {Studying}|what(?:'s| is) next to {Studying}|vad (?:ska|skall|bör|måste) jag {Studying})(?: (?:today|now|next|first|tonight|idag|i dag|nu|ikväll|härnäst|först))?$");
    static readonly Regex StudyStart = Rx($@"^(?:i (?:just )?(?:can'?t|cannot|can not) (?:seem to )?(?:get )?(?:start(?:ed)?|going|focus|concentrate|{Studying})(?: (?:{Studying}|today|now|right now|with (?:it|my homework|{Studying})))*|i(?:'m| am) procrastinating|i (?:don'?t|do not) (?:feel like|want to) {Studying}(?: today| now)?|i(?:'m| am) stuck" +
        $@"|jag (?:kommer|kom) inte (?:igång|i gång)(?: med {Studying})?|jag (?:kan|orkar|vill) inte (?:börja|fokusera|koncentrera mig|{Studying}|komma igång)(?: med {Studying})?(?: idag| nu)?)$");
    static readonly Regex StudyNow = Rx($@"^(?:let'?s|time to|i(?:'m going to| want to|'ll| will)|start|begin|nu (?:ska|vill) jag|jag (?:ska|vill)|dags att|börja)\s+{Studying}(?: now| nu)?$");
    static readonly Regex StudyQuiz = Rx(@"^(?:quiz me|test me|ask me(?: (?:some|a few|\d+|five|ten|my|the))?(?: study| exam)? questions?|give me(?: (?:some|a few|\d+))? questions|förhör mig|ställ(?: (?:några|lite))? frågor(?: till mig)?|fråga ut mig|testa mig)(?: (?:on|about|for|from|in|på|om|i|inför|från)\s+(?:my |the |min |mina )?(?<rest>.+))?$");
    static readonly Regex StudyChange = Rx(@"^(?:change|redo|update|ändra|gör om)\s+(?:how i study|(?:my |the )?study (?:habits|times|settings|questions|plan)|hur jag pluggar|(?:min )?(?:studieplan|pluggplan)(?:en)?|mina studievanor)$");
    static readonly Regex StudyDone = Rx($@"^(?:i(?:'m| am|'ve| have)? (?:just )?(?:done|finished|finish)(?: with)?(?: (?:my|the))? ?(?:{Studying}|study block|block)(?: (?:for )?(?:today|now))?|i(?:'ve| have) studied(?: today)?|i studied(?: today)?|jag (?:är klar|är färdig)(?: med)? (?:{Studying}|att {Studying})(?: (?:för )?idag)?|jag har pluggat(?: klart)?(?: idag)?)$");
    static readonly Regex StudyMissed = Rx($@"^(?:i (?:didn'?t|did not) (?:{Studying}|start {Studying})(?: today)?|jag (?:pluggade|studerade) inte(?: idag)?|jag har inte pluggat(?: idag)?)$");
    static readonly Regex Gap = Rx($@"^(?:i(?:'ve| have)?(?: got)?|jag har|what (?:can|should) i do (?:in|with)|vad kan jag göra på)\s+(?:(?<half>half an hour|en halvtimme)|(?:(?<n>\d{{1,3}}|an?|en|{Number})\s)?(?<u>min|minutes?|minuter|hours?|timm(?:e|ar)))(?: (?:free|left|to spare|to kill|to use|now|right now|before .+|över|på mig|ledigt|kvar|nu|innan .+))*$");
    static readonly Regex JobsAsk = Rx(@"^(?:(?:what|which|how many|vilka|vad|hur många)?\s?(?:jobs?|jobb|companies|företag|positions|tjänster)?\s?(?:did|have|has|har)\s(?:you|i|we|du|jag|vi)\s(?:already |redan )?" +
        @"(?:apply|applied|sökt|ansökt)(?: (?:to|for|till))?(?: (?:any|some|några|något|anything|jobs?|jobb|companies|work))*|(?:how(?:'s| is| are)|hur går)(?: it going with| det med)? (?:the |my |min |mina )?(?:job ?(?:search|hunt|applications?)|applications?|autopilot|jobbsök\w*|ansökningar(?:na)?)(?: going| doing)?)$");

    static readonly Regex Learnt = Rx(@"^(?:(?:today|idag|i dag),? (?:i (?:learnt|learned|found out)|lärde jag mig)(?: that| att)?|i (?:just )?(?:learnt|learned)(?: today)?(?: that)?|(?:jag )?lärde (?:jag )?mig(?: idag)?(?: att)?|remember that|note that|notera att|anteckna att|for the record,?)[:,]?\s+(?<rest>.+)$");
    static readonly Regex Ahead = Rx(@"^(?:(?<half>half an hour|en halvtimme)|(?:(?<n>\d{1,3}|an?|the|en|" + Number + @")\s?)?(?<u>min(?:s|utes?|uter)?|hours?|hrs?|h|timmar|timme|tim|days?|dagen|dagar|dag|evening|kvällen)) (?:before|innan|före)(?: (?!(?:to|att|that|it|dess|det)\b)(?<which>.+?)| (?:that|it|dess|det))?(?:\s+(?:to|att)\s+(?<what>.+))?$");
    static readonly Regex Remember = Rx(@"^(?:remember to|kom ihåg att|kom ihåg)\s+(?<rest>(?<first>\S+)(?:\s+(?<second>\S+))?.*)$");
    static readonly Regex NotesAsk = Rx(@"^(?:what (?:did|have) i (?:learn|learnt|learned|write|written|say|said|note|noted|tell you|told you)(?: down)?|what do i know|what do you remember|vad (?:har jag (?:lärt mig|skrivit|antecknat|sagt|berättat)|har jag(?= om\b)|lärde jag mig|skrev jag|vet jag|sa jag|antecknade jag)|(?:show|find|search|visa|hitta|sök)(?: me)?(?: i| in)? (?:my |mina )?(?:notes|anteckningar(?:na)?))\b(?: (?:about|on|for|om|på|kring))?\s*(?<rest>.*)$");
    static readonly Regex WhereIs = Rx(@"^(?:where did i (?:put|leave|park|save|hide|keep)|where do i (?:keep|have)|where(?:'s| is| are)(?= my\b)|var (?:la|lade|ställde|parkerade|sparade|gömde|har) jag|var (?:är|ligger|finns|står)(?= (?:min|mitt|mina)\b))\s+(?<rest>.+)$");
    static readonly Regex ItsPlace = Rx(@"^(?:my|the|min|mitt|mina)\s+\S+(?:\s+\S+){0,3}?\s+(?:is|are|är|ligger|finns|står|hänger)\s+(?:in|on|under|behind|inside|next to|at|with|i|på|bakom|hos|vid|bredvid)\s+\S");
    static readonly Regex ThoughtsAsk = Rx(@"^(?:show|what are|list|see|open|read(?: out)?|läs(?: upp)?|visa|vilka är|lista)(?: me)?(?: all)?(?: of)?(?: my| mina| alla)?(?: saved| sparade)? (?:thoughts|ideas|tankar|idéer)$");
    const string List = @"(?:my |the |our |min |mina )?(?:(?:(?<shop>shopping|grocery|groceries)|to-?do)(?: list)?|list|(?<shop>(?<sv>inköps|handlings|handle|köp))listan?|att göra-listan?|listan?)";
    static readonly Regex ToMyList = Rx($@"^(?:add|put|write|lägg(?: till| in)?|skriv(?: upp)?|sätt(?: upp)?)\s+(?<rest>.+?)\s+(?:to|on|till|på|i)\s+{List}$");
    static readonly Regex OnMyList = Rx($@"^(?:(?:show|open|visa|öppna)(?: me| mig)?|what(?:'s| is)(?: there)? on|vad (?:står|finns|är)(?: det)? på)\s+{List}$");
    static readonly Regex Build = Rx(@"^(?:create|make|build|design|code|skapa|gör|bygg|designa|koda)\b.{0,60}?\b(?:web ?sites?|web ?pages?|landing page|home ?page|site|hemsida|webbsida|webbplats|sajt|landningssida)\b");
    static readonly Regex Look = Rx(@"^(?:look up|search(?: the (?:web|internet))?(?: for)?|google|find out|find(?: me)?|compare|research|sök(?: upp| efter| på nätet efter)?|googla|hitta|jämför|kolla upp|ta reda på|leta(?: upp| efter)?)\s+(?!my\b|min\b|mitt\b|mina\b)(?<rest>.+)$");
    static readonly Regex Idea = Rx(@"^(?:an? |en )?(?:idea|idé|ide|thought|tanke|note to self|save this|spara)(?:[:,]| is(?: that)?| är(?: att)?)\s*(?<rest>.+)$");
    static readonly Regex Wish = Rx(@"^(?<rest>(?:maybe )?(?:i(?:'d like| would like| want|'d love| wanna| should| need| have)?(?: to)?|we should|jag (?:vill|skulle vilja|borde|måste|behöver)|vi borde) (?<verb>look at|look into|look for|check out|check|try(?: out)?|read|watch|see|buy|get|learn|find|visit|research|explore|titta på|kolla(?: på| upp| in)?|läsa|se|köpa|testa|prova|lära mig|skaffa|hitta|besöka|undersöka)\b.+)$");
    static readonly Regex WorthLooking = Rx(@"^(?:look|check|learn|find|visit|research|explore|titta|kolla|lära|hitta|besöka|undersöka)");
    static readonly Regex Remind = Rx(@"^(?:remind me|reminder|set (?:a|an) (?:reminder|alarm)(?: for me)?|don'?t (?:let me )?forget(?: to)?|påminn mig|påminnelse|(?:sätt|lägg|skapa) (?:in )?en påminnelse|glöm inte|låt mig inte glömma)\b[:,]?\s*(?<rest>.*)$");
    static readonly Regex MustDo = Rx(@"^(?:i (?:need|have|must|should|want|ought|gotta)(?: to)?|i've got to|i(?:'m| am) (?:going to|gonna)|jag (?:måste|ska|behöver|borde|vill))\s+(?<rest>(?<first>\S+).*)$");
    static readonly Regex Shopping = Rx(@"^(?:maybe )?(?:i(?: want|'d like| would like|'d love| wanna)(?: to)?|jag (?:vill|skulle vilja)) (?:buy|get|köpa|skaffa)\b");
    static readonly Regex Errand = Rx(@"^(?:call|text|email|mail|buy|pay|order|clean|wash|ring|ringa|messa|mejla|maila|köp|köpa|betala|hämta|städa|tvätta|beställ)\s+\S+(?:\s+\S+){0,5}$");
    static readonly Regex WakeUp = Rx(@"^(?:wake me(?: up)?|väck mig)\b");
    const string ClockApp = "Use the Clock app for that one. What I set is a calendar alert, and that's too quiet to wake up to.";
    static readonly Regex Alarm = Rx(@"^(?:set (?:an|the|my|another) alarm|alarm|(?:sätt|ställ)(?: in| på)? (?:ett |en |min |mitt )?(?:alarm(?:et)?|larm(?:et)?|väckarklockan?))\b(?: for me)?(?:\s+(?:for|to|till|på))?\s*(?<rest>.*)$");
    const string Lasts = @"(?:half an hour|en halvtimme|(?:\d{1,3}|an?|en|" + Number + @")[ -]?(?:min(?:ute[rs]?|s)?|hours?|hrs?|h|timm(?:e|ar)|tim))";
    static readonly Regex Timer = Rx($@"^(?:(?:set|start|put|sätt|ställ|starta)\s+)?(?:on |på )?(?:an? |en |the |my )?(?:timer\s+(?:(?:for|of|to|on|på|till)\s+)?(?<d>{Lasts})|(?<d>{Lasts})[ -]timer)$");
    static readonly Regex MoveBy = Rx($@"^(?<verb>move|push|shift|delay|postpone|make|flytta|skjut (?:på|upp)|skjut|gör)\s+(?:back\s+)?(?<which>.+?)\s+(?:back\s+)?(?:by\s+|med\s+)?(?<by>{Lasts}|(?:\d{{1,2}}|an?|en|{Number}) (?:days?|weeks?|dag(?:ar)?|veck(?:a|or)))(?:\s+(?<way>later|earlier|senare|tidigare))?$");
    static readonly Regex CheckIf = Rx(@"^(?:check|see|kolla|se efter)(?: up)? (?:if|whether|when|what|how|om|när|vad|hur)\b(?!.*\b(?:my|min|mitt|mina|i|jag)\b)");
    static readonly Regex Cancel = Rx(@"^(?:cancel|remove|delete|drop|take out|ta bort|avboka|ställ in|stryk|radera)\s+(?<rest>.+)$");
    static readonly Regex MoveIt = Rx(@"^(?:move|reschedule|shift|push|change|flytta|boka om|ändra|skjut (?:på|upp)|skjut)\s+(?<which>.+?)\s+(?:to|till|until)\s+(?<to>.+)$");
    static readonly Regex MakeIt = Rx(@"^(?:actually|no|nej|sorry|förlåt|wait|vänta)?[, ]*(?:(?:can you )?(?:make|move|change) (?:it|that)(?: to)?|(?:gör|flytta|ändra) (?:den|det)(?: till)?|i meant|jag menade)\s+(?<to>.+?)(?: instead| istället)?$");
    static readonly Regex WhenIs = Rx(@"^(?:when(?:'s| is| are| do i have| does| will)|what (?:time|day) (?:is|are|does|do i have)|när (?:är|har jag|börjar|öppnar|stänger|slutar|går|åker|avgår|lyfter|landar)|vilken (?:tid|dag) (?:är|har jag|går|börjar|slutar)|hur dags (?:är|går|börjar|slutar)" +
        @"|how (?:long|many (?:days|weeks|hours))(?: is it| are there| do i have)?(?: left)? (?:until|till|to|before)|hur (?:länge|lång tid|många (?:dagar|veckor|timmar))(?: är det| har jag)?(?: kvar)? (?:till|tills|innan))\s+(?<rest>.+)$");
    // "When do I fly to Stockholm?" is in my calendar, if it's anywhere.
    static readonly Regex WhenDoI = Rx(@"^(?:when|what (?:time|day)) (?:(?:do|will) (?:i|we)|am i|are we) (?:going to |supposed to |meant to )?(?!have\b)(?<rest>.+)$" +
        @"|^(?:när|vilken (?:tid|dag)|hur dags) (?:(?:ska|skall) (?:jag|vi) (?<rest>.+)|(?!(?:har|är|kan|bör|måste|borde|behöver)\b)(?<rest>\p{L}+ (?:jag|vi)\b.*))$");
    static readonly Regex HaveI = Rx(@"^(?:do (?:i|we) have(?: to)?|have (?:i|we) got|har (?:jag|vi))\s+(?:(?:an?|any|some|my|the|enough|en|ett|någon|något|några|min|mitt)\s+)*(?<rest>.+)$");
    static readonly Regex Did = Rx(@"^\p{L}{3,}(?:[aeirlnkt]t)$"); // "har jag betalat hyran?" isn't about the calendar
    static readonly Regex WhatAbout = Rx(@"^(?:(?:and|och|ok|okay),? )?(?:(?:what|how) about|hur ser det ut|and|och)\s+(?<rest>.+)$");
    static readonly Regex Mine = Rx(@"\b(?:the|my|our|min|mitt|mina|vår|vårt|våra|i|jag)\b");
    static readonly Regex Now = Rx(@"^(?:what(?:'s| is) (?:the )?(?:time|date|day|week)(?: today| now| number)?|what (?:time|day|date|week) is it(?: today| now)?|what day is today|(?:vad|hur mycket) är klockan(?: nu)?|vilke[nt] (?:dag|tid|datum|vecka) är det(?: idag| nu)?|vad är det för (?:dag|datum|vecka)(?: idag)?)$");
    static readonly Regex InMonth = Rx($@"\b(?:in|during|i|under)\s+(?<m>{Month})(?:\s+(?<y>20\d\d))?\b|\b(?:(?:in|on|i|på|under)\s+)?(?:week|vecka|v\.?)\s?(?<w>\d{{1,2}})\b");
    static readonly Regex Opens = Rx(@"\s+(?:open|opens|close|closes|start|starts|begin|begins|end|ends|finish|finishes|over|leave|leaves|depart|departs|land|lands|arrive|arrives|öppna|öppnar|stänga|stänger|börja|börjar|sluta|slutar|gå|går|slut)$");
    static readonly Regex School = Rx(@"\b(?:exams?|exam period|tent(?:a|or|an|orna|aperiod(?:en)?)|omtent\w*|re-?exams?|sign-?up|sign up|anmälan|tentaanmälan|registration|register|registrera|kursregistrering\w*|anmäl\w*|csn|studieförsäkran)\b");
    // Asking when something at school is: "when do I sign up for the exams?", "do I have anything for CSN?"
    static readonly Regex SchoolAsk = Rx(@"^(?:when(?:'s| is| are| do| does| can| will| should| must)|what (?:time|days?|dates?)|which (?:days?|dates?)|do (?:i|we) have|have i got|(?:is|are) there" +
        @"|how (?:long|many (?:days|weeks))(?: is it| are there| do i have)?(?: left)? (?:until|till|to|before)|när (?:är|har|börjar|öppnar|stänger|slutar|kan|ska|måste|anmäler|registrerar)" +
        @"|vilk(?:en (?:tid|dag)|a (?:dagar|datum)|et datum)|har jag(?! (?:anmält|registrerat))|finns det|hur (?:länge|lång tid|många (?:dagar|veckor))(?: är det| har jag)?(?: kvar)? (?:till|tills|innan))\b(?!.*\b(?:study|plugga|remind|påminn)\b)");
    static readonly Regex Question = Rx(@"^(?:what|who|why|how|which|where|explain|define|translate|vad|vem|varför|hur|vilken|vilket|vilka|var|förklara|översätt)\b");
    static readonly Regex AboutMe = Rx(@"\b(?:my|mine|i've|i have|have i|did i|do i|am i|i|me|min|mitt|mina|jag|mig)\b");
    static readonly Regex HowTo = Rx(@"^(?:how (?:do|can|should|would) (?:i|you|one)|hur (?:gör|kan|ska|gör man|kan man) )");

    // The dots in "3 p.m. on Tuesday" don't end a sentence. The last one does before a capital that isn't a day.
    static readonly Regex AmPm = Rx($@"\b([ap])\.m\b(?:\.(?!\s+(?!(?:{Weekday}|{Month})\b)(?-i:\p{{Lu}})))?");

    static readonly Regex Several = Rx(@"\b(?:and|och|then|sen|sedan|plus)\s+(?:then |also |sen |också )?(?:remind|påminn|add|put|book|lägg|boka|cancel|avboka|move|flytta|look up|kolla|tell|create|skapa|save|spara)\b|\?\s+\S|(?<!\bkl|\bca|\bnr)[.!]\s+\S");
    // Where one thing ends and the next one starts: a new sentence, "and then", or "and" with something new to do.
    static readonly Regex Next = Rx(@"(?<!\bkl|\bca|\bnr|\bst|\d)[.!;]\s+|,?\s+(?:and|och)\s+(?:then|also|sen|sedan|också)\s+|,\s+(?:then|sen|sedan)\s+" +
        @"|,?\s+(?:and|och)\s+(?=(?:remind|påminn|add|put|book|lägg|boka|cancel|avboka|move|flytta|look up|kolla upp|i (?:need|have|must)|jag (?:måste|behöver|ska)|(?:måste|behöver|ska) jag)\s)");
    // Me saying where I'll be, which is an appointment: "I'm meeting Omar", "I have to be at the airport", "jag ska till tandläkaren".
    static readonly Regex Going = Rx(@"^(?:(?:i'm|im|i am|we're|we are)\s+(?:(?:going|heading|off) to\s+(?=(?:the|a|an|my|our|see|meet|watch|visit|have|eat|play)\b|(?-i:\p{Lu}))|going (?:on|for)\s+" +
        @"|having\s+(?=(?:(?:a|an|my|some|the)\s+)?(?:lunch|dinner|breakfast|brunch|coffee|fika|drinks|guests|party|meeting|exam|interview|class|lecture)\b)" +
        @"|(?=(?:meeting|seeing|visiting|working|playing|studying|picking|leaving|flying|driving|travell?ing|eating|training)\b))" +
        @"|i(?:'ve got| have| need) to be (?:at|in)\s+|(?:jag|vi) ska(?:ll)? (?:(?:till|på|ha)\s+|(?=(?:träffa|möta|se|äta|spela|jobba|plugga|träna|hälsa på|besöka|åka|flyga|resa|gå på)\b))" +
        @"|(?:jag|vi) (?=(?:jobbar|pluggar|tränar|flyger|åker|reser)\b)|jag (?:måste|behöver) vara (?:på|i|hos)\s+)");
    static readonly Regex Relative = Rx(@"\b(?:(?:days?|evening|night|morning|hours?|weeks?|minutes?|dagen|dagar|kvällen|morgonen|timme[nr]?|timmar|minuter|veckan|veckor) (?:before|earlier|after|innan|före|efter)|earlier|later|tidigare|senare)\b");
    static readonly Regex Place = Rx(@"\b(?:when|once|next time|as soon as|när|så fort|nästa gång) (?:i(?:'m| am| get| come| go)?|jag)\b.*$");

    // Everything a question about my day can be made of, once the day itself is taken out.
    static readonly HashSet<string> DayWords = [.. ("what whats what's is there are do i have got on my the a any anything something in calendar schedule plan plans planned day for me show tell happening going doing am look looks like how does busy up " +
        "at all left list see read göra and next nästa härnäst week agenda events event appointments appointment meetings meeting möten möte tider vad har jag på i min mitt mina kalender kalendern schema schemat planer något nåt visa händer hur ser ut det dagen dag för gör ska finns inplanerat inbokat bokat veckan mig är").Split(' ')];
    static readonly HashSet<string> DaySigns = [.. "have got göra next härnäst calendar schedule plan plans planned day happening going doing busy agenda events event appointments appointment look har kalender kalendern schema schemat planer händer ser dagen dag gör ska finns inplanerat inbokat bokat week veckan".Split(' ')];
    static readonly HashSet<string> FreeWords = [.. "free available ledig ledigt lediga gap gaps lucka luckor time tid when när".Split(' ')];

    // A sentence that starts like this is me talking, not something for the calendar.
    static readonly HashSet<string> NotAnEvent = [.. ("i i'm im i've i'll i'd jag you du it it's its det den he she han hon we vi they de this that these those thanks thank tack ok okay yes no ja nej yeah what who why how which where when whose vad vem varför hur vilken var när " +
        "can could kan will would should do did does is are was were please let let's sorry if om but men so så because not inte haha lol why's there der my min split divide multiply calculate convert translate compare explain describe define solve summarize dela räkna översätt förklara jämför").Split(' ')];
    internal static readonly HashSet<string> Doing = [.. ("call text email mail send buy pay pick get take check clean wash finish submit write read print return ask tell order charge water feed renew sign upload download fix start stop turn " +
        "ring ringa messa mejla maila skicka köp köpa betala hämta ta kolla städa tvätta skriv skriva läs läsa lämna lämna fråga beställ ladda vattna förnya signera fixa börja stäng").Split(' ')];

    static Step? Study(string s)
    {
        if (StudyChange.IsMatch(s)) return new("study") { Which = "change" };
        if (StudyPlan.IsMatch(s)) return new("study") { Which = "plan" };
        if (StudyToday.IsMatch(s)) return new("study") { Which = "today" };
        if (StudyStart.IsMatch(s)) return new("study") { Which = "start" };
        if (StudyNow.IsMatch(s)) return new("study") { Which = "today" };
        if (StudyQuiz.Match(s) is { Success: true } q) return new("study") { Which = "quiz", Text = q.Groups["rest"].Success ? q.Groups["rest"].Value : null };
        if (StudyMissed.IsMatch(s)) return new("study") { Which = "missed" };
        if (StudyDone.IsMatch(s)) return new("study") { Which = "done" };
        if (Gap.Match(s) is not { Success: true } g) return null;
        var n = g.Groups["n"].Value.ToLowerInvariant() switch { "" or "a" or "an" or "en" => 1, var w when int.TryParse(w, out var d) => d, var w => Array.IndexOf(Numbers, w) % 12 + 1 };
        var minutes = g.Groups["half"].Success ? 30 : g.Groups["u"].Value[0] is 'h' or 'H' or 't' or 'T' ? n * 60 : n;
        return minutes is >= 3 and <= 240 ? new("study") { Which = "gap", In = minutes } : null;
    }

    /// <summary>The steps in the message, or null when the AI should read it instead.</summary>
    public static List<Step>? Read(string message)
    {
        var said = Regex.Replace(message.Replace('’', '\'').Trim(), @"\s+", " ");
        said = AmPm.Replace(said, "$1m");
        var ask = said.EndsWith('?');
        var s = Polite.Replace(said.TrimEnd('.', '!', '?', ' '), "");
        if (!Thanks.IsMatch(s)) s = PoliteEnd.Replace(s, "");
        if (s.Length > 400) return null;

        if (Help.IsMatch(s)) return [new("help")];
        if (Morning.IsMatch(s)) return [new("chat") { Text = "Good morning." }, new("day") { Date = "today" }];
        if (Night.IsMatch(s)) return [new("day") { Date = "tomorrow" }, new("chat") { Text = "Sleep well." }];
        if (WhatNow.IsMatch(s)) return [new("day") { Date = "today" }];
        if (Bored.IsMatch(s)) return [new("thoughts")];
        if (Never.IsMatch(s)) return [new("chat") { Text = "Okay." }];
        if (Sums(s) is { } sum) return [new("chat") { Text = sum }];
        if (DateOf.Match(s) is { Success: true } dt && Cut.From(dt.Groups["rest"].Value) is { Date: { } asked, Rest: "" }) return [new("day") { Date = asked }];
        if (s.Length == 0 || Hello.IsMatch(s)) return [new("chat") { Text = "Hi! What can I do for you?" }];
        if (Thanks.IsMatch(s)) return [new("chat") { Text = "Any time." }];
        if (Now.IsMatch(s)) return [new("now")];
        if (Undo.IsMatch(s)) return [new("undo")];
        if (Jobs(s) is { } jobs) return jobs;
        if (Study(s) is { } study) return [study];
        if (!ask && Each(s) is { } each) return each;
        if (Learnt.Match(s) is { Success: true } l) return [new("learnt") { Title = Short(Fact(l.Groups["rest"].Value)), Text = Fact(l.Groups["rest"].Value) + "." }];
        if (ThoughtsAsk.IsMatch(s)) return [new("thoughts")];
        if (WhereIs.Match(s) is { Success: true } wi && Name(wi.Groups["rest"].Value) is { Length: > 0 } lost) return [Twins.Known(FirstWord(lost)) ? new("day") { Which = lost } : new("notes") { Text = lost }];
        if (!ask && ItsPlace.IsMatch(s) && !Twins.Known(FirstWord(Name(s))) && !Cut.From(s).Found) return [new("learnt") { Title = Short(Fact(s)), Text = Fact(s) + "." }];
        if (NotesAsk.Match(s) is { Success: true } n)
        {
            var topic = n.Groups["rest"].Value;
            if (!HasDay(topic)) return [new("notes") { Text = topic }];
            if (Cut.From(topic) is { Date: not null, Rest: "" }) return [new("notes")]; // the last ones, and they have their days
        }
        if (Idea.Match(s) is { Success: true } i) return [new("thought") { Title = Short(Sentence(i.Groups["rest"].Value)), Text = Sentence(i.Groups["rest"].Value) + "." }];
        if (OnMyList.IsMatch(s)) return [new("thoughts")];
        if (ToMyList.Match(s) is { Success: true } tl)
        {
            var item = Sentence((tl.Groups["shop"].Success ? tl.Groups["sv"].Success ? "Köp " : "Buy " : "") + Name(tl.Groups["rest"].Value));
            return [new("thought") { Title = Short(item), Text = item + "." }];
        }
        if (Build.IsMatch(s)) return [new("build") { Title = Short(Sentence(Regex.Replace(s, @"^\S+ (?:me |mig )?(?:an? |en |ett )?", ""))), Text = Sentence(s) + "." }];
        if (Look.Match(s) is { Success: true } k) return [new("look") { Title = Short(Sentence(Regex.Replace(k.Groups["rest"].Value, @",?\s+(?:and|och) (?:give|show|tell|send|ge|visa|säg)\b.*$", "", Any))), Text = Sentence(s) + (ask ? "?" : ".") }];

        // From here it matters that it's one thing. Two that couldn't be read one by one are for the AI.
        if (Several.IsMatch(s)) return null;

        if (WakeUp.IsMatch(s)) return [new("chat") { Text = ClockApp }];
        if (Alarm.Match(s) is { Success: true } al && (al.Groups["rest"].Length == 0 || Cut.From(Hour(al.Groups["rest"].Value)).Rest.Length == 0)) return [new("chat") { Text = ClockApp }];
        if (Timer.Match(s) is { Success: true } tm && Cut.From("in " + tm.Groups["d"].Value.Replace('-', ' ')) is { Rest: "", In: not null } counting) return [counting.Step("remind") with { Title = "Timer" }];
        if (Remind.Match(s) is { Success: true } r)
        {
            if (Ahead.Match(r.Groups["rest"].Value) is not { Success: true } a) return Reminder(r.Groups["rest"].Value);
            // "An hour before the dentist": the time comes from the calendar.
            var (many, unit) = (a.Groups["n"].Value.ToLowerInvariant(), a.Groups["u"].Value.ToLowerInvariant());
            var count = int.TryParse(many, out var digits) ? digits : Array.IndexOf(Numbers, many) is >= 0 and var place ? place % 12 + 1 : 1;
            var minutes = a.Groups["half"].Success ? 30 : count * (unit.StartsWith('m') ? 1 : unit.StartsWith('h') || unit.StartsWith('t') ? 60 : 24 * 60);
            return [new("remind") { Which = a.Groups["which"].Success ? Name(a.Groups["which"].Value) : "it", Title = a.Groups["what"].Success ? Sentence(a.Groups["what"].Value) : null, Before = minutes, Start = unit is "evening" or "kvällen" ? "evening" : null, Exact = true }];
        }
        if (Remember.Match(s) is { Success: true } rm)
            return ToDo(rm.Groups["first"].Value, rm.Groups["second"].Value) || s.StartsWith("remember to", StringComparison.OrdinalIgnoreCase)
                ? Reminder(rm.Groups["rest"].Value)
                : [new("learnt") { Title = Short(Fact(rm.Groups["rest"].Value)), Text = Fact(rm.Groups["rest"].Value) + "." }];
        if (MustDo.Match(s) is { Success: true } md && Doing.Contains(md.Groups["first"].Value.ToLowerInvariant()) && Cut.From(md.Groups["rest"].Value).Found) return Reminder(md.Groups["rest"].Value);
        if (CheckIf.IsMatch(s)) return [new("answer") { Title = Short(Sentence(s)), Text = Sentence(s) + "?" }];
        if (MakeIt.Match(s) is { Success: true } m && Cut.From(Hour(m.Groups["to"].Value)) is { Rest: "", Found: true } to) return [to.Step("move") with { Which = "it" }];
        if (MoveBy.Match(s) is { Success: true } mb && (mb.Groups["way"].Success || mb.Groups["verb"].Value.ToLowerInvariant() is not ("make" or "gör")) && Name(mb.Groups["which"].Value) is { Length: > 0 } moved && !Cut.From(moved).Found)
            return [new("move") { Which = moved, Exact = true, Shift = Minutes(mb.Groups["by"].Value) * (mb.Groups["way"].Value.ToLowerInvariant() is "earlier" or "tidigare" ? -1 : 1) }];
        if (MoveIt.Match(s) is { Success: true } mv)
        {
            var target = Cut.From(Hour(mv.Groups["to"].Value));
            var which = Name(Cut.From(mv.Groups["which"].Value).Rest);
            return target is { Rest: "", Found: true } && which.Length > 0 ? [target.Step("move") with { Which = which }] : null;
        }
        if (Cancel.Match(s) is { Success: true } c)
        {
            var cut = Cut.From(Regex.Replace(c.Groups["rest"].Value, @"\b(?:from|in|ur|från|i) (?:my |min )?(?:calendar|kalender|kalendern)\b", "", Any));
            var which = Name(cut.Rest);
            return which.Length == 0 ? null : [new("cancel") { Which = which, Date = cut.Date }];
        }
        if (SchoolAsk.Match(s) is { Success: true } sa && School.IsMatch(s))
        {
            var when = Cut.From(s);
            if (when.Date is { } onDay) return [new("day") { Date = onDay }]; // "do I have an exam on Monday?"
            return when.Found ? null : [new("dates") { Which = Name(Opens.Replace(s[sa.Length..], "")) }];
        }
        if (WhenDoI.Match(s) is { Success: true } wd && wd.Groups["rest"].Value is var doing && !FreeWords.Contains(FirstWord(doing)))
        {
            var cut = Cut.From(doing);
            if (cut is { Date: not null, Start: null }) return [new("day") { Date = cut.Date }]; // "when do I work tomorrow?"
            return cut.Found ? null : [Find(Name(Opens.Replace(doing, "")), s)];
        }
        if (WhenIs.Match(s) is { Success: true } w)
        {
            var what = Opens.Replace(w.Groups["rest"].Value, "");
            if (FreeWords.Contains(FirstWord(what)) || Regex.IsMatch(what, @"^(?:i|jag) ", Any)) return DayQuestion(s);
            if (Cut.From(what) is { Found: true }) return null;
            return Name(what) is { Length: > 0 } which ? [Mine.IsMatch(s) ? new("day") { Which = which } : Find(which, s)] : null;
        }
        if (DayQuestion(s) is { } day) return day;
        if (WhatAbout.Match(s) is { Success: true } wa && Cut.From(wa.Groups["rest"].Value) is { Rest: "", Date: { } about, Start: null, Repeat: null }) return [new("day") { Date = about }];
        if (HaveI.Match(s) is { Success: true } hi && Cut.From(hi.Groups["rest"].Value) is { Start: null, Repeat: null, In: null } have && FirstWord(have.Rest) is var thing && (Twins.Known(thing) || !Did.IsMatch(thing)))
        {
            if (thing is "time" or "tid") return [new("day") { Date = have.Date, Free = true }];
            if (have.Date is { } on) return [new("day") { Date = on }];
            if (Twins.Known(thing)) return [new("day") { Which = Name(have.Rest) }];
        }
        if (Question.IsMatch(s) && !Relative.IsMatch(s)) return !AboutMe.IsMatch(s) || HowTo.IsMatch(s) ? [new("answer") { Title = Short(Sentence(s)), Text = Sentence(s) + (ask ? "?" : ".") }] : null;
        if (ask) return null;

        var all = Cut.From(s);
        if (all.Found) return Event(all);
        if (Wish.Match(s) is { Success: true } wish)
        {
            // "Look at" says nothing about the thing itself, but "buy" and "read" do.
            var (verb, look) = (wish.Groups["verb"], WorthLooking.IsMatch(wish.Groups["verb"].Value));
            var title = look ? s[(verb.Index + verb.Length)..] : s[verb.Index..];
            // "I want to buy headphones" is worth comparing, "I have to buy milk" isn't.
            look |= Shopping.IsMatch(s);
            return [new("thought") { Title = Short(Sentence(title)), Text = Sentence(s) + ".", LookUp = look }];
        }
        return Errand.IsMatch(s) ? Reminder(s) : null;
    }

    static readonly Regex Sum = Rx(@"^(?<ask>(?:what(?:'s| is)|how much is|calculate|vad är|hur mycket är|räkna ut)\s+)?(?<sum>[\d(][\d\s.,+*/x×÷()%-]*(?:(?:of|av)\s+[\d.,]+)?)\s*=?$");

    /// <summary>"12*15", "15% of 240" and "split 450 by 3", worked out here and now. "12/1" and "9-13" are a date and hours.</summary>
    static string? Sums(string s)
    {
        s = Regex.Replace(s, @"^(?:split|divide|dela)\s+([\d.,]+)(?:\s*kr)?\s+(?:by|between|with|in|på|med|mellan)\s+(\d+)(?:\s+(?:people|of us|ways|personer|st))?$", "$1 / $2", Any);
        s = Regex.Replace(Regex.Replace(Regex.Replace(Regex.Replace(s, @"(?<=\d) plus (?=\d)", " + ", Any), @"(?<=\d) minus (?=\d)", " - ", Any), @"(?<=\d) (?:times|gånger) (?=\d)", " * ", Any), @"(?<=\d) (?:divided by|delat (?:med|på)) (?=\d)", " / ", Any);
        if (Sum.Match(s) is not { Success: true } m || !Regex.IsMatch(m.Groups["sum"].Value, m.Groups["ask"].Success ? @"\d\s*(?:[-+*/x×÷]|%\s+(?:of|av))\s*[\d(]" : @"\d\s*(?:[+*x×÷]|\s[-/]\s|%\s+(?:of|av))\s*[\d(]", Any)) return null;
        var shown = m.Groups["sum"].Value.Trim();
        var plain = Regex.Replace(Regex.Replace(shown, @"(?<=\d)[\s,](?=\d{3}(?!\d))", ""), @"(?<=\d),(?=\d)", ".").Replace('x', '*').Replace('X', '*').Replace('×', '*').Replace('÷', '/');
        plain = Regex.Replace(plain, @"([\d.]+)\s*%\s*(?:of|av)\s*", "$1/100*", Any);
        if (plain.Contains('%')) return null;
        try
        {
            var value = Convert.ToDouble(new System.Data.DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture }.Compute(Regex.Replace(plain, @"(?<![\d.])\d+(?![\d.])", "$0.0"), null), System.Globalization.CultureInfo.InvariantCulture);
            return double.IsFinite(value) ? $"{shown} = {value.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ')}" : null;
        }
        catch (Exception e) when (e is System.Data.DataException or OverflowException or FormatException or DivideByZeroException or InvalidCastException) { return null; }
    }

    /// <summary>"2 hours", "an hour" or "3 dagar" in minutes.</summary>
    static int Minutes(string said)
    {
        said = said.ToLowerInvariant();
        if (said is "half an hour" or "en halvtimme") return 30;
        var m = Regex.Match(said, @"^(?<n>\d+|\p{L}+?)[ -]?(?<u>min|h|tim|d|w|v)\p{L}*$");
        var n = int.TryParse(m.Groups["n"].Value, out var digits) ? digits : Array.IndexOf(Numbers, m.Groups["n"].Value) is >= 0 and var place ? place % 12 + 1 : 1;
        return n * m.Groups["u"].Value switch { "min" => 1, "h" or "tim" => 60, "d" => 24 * 60, _ => 7 * 24 * 60 };
    }

    /// <summary>What it applied for, and start, stop and the time of the daily run.</summary>
    static List<Step>? Jobs(string s)
    {
        if (JobsStop.IsMatch(s)) return [new("jobs") { Which = "stop" }];
        if (JobsStart.IsMatch(s)) return [new("jobs") { Which = "start" }];
        if (!Regex.IsMatch(s, @"appl(?:y|ied)|applications?|autopilot|\bsök|ansök|jobb?s?\s?(?:hunt|search|sök)", Any)) return null;
        // The calendar only looks ahead, but what I've applied for is behind me.
        if (Yesterday.Match(s) is { Success: true } y) return JobsAsk.IsMatch(s[..y.Index].TrimEnd()) ? [new("jobs") { Date = "yesterday" }] : null;
        var cut = Cut.From(s);
        // "Apply every day at 9". Without "every day" it's more likely a reminder for me.
        if (cut is { Start: not null, Repeat: "daily" } && JobsApply.IsMatch(cut.Rest)) return [cut.Step("jobs") with { Which = "time", Date = null, Repeat = null }];
        return cut.Start is null && cut.Repeat is null && JobsAsk.IsMatch(cut.Rest) ? [new("jobs") { Date = cut.Date }] : null;
    }

    /// <summary>
    /// Looks for it in my calendar. "When is Ramadan?" is a question like any other if it isn't there,
    /// but only my calendar can know about my flight or the dentist.
    /// </summary>
    static Step Find(string which, string s) =>
        Twins.Known(FirstWord(which)) ? new("day") { Which = which } : new("day") { Which = which, Text = Sentence(s) + "?", LookUp = true };

    /// <summary>Two or more things in a row, when each of them can be read by itself.</summary>
    static List<Step>? Each(string s)
    {
        // "Och sen måste jag" is "jag måste" once it stands by itself.
        var parts = Next.Split(s).Where(p => p.Trim().Length > 0).Select(p => Regex.Replace(p, @"^(måste|behöver|ska) jag\b", "jag $1", Any)).ToList();
        if (parts.Count is < 2 or > 4) return null;
        var steps = new List<Step>();
        foreach (var part in parts)
        {
            if (Read(part) is not [{ Do: "event" or "remind" or "thought" or "learnt" or "look" or "cancel" or "move" } step]) return null;
            steps.Add(Following(step, steps.LastOrDefault(x => x.Date is not null)));
        }
        return steps;
    }

    /// <summary>The day in the message, if there's exactly one. The AI forgets it now and then.</summary>
    public static string? OnlyDay(string message) => Cut.From(message) is { Date: { } day, Repeat: null } cut && !LooksUnread(cut.Rest) ? day : null;

    /// <summary>"Move it to 3" is about the clock.</summary>
    static string Hour(string s) => Regex.Replace(s, $@"^(\d{{1,2}}(?:[:.]\d\d)?|{Number})(?=$| (?:on|tomorrow|today|på|imorgon|idag)\b)", "at $1", Any);

    /// <summary>"8 tonight" and "8 in the morning" are times too, even without "at".</summary>
    static readonly Regex HourOfPart = Rx(@"(?<![\d:.]|\b(?:at|by|kl|kl\.|klockan|around|till|to|-) )\b(\d{1,2})(?= (?:tonight|ikväll|i kväll|(?:in the|this) (?:morning|afternoon|evening)|(?:tomorrow|imorgon) (?:morning|afternoon|evening|night|bitti|kväll)|på (?:morgonen|förmiddagen|eftermiddagen|kvällen))\b)");

    /// <summary>"Kom ihåg att köpa mjölk" is something to do. "Kom ihåg att Sara är allergisk" is something to know.</summary>
    static bool ToDo(string first, string second) =>
        Doing.Contains(first.ToLowerInvariant())
        || (first.EndsWith('a') && char.IsLower(first[0]) && !Regex.IsMatch(second, "^(?:är|har|heter|gillar|bor|fyller|tycker|kommer|inte|kan|ska|vill|och)$", Any));

    /// <summary>A day or a time and nothing else, like "tomorrow at 9". That's the answer when I'm asked when.</summary>
    public static Step? When(string message)
    {
        var s = Regex.Replace(Polite.Replace(message.Trim().TrimEnd('.', '!', '?'), ""), @"^(?:(?:yes|yeah|ok|okay|sure|ja|maybe|kanske)[, ]+)?(?:let'?s say|make it|do it|say|(?:what|how) about|ta|kör|säg)?\s*", "", Any);
        s = Regex.Replace(s, @"^(?:the one|that one|den|det)\s+(?:that'?s |som är )?(?=(?:on|at|in|from|på|om|kl|i|tomorrow|today|imorgon|idag)\b)", "", Any);
        return Cut.From(Hour(s)) is { Rest: "", Found: true } cut ? cut.Step("when") : null;
    }

    static List<Step>? Reminder(string rest)
    {
        rest = Regex.Replace(rest, @"(?<=\S\s+\S.*)\s+(?:later(?: on| today)?|senare(?: idag)?|some ?time|någon gång)$", "", Any); // no time, so I'm asked
        if (Relative.IsMatch(rest)) return null;
        // "When I get home" isn't a time. The place goes along, so the answer can say what it can't do yet.
        var place = Place.Match(rest);
        var cut = Cut.From(place.Success ? rest[..place.Index] : rest);
        var title = Trim(cut.Rest);
        if (title.Length == 0 && place.Success) return null; // "when I get home, call mum"
        if (cut.OnlyTopic) return [new("remind") { Title = Sentence(rest), Exact = true }]; // "text Omar about the weekend" doesn't say when
        if (LooksUnread(title)) return null;
        var step = cut.Step("remind");
        // "Print the report before Friday": on Friday it's too late.
        if (Regex.Match(title, @"\s+(?:before|innan|före)$", Any) is { Success: true } b && step.Date is { } day)
        {
            title = title[..b.Index];
            if (step.Start is null) step = step with { Date = "before " + day };
        }
        if (step.Loose && NightPrayer.IsMatch(title)) step = InTheEvening(step);
        return [step with { Title = title.Length > 0 ? Sentence(title) : null, Place = place.Success ? place.Value : null }];
    }

    static List<Step>? Event(Cut cut)
    {
        var s = Regex.Replace(cut.Rest, @"\s*\b(?:in|to|into|i|till) (?:my |the |min )?(?:calendar|kalender|kalendern)\b", "", Any);
        var going = Going.Match(s = s.Trim());
        // "I'm working on my thesis today" is talk. With a time or another day it's a plan.
        if (going.Success && cut is { Start: null, Part: null, Date: "today" or "idag" or "i dag" }) return null;
        s = Regex.Replace(s[going.Length..], @"^(?:add|put(?: in)?|book|schedule|enter|lägg (?:in|till)|boka(?: in)?|skriv in|i have|i've got|we have|jag har|vi har|there's|there is|det är|it's(?= .*\b(?:birthday|party|wedding|anniversary|graduation)\b)|i got(?= (?:an? |my )?(?:\S+ ){0,2}?(?:appointment|meeting|dentist|doctor|exam|interview|class|lecture|shift|flight|training)\b))\s+", "", Any);
        s = Name(Regex.Replace(s, @"\s+(?:is|are|starts|är|börjar)$", "", Any));
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (cut.OnlyTopic) return Doing.Contains(words.FirstOrDefault("").ToLowerInvariant()) ? Reminder(s) : null;
        if (words.Length is 0 or > 9 || words is ["one" or "One" or "thing" or "sak"] || NotAnEvent.Contains(words[0].ToLowerInvariant()) || Relative.IsMatch(s) || LooksUnread(s)) return null;
        // "Call mum at 5" is something to do, not somewhere to be.
        if (Doing.Contains(words[0].ToLowerInvariant()) && cut.End is null) return [cut.Step("remind") with { Title = Sentence(s) }];
        // "… at Kungsgatan 12": a name with a capital at the end is where it is.
        var at = Regex.Match(s, @"^(?<what>.+?)\s+(?:(?i:at|in|på|hos|vid|i)|@)\s+(?<where>\p{Lu}[\p{L}'\-]*(?:\s+(?:\p{Lu}[\p{L}'\-]*|\d+\p{L}?))*|\p{L}+(?:gatan|vägen|gränd|torget|allén)(?:\s+\d+\p{L}?)?)$");
        return [Tonight(cut.Step("event") with { Title = Sentence(at.Success ? at.Groups["what"].Value : s), Place = at.Success ? at.Groups["where"].Value : null })];
    }

    static readonly Regex EveningThing = Rx(@"\b(?:dinner|supper|iftar|party|drinks|pub|bar|club|cinema|movies?|film|concert|after ?work|middag|kvällsmat|fest(?:en)?|bio|konsert(?:en)?|krogen|utgång|table|bord|isha|ishaa|maghrib|tarawee?h|witr)\b");
    // Fajr "at 5:30" is before the sun is up, and isha "at 8" is after it's gone.
    static readonly Regex Dawn = Rx(@"\b(?:fajr|fajir|subh|suhoor|suhur|sahur|sehri|tahajjud|sunrise|soluppgång(?:en)?)\b");
    static readonly Regex NightPrayer = Rx(@"\b(?:isha|ishaa|maghrib|tarawee?h|witr)\b");


    /// <summary>Dinner "at 8" is in the evening.</summary>
    static Step Tonight(Step s) => s.Loose && s.Title is { } title && EveningThing.IsMatch(title) ? InTheEvening(s) : s;

    static Step InTheEvening(Step s)
    {
        static string Later(string t) => $"{int.Parse(t[..2]) + 12:00}{t[2..]}";
        var start = Later(s.Start!);
        return s with { Start = start, End = s.End is { } e && string.CompareOrdinal(e, start) < 0 && string.CompareOrdinal(e, "12:00") < 0 ? Later(e) : s.End, Loose = false };
    }

    /// <summary>
    /// Something said right after something else: "dentist on Tuesday at 3 and then gym at 6" is all on Tuesday,
    /// and "work until 5, then Omar at 8" is in the evening.
    /// </summary>
    internal static Step Following(Step s, Step? before)
    {
        if (s is not { Do: "event" or "remind", Date: null, In: null, Repeat: null, Start: not null } || before?.Date is null) return s;
        s = s with { Date = before.Date };
        return s.Loose && before.Start is { Length: 5 } at && string.CompareOrdinal(s.Start, at) < 0 ? InTheEvening(s) : s;
    }

    static List<Step>? DayQuestion(string s)
    {
        var wide = InMonth.Match(s); // "in January", "week 2"
        var cut = Cut.From(wide.Success ? InMonth.Replace(s, " ", 1) : s);
        var words = cut.Rest.ToLowerInvariant().Split([' ', ',', '?'], StringSplitOptions.RemoveEmptyEntries);
        if (cut.In is not null || (wide.Success && cut.Date is not null)) return null;
        var free = words.Any(w => w is "free" or "available" or "ledig" or "ledigt" or "lediga" or "gap" or "gaps" or "lucka" or "luckor");
        if (words.Length == 0 || !words.All(w => DayWords.Contains(w) || (free && FreeWords.Contains(w)))) return null;
        var date = cut.Date ?? (!wide.Success ? null : wide.Groups["w"].Success ? $"week {wide.Groups["w"].Value}" : $"{wide.Groups["m"].Value} {wide.Groups["y"].Value}".Trim().ToLowerInvariant()) ?? (words.Any(w => w is "week" or "veckan") ? "week" : null);
        return free || words.Any(DaySigns.Contains) || (cut is { Date: not null, Start: null } && words is ["what's"] or ["what", "is"] or ["vad", "är"]) ? [new("day") { Date = date, Free = free }] : null;
    }

    static bool HasDay(string s) => Cut.From(s).Date is not null;

    /// <summary>True if there's still a day or a time in there that the rules missed.</summary>
    static bool LooksUnread(string s) => Regex.IsMatch(s, $@"\b(?:{Weekday}|every|varje|tomorrow|imorgon|today|idag|\d{{1,2}}[:.]\d\d|klockan|o'?clock)\b", Any);

    static string FirstWord(string s) => s.Split(' ', 2)[0].ToLowerInvariant();

    /// <summary>The name of a thing: "the dentist" is "dentist".</summary>
    static string Name(string s) => Regex.Replace(Trim(s), @"^(?:(?:the|a|an|my|our|en|ett|min|mitt|mina|den|det|vår|vårt)\s+)+", "", Any);

    /// <summary>Takes off the small words that are left hanging when the day and time are gone.</summary>
    static string Trim(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', ',', '.', ';', ':', '-', '–', '!', '?');
        for (var before = ""; before != s;)
        {
            before = s;
            s = Regex.Replace(s, @"^(?:to|that|about|for|att|om|till|och|and|of|on|at|på|by|i att)\s+|\s+(?:to|on|at|for|by|from|in|på|kl|klockan|till|den|i|om|and|och|the|this|från|vid|att)$|^(?:to|on|at|for|by|på|till|den|att|kl)$", "", Any).Trim(' ', ',', '.', '-', '–');
        }
        return s;
    }

    /// <summary>"Att heapsort inte är stabil" is "heapsort är inte stabil" when it stands by itself.</summary>
    static string Fact(string s) => Sentence(Regex.Replace(s, @"^((?:\S+ ){1,4}?)inte (är|har|kan|får|ska|var|blir|finns|går|behöver|måste)\b", "$1$2 inte", Any));

    internal static string Sentence(string s) => (s = Trim(s)).Length == 0 ? "" : char.ToUpper(s[0]) + s[1..];

    /// <summary>A title: the first words, cut between two of them.</summary>
    internal static string Short(string s)
    {
        if (s.Length <= 60) return s;
        var cut = s.LastIndexOf(' ', 60);
        return s[..(cut > 20 ? cut : 60)].TrimEnd(',', '.', ' ') + "…";
    }

    // ---- The day and the time ----

    /// <summary>A sentence with its day and time taken out, one after the other.</summary>
    sealed class Cut
    {
        public string Rest { get; private set; } = "";
        public string? Date { get; private set; }
        public string? Start { get; private set; }
        public string? End { get; private set; }
        public string? Part { get; private set; }
        public string? Repeat { get; private set; }
        public int? In { get; private set; }
        public bool Found => Date is not null || Start is not null || In is not null || Repeat is not null;
        /// <summary>The day is what it's about, as in "text Omar about Friday".</summary>
        public bool OnlyTopic => Date is not null && Start is null && Repeat is null && Topic.IsMatch(Rest);
        static readonly Regex Topic = Rx(@"\babout$");

        public Step Step(string kind) => new(kind) { Date = Date, Start = Start ?? Part, End = End, In = In, Repeat = Repeat, Exact = true, Loose = _loose };
        bool _loose, _dawn;

        static readonly Regex EveryPart = Rx(@"\b(?:every|each|varje) (?<x>day|dag|" + Quick.Part + @")\b|\b(?:daily|dagligen)\b");
        static readonly Regex EveryWeekday = Rx(@"\b(?:(?:every|each|varje) (?:weekday|vardag)|(?:on )?weekdays|(?:på )?vardagar)\b");
        static readonly Regex EveryNamed = Rx($@"\b(?:(?:every|each|varje) (?<d>{Weekday})|(?:on |på )?(?<d>{Weekday})(?:s|ar))(?:\s?(?<p>{Quick.Part}))?\b");
        static readonly Regex EveryLong = Rx(@"\b(?:(?:every|each|varje) (?<x>week|vecka|month|månad|year|år)|(?<x>weekly|monthly|yearly))\b");
        static readonly Regex InTime = Rx(@"\b(?:in|om) (?:(?<half>half an hour|(?:en )?halvtimme|en halv timme)|(?<quarter>a quarter of an hour|(?:en )?kvart)|(?<n>\d{1,3}|an?|en|ett|" + Number + @")\s?(?<u>minutes?|mins?|minuter|minut|hours?|hrs?|h|timmar|timme|tim))\b");
        static readonly Regex DateLong = Rx($@"(?:\b(?:on|by|from|på|till|den|the|från)\s+)*\b(?:(?<iso>20\d\d-\d\d-\d\d)|(?<n>\d{{1,2}})(?:st|nd|rd|th|:e|:a|\.)?\s+(?:of\s+)?(?<m>{Month})(?:\s+(?<y>20\d\d))?|(?<m>{Month})\s+(?:the\s+)?(?<n>\d{{1,2}})(?:st|nd|rd|th)?(?![:.]\d)(?:,?\s+(?<y>20\d\d))?|(?<n>\d{{1,2}})/(?<s>\d{{1,2}}))\b");
        static readonly Regex DateNumber = Rx(@"\b(?:on |by |till )?(?:the (?<n>\d{1,2})(?:st|nd|rd|th)|(?:på )?den (?<n>\d{1,2})(?::e|:a|e|a)?)\b");
        static readonly Regex DateNear = Rx($@"(?:\b(?:on|by|for|from|på|till|nu på|från)\s+)?\b(?:(?<d>(?:the )?day after tomorrow|i övermorgon|övermorgon|tomorrow|imorgon|i morgon|imorn|today|idag|i dag|new year'?s eve|nyårsafton|new year'?s day|nyårsdagen|christmas eve|julafton|christmas day|juldagen|valentine'?s day|alla hjärtans dag|(?:next |this |nästa )?(?:{Weekday}))(?:s?\s?(?<p>{Quick.Part})(?:en)?)?|(?<e>tonight|this evening|ikväll|i kväll)|(?<a>this afternoon|i eftermiddag))\b(?:\s+(?<h>\d{{1,2}})(?![\d:./]|\s*(?:-|–|am\b|pm\b|(?:to|till|until) \d|people|personer|st\b|{Month})))?");
        static readonly Regex DateWide = Rx(@"(?:\b(?:on|for|på|i|under)\s+)?\b(?<d>(?:in|om) (?:\d{1,2}|a|en) (?:days?|weeks?|months?|dagar|dag|veckor|vecka|månader|månad)|next week|this week|the week|nästa vecka|denna vecka|den här veckan|veckan|(?:next |this |the |nästa )?(?:weekend|helgen|helg)|next month|this month|nästa månad|den här månaden)\b");
        const string Clock = @"\d{1,2}(?:[:.]\d{2})?";
        static readonly Regex TimeSpan = Rx($@"(?:\b(?<pre>from|between|at|från|mellan|kl\.?|klockan)\s+)?\b(?<a>{Clock})\s*(?<x>am|pm)?\s*(?:-|–|\bto\b|\btill\b|\buntil\b|\band\b|\boch\b)\s*(?<b>{Clock})\s*(?<y>am|pm)?\b(?![:.]\d)");
        static readonly Regex TimeSpoken = Rx($@"\b(?:(?:at|by|around|before|kl\.?|klockan|vid|runt|innan)\s+)?(?<k>half past|quarter past|quarter to|halv|kvart över|kvart i)\s+(?<n>{Number}|\d{{1,2}})\b");
        static readonly Regex TimeAt = Rx($@"\b(?:at|by|around|before|kl\.?|klockan|vid|runt|innan|@)\s*(?:(?<c>{Clock})|(?<n>{Number}))\s*(?<x>am\b|pm\b|a\.m\.?|p\.m\.?|o'?clock\b)?(?!\s*(?:people|personer|%|kr\b))(?=\W|$)");
        static readonly Regex TimeBare = Rx(@"\b(?<c>\d{1,2}[:.]\d{2})\s*(?<x>am\b|pm\b)?|\b(?<c>\d{1,2})\s*(?<x>am|pm|a\.m\.?|p\.m\.?|o'?clock)(?=\W|$)");
        static readonly Regex InPart = Rx(@"\b(?:in the (?<p>morning|afternoon|evening)|at (?<p>night|noon|lunch(?:time)?|midday)|på (?<p>morgonen|förmiddagen|eftermiddagen|kvällen|natten)|(?:vid|till|efter) (?<p>lunch))\b");

        public static Cut From(string s)
        {
            var c = new Cut { Rest = " " + HourOfPart.Replace(s, "at $1") + " ", _dawn = Dawn.IsMatch(s) };
            c.Read(s);
            c.Rest = Quick.Trim(c.Rest);
            return c;
        }

        Match? Take(Regex r)
        {
            var m = r.Match(Rest);
            if (!m.Success || m.Length == 0) return null;
            Rest = Rest[..m.Index] + " " + Rest[(m.Index + m.Length)..];
            return m;
        }

        void Read(string said)
        {
            if (Take(EveryWeekday) is not null) Repeat = "weekdays";
            else if (Take(EveryPart) is { } ep) { Repeat = "daily"; Part = PartOf(ep.Groups["x"].Value); }
            else if (Take(EveryNamed) is { } en) { Repeat = "weekly"; Date = en.Groups["d"].Value.ToLowerInvariant(); Part = PartOf(en.Groups["p"].Value); }
            else if (Take(EveryLong) is { } el) Repeat = el.Groups["x"].Value.ToLowerInvariant() switch { "month" or "månad" or "monthly" => "monthly", "year" or "år" or "yearly" => "yearly", _ => "weekly" };

            if (Take(InTime) is { } it)
                In = it.Groups["half"].Success ? 30 : it.Groups["quarter"].Success ? 15
                    : (Count(it.Groups["n"].Value) ?? 1) * (it.Groups["u"].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase) || it.Groups["u"].Value.StartsWith("t", StringComparison.OrdinalIgnoreCase) ? 60 : 1);

            // The clock goes first where it could be mistaken for a date, like "14.30".
            string? bare = null;
            if (Date is null)
            {
                if (Take(DateLong) is { } dl)
                    Date = dl.Groups["iso"].Success ? dl.Groups["iso"].Value : dl.Groups["s"].Success ? $"{dl.Groups["n"].Value}/{dl.Groups["s"].Value}"
                        : $"{dl.Groups["n"].Value} {dl.Groups["m"].Value}{(dl.Groups["y"].Success ? " " + dl.Groups["y"].Value : "")}".ToLowerInvariant();
                else if (Take(DateNear) is { } dn)
                {
                    Date = dn.Groups["d"].Success ? Regex.Replace(dn.Groups["d"].Value.ToLowerInvariant(), "^(the|this) ", "") : "today";
                    Part = dn.Groups["e"].Success ? "evening" : dn.Groups["a"].Success ? "afternoon" : PartOf(dn.Groups["p"].Value) ?? Part;
                    if (dn.Groups["h"].Success) bare = dn.Groups["h"].Value;
                }
                else if (Take(DateNumber) is { } nr) Date = nr.Groups["n"].Value;
                else if (Take(DateWide) is { } dw) Date = Regex.Replace(dw.Groups["d"].Value.ToLowerInvariant(), "^(the|this|denna|den här) ", "").Replace("månaden", "month");
                // "Friday 1 January": the weekday is only said once more.
                if (Date is not null && char.IsDigit(Date[0])) Rest = Regex.Replace(Rest, $@"\b(?:on |på )?(?:{Weekday})\b,?", " ", Any);
            }
            if (Take(InPart) is { } ip) Part = PartOf(ip.Groups["p"].Value) ?? Part;

            var span = TimeSpan.Match(Rest);
            if (span.Success && (span.Groups["pre"].Success || span.Value.Contains(':') || span.Value.Contains('.') || span.Groups["y"].Success || Date is not null) && Take(TimeSpan) is { } ts)
            {
                var y = ts.Groups["y"].Value;
                var (a, b) = (At(ts.Groups["a"].Value, ts.Groups["x"].Success ? ts.Groups["x"].Value : y), At(ts.Groups["b"].Value, y));
                if (a is not null && b is not null && Until(a, b, ts.Groups["b"].Value) is { } end) (Start, End) = (a, end);
                else Rest += " o'clock"; // unread, so the AI gets it
            }
            else if (Take(TimeSpoken) is { } sp && Count(sp.Groups["n"].Value) is { } h && h <= 12)
            {
                var (hour, minute) = sp.Groups["k"].Value.ToLowerInvariant() switch
                {
                    "halv" => (h - 1, 30), "half past" => (h, 30), "quarter past" or "kvart över" => (h, 15), _ => (h - 1, 45),
                };
                Start = At($"{(hour == 0 ? 12 : hour)}:{minute:00}", "");
            }
            else if ((Take(TimeAt) ?? Take(TimeBare)) is { } t) Start = At(t.Groups["n"].Success ? Count(t.Groups["n"].Value) + "" : t.Groups["c"].Value, t.Groups["x"].Value);
            else if (bare is not null) Start = At(bare, "");
        }

        /// <summary>When it ends. "5 to 7" is until 19:00, and "22 to 6" is until the next morning.</summary>
        static string? Until(string start, string end, string said)
        {
            if (string.CompareOrdinal(end, start) > 0) return end;
            var (hour, minutes) = (int.Parse(Regex.Match(said, @"^\d+").Value), end[2..]);
            if (hour >= 12) return null;
            var evening = $"{hour + 12:00}{minutes}";
            if (!said.StartsWith('0') && string.CompareOrdinal(evening, start) > 0) return evening;
            return string.CompareOrdinal(start, "17:00") >= 0 ? $"{hour:00}{minutes}" : null;
        }

        /// <summary>"5" to "17:00". A small number is in the afternoon, unless it says morning or starts with a zero.</summary>
        string? At(string clock, string half)
        {
            var p = clock.Replace('.', ':').Split(':');
            var hour = int.Parse(p[0]);
            var minute = p.Length > 1 ? int.Parse(p[1]) : 0;
            if (hour > 23 || minute > 59) return null;
            half = half.Replace(".", "").ToLowerInvariant();
            if (half == "pm" && hour < 12) hour += 12;
            else if (half == "am") hour %= 12;
            else if (hour is >= 1 and < 12 && Part is "evening" or "night" && hour is >= 1 and < 12) hour += 12;
            else if (hour is >= 1 and <= 6 && Part is not "morning" && !_dawn && !clock.StartsWith('0')) hour += 12;
            else if (hour is >= 7 and <= 11 && Part is null && !clock.StartsWith('0')) _loose = true;
            return $"{hour:00}:{minute:00}";
        }

        static string? PartOf(string p) => p.ToLowerInvariant() switch
        {
            "morning" or "morgon" or "morgonen" or "bitti" or "förmiddag" or "förmiddagen" => "morning",
            "noon" or "midday" or "lunch" or "lunchtime" => "noon",
            "afternoon" or "eftermiddag" or "eftermiddagen" => "afternoon",
            "evening" or "kväll" or "kvällen" => "evening",
            "night" or "natt" or "natten" => "night",
            _ => null,
        };

        static int? Count(string n)
        {
            if (int.TryParse(n, out var i)) return i;
            n = n.ToLowerInvariant();
            if (n is "a" or "an" or "en") return 1;
            var at = Array.IndexOf(Numbers, n);
            return at < 0 ? null : at % 12 + 1;
        }
    }
}
