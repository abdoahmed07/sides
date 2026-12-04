using System.Text.Json;
using JobSearch.Core.Letters;

namespace Inbox.Core;

/// <summary>What the sorting decided about one email.</summary>
public sealed record Sorting(bool Important, string? Category, string? Summary);

/// <summary>Decides if an email matters. Behind an interface so the tests don't need the AI.</summary>
public interface IMailAi
{
    Task<Sorting> SortAsync(MailFull mail, bool wroteTo, CancellationToken ct = default);
}

public static class Categories
{
    public static readonly string[] All =
        ["people", "school", "work", "money", "travel", "orders", "security", "accounts", "news", "ads", "social", "other"];

    public static string? Clean(string? c) => c?.Trim().ToLowerInvariant() is { } x && All.Contains(x) ? x : null;
}

/// <summary>Asks the local AI (Ollama). Nothing leaves this Mac.</summary>
public sealed class OllamaMailAi(HttpClient http, string baseUrl, string model, string aboutMe) : IMailAi
{
    public async Task<Sorting> SortAsync(MailFull mail, bool wroteTo, CancellationToken ct = default)
    {
        var answer = await Ollama.GenerateAsync(http, baseUrl, model, Prompt(mail, wroteTo, aboutMe), json: true, temperature: 0.1, ct: ct);
        return Read(answer) ?? throw new LetterException("The local AI's answer wasn't the JSON it was asked for.");
    }

    public static string Prompt(MailFull mail, bool wroteTo, string aboutMe)
    {
        var r = mail.Row;
        var body = mail.Body.Length > 1500 ? mail.Body[..1500] + " …" : mail.Body;
        var me = string.IsNullOrWhiteSpace(aboutMe) ? "" : $"About me: {aboutMe.Trim()}\n";
        return $$"""
            You sort my email. Decide if this email is important to me.
            {{me}}
            Important means I should read it or do something: a real person writing to me personally, school, an answer
            about a job (an interview, a test, an offer, a rejection, or a question for me), money (bills, bank, salary,
            tax), government or healthcare, a booking or ticket for something coming up, a delivery that needs me,
            or a security alert I didn't expect.
            Not important: newsletters, ads, offers and sales, social media notifications, job alert lists, surveys,
            "we updated our terms", and automatic confirmations that something was received (an application, an order,
            a form) when they ask nothing of me.

            Category, one of: people, school, work, money, travel, orders, security, accounts, news, ads, social, other.
            Summary: one short sentence in English. Say what happened, like "Ericsson got your application for
            Software Developer." Add what I need to do only if there is something, like "Reply with a time for a call."
            Don't start with "This email" or with a verb telling me to do something I don't need to do.

            Answer only with JSON: {"important": true or false, "category": "...", "summary": "..."}

            From: {{(r.FromName is null ? r.FromAddress : $"{r.FromName} <{r.FromAddress}>")}}
            {{(wroteTo ? "I have written to this address before.\n" : "")}}{{(r.IsBulk ? "Sent to a mailing list (it has an unsubscribe link).\n" : "")}}Subject: {{r.Subject}}
            Attachments: {{(mail.Attachments.Count == 0 ? "none" : string.Join(", ", mail.Attachments))}}

            {{body}}
            """;
    }

    public static Sorting? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("important", out var imp) || imp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return null;
            var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim() : null;
            var category = root.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return new Sorting(imp.GetBoolean(), Categories.Clean(category) ?? "other", string.IsNullOrEmpty(summary) ? null : summary);
        }
        catch (JsonException) { return null; }
    }
}
