using System.Text.RegularExpressions;
using JobSearch.Core.Applying;
using JobSearch.Core.Letters;

namespace Inbox.Core;

/// <summary>
/// Reply drafts. The local AI writes one, I change it, and it opens as a new
/// message in Apple Mail. Nothing is ever sent from here.
/// </summary>
public static class Replies
{
    public static string Prompt(MailFull mail, string myName, string aboutMe, string? note)
    {
        var r = mail.Row;
        var body = mail.Body.Length > 4000 ? mail.Body[..4000] + " …" : mail.Body;
        var me = string.IsNullOrWhiteSpace(aboutMe) ? "" : $"About me: {aboutMe.Trim()}\n";
        var what = string.IsNullOrWhiteSpace(note)
            ? "I haven't said what to answer. Write a short, polite reply to what they ask. Anything only I can decide, like a yes or no, a time or a number, goes in square brackets, like [which day suits me]."
            : $"What I want to say: {note.Trim()}";
        return $"""
            Write my reply to the email below.

            {what}
            {me}
            Rules:
            - Reply in the same language as their email.
            - Short: two to six sentences. Plain, friendly, everyday words, like a real person writes.
            - Never make up facts, dates, times, promises or details about me. If something is missing, use [square brackets].
            - Start with "Hej" or "Hi" and their first name, like "Hej Anna," in Swedish or "Hi Anna," in English. Use "Hej," or "Hi," if there's no name.
            - End with my name: {myName}
            - No em dashes. No subject line. Don't quote their email. Write only the reply.

            Their email
            From: {(r.FromName is null ? r.FromAddress : $"{r.FromName} <{r.FromAddress}>")}
            Subject: {r.Subject}

            {body}
            """;
    }

    public static async Task<string> WriteAsync(HttpClient http, InboxSettings s, MailFull mail, string? note, CancellationToken ct = default) =>
        LetterPrompt.Clean(await Ollama.GenerateAsync(http, s.OllamaUrl, s.Model, Prompt(mail, s.Name, s.AboutMe, note), temperature: 0.4, ct: ct));

    /// <summary>"Re: subject", without piling up Re: and Sv: prefixes.</summary>
    public static string Subject(string subject)
    {
        var clean = Regex.Replace(subject.Trim(), @"^((re|sv|aw|fw|fwd|vb)\s*:\s*)+", "", RegexOptions.IgnoreCase);
        return "Re: " + clean;
    }

    /// <summary>My reply with their email quoted under it, like Mail does.</summary>
    public static EmailDraft Draft(MailFull mail, string text)
    {
        var r = mail.Row;
        var who = r.FromName is null ? r.FromAddress : $"{r.FromName} <{r.FromAddress}>";
        var quoted = string.Join("\n", mail.Body.Split('\n').Take(60).Select(l => "> " + l.TrimEnd()));
        var body = $"{text.Trim()}\n\nOn {r.Received:d MMM yyyy 'at' HH:mm}, {who} wrote:\n\n{quoted}";
        return new EmailDraft(mail.ReplyAddress, Subject(r.Subject), body, Language.English);
    }
}
