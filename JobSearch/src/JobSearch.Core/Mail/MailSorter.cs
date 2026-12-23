using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Letters;
using JobSearch.Core.People;

namespace JobSearch.Core.Mail;

/// <summary>What an email is, with one short sentence about it, and the job and company if it names them.</summary>
public sealed record MailSort(MailKind Kind, string Summary, string? Role = null, string? Company = null);

/// <summary>Sorts an email. Behind an interface so the tests don't need the AI.</summary>
public interface IMailSorter
{
    Task<MailSort> SortAsync(MailHeader mail, string body, string? job, CancellationToken ct = default);

    /// <summary>Sorts an answer to an email I sent from the People page.</summary>
    Task<MailSort> SortAnswerAsync(MailHeader mail, string body, Outreach mine, CancellationToken ct = default) => SortAsync(mail, body, null, ct);
}

/// <summary>Sorting by common phrases in Swedish and English. Used when the AI is off.</summary>
public sealed class RuleMailSorter : IMailSorter
{
    static readonly (MailKind Kind, Regex Words)[] Rules =
    [
        (MailKind.Offer, Words(@"erbjudande om anställning|erbjuda dig (en )?(tjänst|anställning)|anställningsavtal|job offer|offer of employment|pleased to offer you")),
        (MailKind.Rejection, Words(@"tyvärr|unfortunately|gått vidare med (en )?annan|valt att gå vidare med|inte gå vidare|other candidates|andra kandidater|not (be )?moving forward|decided to (proceed|move forward) with|will not be (taking|progressing)|regret to inform")),
        (MailKind.Interview, Words(@"intervju|interview|boka (en )?tid|book a (time|slot|call)|schedule a (call|meeting|time)|videosamtal|teams-möte|phone screen|träffa dig|meet you|ett första samtal|ett kort samtal|a (short|first) call")),
        (MailKind.Test, Words(@"kodtest|coding (test|challenge|assignment)|assessment|personlighetstest|logiktest|arbetsprov|hemuppgift|take-home|case-uppgift|codility|hackerrank|alva labs|testgorilla")),
        (MailKind.Received, Words(@"tack för din ansökan|tack för att du sökt|vi har (tagit emot|mottagit) din ansökan|thank(s| you) for (your application|applying)|we have received your application|your application has been received|application received")),
    ];

    // Only for answers to me: "apply through the ad" and "I'll get back to you" are in every other job email too.
    static readonly Regex CallWords = Words(@"\b(ringa|ringer) (upp )?dig\b|\b(kort|ett) samtal\b|\bcall you\b|\ba (quick|short) (call|chat)\b|\bring mig\b|\b(call me|give me a call)\b");
    static readonly Regex SendWords = Words(@"\bskicka (gärna |över |med )*(dina?|ditt|några|ett|en)\b|\bsend (me|us|over) ");
    static readonly Regex LaterWords = Words(@"återkomme?r|skicka[rt] (det|ditt mejl|ditt cv|dina uppgifter|din ansökan) vidare|hör vi av oss|get back to you|forward(ed|ing)? your");
    static readonly Regex ApplyWords = Words(@"\b(ansök|sök|ansöka|söka)\b[^.\n]{0,40}\b(via|genom|här|på vår|direkt)\b|ansökningar? (via|genom)\b|skicka (gärna )?in (din|en) ansökan|registrera (gärna )?(dig|ditt cv|din profil)|apply (through|via|on|here|for|directly)|submit (your|an) application|register your (cv|resume|profile)");

    static readonly Regex ContactWords = Words(@"\b(hör|höra) (gärna )?av dig till (?!mig|oss)|\bvänd dig (gärna )?till (?!mig|oss)|\bkontakta (gärna )?(min|vår|mina|våra)\b|\bmejla (gärna )?(till )?\S+@|\bdu (kan|ska|bör|borde) (kontakta|mejla|prata med|höra av dig till) (?!mig|oss)|\breach (her|him|them) (at|on)\b|\breach out to (?!me|us)|\bget in touch with (?!me|us)|\bcontact (my|our)\b|\byou (can|could|should) (contact|email|talk to|try) (?!me|us)");

    static Regex Words(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Where my own email starts: "> ...", "Från: ...", "Den 7 jan. 2027 kl. 08:30 skrev Test Person <...>:" and the like.
    static readonly Regex Quote = new(
        @"^[ \t]*(>|-{2,}[ \t]*(ursprungligt|original|vidarebefordrat|forwarded)|_{10,}|(från|from):[ \t].+$|.{4,160}\b(skrev|wrote)\b.{0,100}(\n.{0,100})?:[ \t]*$)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>What they wrote themselves, without my email quoted under it.</summary>
    public static string WithoutQuote(string body)
    {
        body = body.ReplaceLineEndings("\n");
        var quote = Quote.Match(body);
        var own = quote.Success ? body[..quote.Index].Trim() : "";
        return own.Length > 0 ? own : body.Trim();
    }

    public static MailKind Kind(string subject, string body)
    {
        var text = subject + "\n" + body;
        foreach (var (kind, words) in Rules)
            if (words.IsMatch(text)) return kind;
        return MailKind.Other;
    }

    public Task<MailSort> SortAsync(MailHeader mail, string body, string? job, CancellationToken ct = default) =>
        Task.FromResult(new MailSort(Kind(mail.Subject, body), mail.Subject));

    public Task<MailSort> SortAnswerAsync(MailHeader mail, string body, Outreach mine, CancellationToken ct = default)
    {
        var own = WithoutQuote(body);
        var kind = Kind("", own); // the subject is mine
        // "Unfortunately not, but try my colleague" isn't a no when I asked who can help.
        if (kind == MailKind.Rejection && mine.Kind is OutreachKind.Ask or OutreachKind.Other or OutreachKind.Open && ContactWords.IsMatch(own)) kind = MailKind.Contact;
        else if (kind is MailKind.Other or MailKind.Received)
            kind = CallWords.IsMatch(own) ? MailKind.Interview : ApplyWords.IsMatch(own) ? MailKind.Apply : ContactWords.IsMatch(own) ? MailKind.Contact
                : own.Contains('?') || SendWords.IsMatch(own) ? MailKind.Question : LaterWords.IsMatch(own) ? MailKind.Received : kind;
        var first = own.ReplaceLineEndings(" ");
        return Task.FromResult(new MailSort(kind, first.Length > 140 ? first[..140].TrimEnd() + "..." : first));
    }
}

/// <summary>Sorts with the local AI, and falls back to the rules if it can't.</summary>
public sealed class OllamaMailSorter(HttpClient http, string baseUrl, string model) : IMailSorter
{
    public static string Prompt(MailHeader mail, string body, string? job)
    {
        var text = body.Length > 3000 ? body[..3000] : body;
        return $$"""
            I applied for jobs. Read this email and say what it is.

            Answer with JSON only: {"kind": "...", "summary": "...", "role": "...", "company": "..."}
            kind is one of:
            - "interview": they want to talk to me or meet me, or ask me to book a time
            - "test": they want me to do a test, a coding task or an assessment
            - "offer": they offer me the job
            - "rejection": they won't go further with me
            - "received": they only confirm they got my application and ask nothing of me
            - "other": about a job I applied for, but none of the above, for example they ask me a question or for a document
            - "notjob": not about a job application at all, like a newsletter, a job alert or an ad
            summary: one short sentence in English with what they want from me and any date or deadline. At most 25 words.
            role: the job title as the email writes it, like "Junior IT-support", or null if it doesn't name one.
            company: the company I applied to, or null if it doesn't say. For a recruiting firm, the firm's name.

            {{(job is null ? "" : $"It may be about this job: {job}\n")}}
            From: {{mail.FromName}} <{{mail.FromAddress}}>
            Subject: {{mail.Subject}}

            {{text}}
            """;
    }

    public static string AnswerPrompt(MailHeader mail, string body, Outreach mine)
    {
        var own = RuleMailSorter.WithoutQuote(body);
        if (own.Length > 3000) own = own[..3000];
        var asked = mine.Kind switch
        {
            OutreachKind.FollowUp => "I had applied for a job there and wrote to ask how it's going",
            OutreachKind.Apply => "I applied for a job there by email",
            OutreachKind.Open => "I sent them an open application by email, not for one of their ads, and asked if they know someone else who can help me if they have nothing",
            OutreachKind.Ask => "I wrote to ask if I could be a match for a job they advertise, and if not, if they know someone else who can help me. I haven't applied for it yet",
            _ => "I wrote that I'm looking for my first full-time job in IT, and asked if they can help me or know someone who can",
        };
        return $$"""
            {{asked}}. Now they have answered. Read their answer and say what it is.

            Answer with JSON only: {"kind": "...", "summary": "..."}
            kind is one of:
            - "interview": they want to talk to me, call me or meet me, or ask when I have time
            - "test": they want me to do a test, a coding task or an assessment
            - "offer": they offer me a job
            - "apply": they want me to apply or register through the ad, a link or their website
            - "question": they ask me something, or want me to send something
            - "contact": they tell me to contact someone else, or give me a person, an address or a company to try
            - "rejection": they say no and nothing more: they can't help, don't take juniors, the job is gone, or they chose others
            - "received": they only say thanks or that they'll get back to me, and ask nothing of me
            - "other": none of the above
            If it's a no for now but they want me to do something, pick what they want me to do.
            summary: one short sentence in English with what they say and what they want from me, with any date. At most 25 words.

            From: {{mail.FromName}} <{{mail.FromAddress}}>
            Subject: {{mail.Subject}}

            {{own}}
            """;
    }

    /// <summary>Reads the AI's JSON. Null if it isn't what was asked for.</summary>
    public static MailSort? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var kind = doc.RootElement.GetProperty("kind").GetString()?.Trim().ToLowerInvariant();
            var summary = doc.RootElement.TryGetProperty("summary", out var s) ? s.GetString()?.Trim() : null;
            MailKind? k = kind switch
            {
                "interview" => MailKind.Interview, "test" => MailKind.Test, "offer" => MailKind.Offer,
                "apply" => MailKind.Apply, "question" => MailKind.Question, "contact" => MailKind.Contact,
                "rejection" => MailKind.Rejection, "received" => MailKind.Received, "other" => MailKind.Other,
                "notjob" or "not_job" or "not job" => MailKind.NotJob, _ => null,
            };
            string? Opt(string name) =>
                doc.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString()!.Trim() is { Length: > 0 and <= 120 } v
                && !v.Equals("null", StringComparison.OrdinalIgnoreCase) ? v : null;
            return k is null ? null : new MailSort(k.Value, LetterPrompt.Clean(summary ?? ""), Opt("role"), Opt("company"));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<MailSort> SortAsync(MailHeader mail, string body, string? job, CancellationToken ct = default)
    {
        try
        {
            var answer = await Ollama.GenerateAsync(http, baseUrl, model, Prompt(mail, body, job), json: true, temperature: 0, ct: ct);
            if (Read(answer) is { } sort)
                return sort.Summary.Length > 0 ? sort : sort with { Summary = mail.Subject };
        }
        catch (LetterException) { /* the AI is off, use the rules */ }
        return await new RuleMailSorter().SortAsync(mail, body, job, ct);
    }

    public async Task<MailSort> SortAnswerAsync(MailHeader mail, string body, Outreach mine, CancellationToken ct = default)
    {
        try
        {
            var answer = await Ollama.GenerateAsync(http, baseUrl, model, AnswerPrompt(mail, body, mine), json: true, temperature: 0, ct: ct);
            if (Read(answer) is { Summary.Length: > 0 } sort) return sort;
        }
        catch (LetterException) { /* the AI is off, use the rules */ }
        return await new RuleMailSorter().SortAnswerAsync(mail, body, mine, ct);
    }
}
