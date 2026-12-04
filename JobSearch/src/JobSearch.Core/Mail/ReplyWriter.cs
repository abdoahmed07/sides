using JobSearch.Core.Letters;

namespace JobSearch.Core.Mail;

/// <summary>Writes a reply draft I read, change and send myself.</summary>
public static class ReplyPrompt
{
    public static string Build(StoredMail mail, string? job, Profile me)
    {
        var lang = LetterPrompt.Detect(mail.Subject + " " + mail.Body) == Language.Swedish ? "Swedish" : "English";
        var body = mail.Body.Length > 4000 ? mail.Body[..4000] : mail.Body;
        return $"""
            Write a short reply in {lang} to this email about a job I applied for.

            Rules:
            - Answer what they ask, and nothing more.
            - If they suggest times, say one of them works and write their options as {(lang == "Swedish" ? "[välj: ...]" : "[pick: ...]")} with only their times, for example {(lang == "Swedish" ? "[välj: tisdag 9 december kl 10 / torsdag 11 december kl 14]" : "[pick: Tuesday 9 December at 10 / Thursday 11 December at 14]")}.
            - If they ask me to suggest times or book through a link, write {(lang == "Swedish" ? "[tider som passar mig]" : "[times that suit me]")} or say I'll book through the link.
            - Never make up dates, times or other facts.
            - If they rejected me: thank them, and ask briefly if they have any feedback. No more than that.
            - If they sent a test or a form: say thanks and that I'll do it, with their deadline if they gave one.
            - Never promise anything or claim skills. Use only what's in the email.
            - Don't end with a question or "let me know" unless they asked me something I can't answer.
            - 40 to 120 words. Short sentences, everyday words, like a real person writes. No em dashes.
            - Greet them by first name if the email is signed with one, otherwise "Hej," in Swedish or "Hello," in English.
            - End with my name: {me.Name}. No subject line.
            - Write only the reply, nothing before or after it.

            {(job is null ? "" : $"The job: {job}\n")}
            From: {mail.FromName} <{mail.FromAddress}>
            Subject: {mail.Subject}

            {body}
            """;
    }

    public static async Task<string> WriteAsync(HttpClient http, string baseUrl, string model, StoredMail mail, string? job, Profile me, CancellationToken ct = default) =>
        LetterPrompt.Clean(await Ollama.GenerateAsync(http, baseUrl, model, Build(mail, job, me), ct: ct));

    /// <summary>Addresses that don't take replies: I answer through the link in the email instead.</summary>
    public static bool NoReply(string address) =>
        System.Text.RegularExpressions.Regex.IsMatch(address, @"no-?reply|do-?not-?reply|noreply|notifications?@|mailer-daemon", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
