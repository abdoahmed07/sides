using System.Text.Json;
using System.Text.RegularExpressions;

namespace JobSearch.Core.Letters;

public sealed record FormAnswer(string Question, string Answer);

/// <summary>
/// Answers the questions an application form asks, like "Describe how you meet the requirements, max 80 words"
/// or "Can you work on site in Gothenburg? Yes / Partly / No". The answers are for copying into the form.
/// </summary>
public static class FormAnswers
{
    public static string Build(string? ad, string questions, Profile me, Language language)
    {
        var lang = language == Language.Swedish ? "Swedish" : "English";
        ad = (ad ?? "").Trim();
        if (ad.Length > 6000) ad = ad[..6000];
        return $$"""
            An application form asks the questions below. Write my answers in {{lang}}, ready to paste into the form.

            Rules:
            - Find each question in the text. Leave out headings, buttons and other text that isn't a question.
            - Written as me, "I" / "jag". Short sentences, everyday words, like a real person writes.
            - If a question gives a limit ("max 80 words", "max 80 ord", "500 tecken"), stay under it.
              Without a limit, answer in two to four sentences.
            - If a question has choices (like "Ja / Delvis / Nej" or "Yes / No"), answer with one of the choices only.
            - Use only facts from "About me". Never invent experience, skills, grades, years or projects.
            - If I don't have something the question asks about, say so honestly in one short sentence and name what I have that is close.
            - For a question about how I meet the requirements: check the ad's main requirements one by one against "About me".
              Name the ones I meet with a concrete project or job from "About me" as proof. For the ones I don't meet
              (like years of work, a degree I haven't finished, or a tool I haven't used), say plainly that I don't have it yet.
            - A skill listed in "About me" is something I've used in studies or projects, not paid work, unless "About me" says it was a job.
            - Name real projects, courses and jobs from "About me" instead of general words like "experience of systems development".
            - If the answer isn't in "About me" (like a start date, salary or notice period), answer "[Fill in yourself]".
            - No em dashes. No greeting, no name, no sign-off.
            - No filler like "I am excited", "passionate", "dynamic", "leverage", "aligns with",
              "med stort intresse", "brinner för", "driven". Say concrete things instead.

            Answer only with JSON: {"answers": [{"question": "the question, short", "answer": "my answer"}]}

            {{(ad.Length > 0 ? "The job ad:\n" + ad + "\n\n" : "")}}The questions:
            {{questions.Trim()}}

            About me:
            {{me.Facts}}
            """;
    }

    /// <summary>The answers in the AI's JSON. Empty ones are left out, and the text is tidied like a letter.</summary>
    public static List<FormAnswer> Read(string json)
    {
        var list = new List<FormAnswer>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Array) return list;
            foreach (var a in answers.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                var q = Str(a, "question");
                var ans = Str(a, "answer");
                if (ans is null) continue;
                list.Add(new FormAnswer(q ?? "", LetterPrompt.Clean(ans)));
            }
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>Words in an answer, counted the way forms count them.</summary>
    public static int Words(string text) => Regex.Matches(text, @"\S+").Count;

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
            ? p.GetString()!.Trim() : null;
}
