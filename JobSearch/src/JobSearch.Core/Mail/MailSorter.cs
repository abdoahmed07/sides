using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Letters;

namespace JobSearch.Core.Mail;

/// <summary>What an email is, with one short sentence about it, and the job and company if it names them.</summary>
public sealed record MailSort(MailKind Kind, string Summary, string? Role = null, string? Company = null);

/// <summary>Sorts an email. Behind an interface so the tests don't need the AI.</summary>
public interface IMailSorter
{
    Task<MailSort> SortAsync(MailHeader mail, string body, string? job, CancellationToken ct = default);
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

    static Regex Words(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static MailKind Kind(string subject, string body)
    {
        var text = subject + "\n" + body;
        foreach (var (kind, words) in Rules)
            if (words.IsMatch(text)) return kind;
        return MailKind.Other;
    }

    public Task<MailSort> SortAsync(MailHeader mail, string body, string? job, CancellationToken ct = default) =>
        Task.FromResult(new MailSort(Kind(mail.Subject, body), mail.Subject));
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
}
