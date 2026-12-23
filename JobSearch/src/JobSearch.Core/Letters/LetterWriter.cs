using System.Text.RegularExpressions;

namespace JobSearch.Core.Letters;

public enum Language { English, Swedish }

/// <summary>Writes a cover letter. Behind an interface so a paid model can replace the local one.</summary>
public interface ILetterWriter
{
    Task<string> WriteAsync(LetterRequest request, CancellationToken ct = default);
}

public sealed record LetterRequest(string Headline, string? Employer, string AdText, Profile Me, Language Language);

/// <summary>The AI couldn't write the letter. The message says why in plain words.</summary>
public sealed class LetterException(string message, Exception? inner = null) : Exception(message, inner);

public static class LetterPrompt
{
    static readonly Regex Words = new(@"\p{L}+", RegexOptions.CultureInvariant);
    static readonly HashSet<string> Swedish = ["och", "att", "du", "vi", "för", "med", "är", "som", "på", "en", "det", "har", "inom", "dig", "oss"];
    static readonly HashSet<string> English = ["and", "the", "you", "we", "for", "with", "are", "our", "to", "of", "in", "a", "is", "your", "will"];

    /// <summary>Swedish if the ad has more common Swedish words than English ones.</summary>
    public static Language Detect(string text)
    {
        int sv = 0, en = 0;
        foreach (Match m in Words.Matches(text.ToLowerInvariant()))
        {
            if (Swedish.Contains(m.Value)) sv++;
            else if (English.Contains(m.Value)) en++;
        }
        return sv > en ? Language.Swedish : Language.English;
    }

    /// <summary>
    /// The language to write to them in. "Skicka ditt CV på engelska" in a Swedish ad means English. If they
    /// don't ask for one, or take both, it's the language the ad is in.
    /// </summary>
    public static Language ForAd(string text)
    {
        bool sv = false, en = false;
        foreach (Match m in Wish.Matches(text))
        {
            var (s, e) = (Regex.IsMatch(m.Value, "svenska|swedish", RegexOptions.IgnoreCase), Regex.IsMatch(m.Value, "engelska|english", RegexOptions.IgnoreCase));
            if (s != e) { sv |= s; en |= e; }
        }
        return sv != en ? (sv ? Language.Swedish : Language.English) : Detect(OpenToAll.Replace(text, ""));
    }

    // "Your CV in English", "ansökan och personligt brev på svenska", to the end of the sentence. Not "du som söker kan skriva på engelska".
    static readonly Regex Wish = new(
        @"\b(ansök(an|ning\w*)?|cv\w*|personligt brev|applications?|apply|resumes?|résumés?|cover letters?)\b((?!kommunic|uttryck|\btala|\bprata|\bskriva\b|flytande|fluen|speak|communic)[^.!?\n]){0,60}?\b(på|in) (svenska|engelska|swedish|english)\b[^.!?\n]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Platsbanken adds this in Swedish to English ads too.
    static readonly Regex OpenToAll = new(@"Öppen för alla\s+Vi fokuserar på din kompetens.*?efter dina behov\.", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public static string Build(LetterRequest r)
    {
        var lang = r.Language == Language.Swedish ? "Swedish" : "English";
        var ad = r.AdText.Length > 6000 ? r.AdText[..6000] : r.AdText;
        return $"""
            Write a short cover letter in {lang} for the job below.

            Rules:
            - Use only facts from "About me". Never invent experience, skills, grades or projects.
            - If the job asks for something I don't have, don't claim it. Say what I have that is close, or leave it out.
            - Pick the two or three facts that matter most for this job and connect each one to what the ad asks for.
            - 150 to 230 words. Short sentences, everyday words, like a real person writes.
            - No em dashes. No filler like "I am excited", "passionate", "dynamic", "leverage", "I am confident that",
              "strong background", "aligns with", "proficient in", "demonstrate my ability",
              "med stort intresse", "brinner för", "stark bakgrund", "driven", "på en djupare nivå". Say concrete things instead.
            - Start with "Hej," in Swedish or "Hello," in English, not a name.
            - End with my name: {r.Me.Name}. No address block, no date, no subject line.
            - Write only the letter, nothing before or after it.

            The job: {r.Headline}{(r.Employer is null ? "" : " at " + r.Employer)}

            The ad:
            {ad}

            About me:
            {r.Me.Facts}
            """;
    }

    /// <summary>
    /// A short answer for forms that ask "why are you interested in this job?".
    /// Same rules as the letter, but two to four sentences and no greeting.
    /// </summary>
    public static string BuildWhy(LetterRequest r)
    {
        var lang = r.Language == Language.Swedish ? "Swedish" : "English";
        var ad = r.AdText.Length > 6000 ? r.AdText[..6000] : r.AdText;
        return $"""
            An application form asks: "Why are you interested in this job?" Write my answer in {lang}.

            Rules:
            - Two to four sentences, 40 to 80 words. Written as me, "I" / "jag".
            - Name one or two concrete things in the ad that I want to work with, and connect them to facts from "About me".
            - Use only facts from "About me". Never invent experience, skills, grades or projects.
            - Short sentences, everyday words. No em dashes. No greeting, no name, no sign-off.
            - No filler like "I am excited", "passionate", "dynamic", "leverage", "aligns with",
              "med stort intresse", "brinner för", "driven". Say concrete things instead.
            - Write only the answer, nothing before or after it.

            The job: {r.Headline}{(r.Employer is null ? "" : " at " + r.Employer)}

            The ad:
            {ad}

            About me:
            {r.Me.Facts}
            """;
    }

    /// <summary>Tidies what the model wrote: no em dashes, no markdown, no chatter around the letter.</summary>
    public static string Clean(string text)
    {
        var t = text.Trim().Trim('`').Trim();
        t = Regex.Replace(t, @"\*\*(.+?)\*\*", "$1");
        t = t.Replace(" — ", ", ").Replace("—", ", ").Replace(" – ", ", ");
        return t.Trim();
    }
}

/// <summary>Writes letters with a local model through Ollama (http://127.0.0.1:11434).</summary>
public sealed class OllamaLetterWriter(HttpClient http, string baseUrl, string model) : ILetterWriter
{
    public async Task<string> WriteAsync(LetterRequest request, CancellationToken ct = default) =>
        LetterPrompt.Clean(await Ollama.GenerateAsync(http, baseUrl, model, LetterPrompt.Build(request), ct: ct));

    public async Task<string> WriteWhyAsync(LetterRequest request, CancellationToken ct = default) =>
        LetterPrompt.Clean(await Ollama.GenerateAsync(http, baseUrl, model, LetterPrompt.BuildWhy(request), ct: ct));

    public async Task<List<FormAnswer>> AnswerAsync(string? ad, string questions, Profile me, Language language, CancellationToken ct = default) =>
        FormAnswers.Read(await Ollama.GenerateAsync(http, baseUrl, model, FormAnswers.Build(ad, questions, me, language), json: true, temperature: 0.3, ct: ct));
}
