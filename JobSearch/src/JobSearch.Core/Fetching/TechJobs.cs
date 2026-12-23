using System.Text.RegularExpressions;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Tells tech jobs from the rest by their title. Company sites list every kind of job,
/// from nurses to sales, while Platsbanken can be asked for IT jobs only.
/// </summary>
public static class TechJobs
{
    // "Affärsutvecklare" and "business developer" develop something else than software.
    static readonly Regex OtherDevelopers = new(
        @"\w*(affärs|verksamhets|organisations|fastighets|projekt|produktions|kompetens|process|skol|metod|kvalitets|personal|sälj|lednings|hållbarhets|försäljnings|koncept|marknads|sortiments|varumärkes)utveckl\w*|" +
        @"(pedagogisk|strategisk) utvecklare|(business|sales|real estate|property|market|talent) develop\w*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Every kind of title has "AI" in it now, like "Jurist inom AI" and "AI Marketing Manager".
    static readonly Regex OtherWork = new(
        @"\b(jurist|lawyer|legal|controller|marketing|sales|säljare|recruiter|rekryterare|account|copywriter)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex Maker = new(@"utvecklare|developer|engineer|programmer|\bintern\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex Tech = new(
        @"utvecklare|utvecklingsingenjör|developer|programmer|software|mjukvar|programvar|front.?end|back.?end|full.?stack|devops|devsecops|" +
        @"\bweb|embedded|inbyggd|machine learning|\bml\b|\bai\b|\bdata (engineer|scien|analy)|data(ingenjör|analytiker|vetare)|android|\bios\b|c\+\+|c#|" +
        @"\.net\b|\bjava|python|react|\bqa\b|test(are|ingenjör|automat)|\btest(er|ing)?\b|\bsre\b|" +
        @"(cloud|security|systems?|platform|integrations?|solutions?|application|site reliability|firmware|fpga|robotics?|automation|product) engineer|" +
        @"systemingenjör|cyber|game (dev|prog)|spelprogramm|computer (science|vision)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Is(string title)
    {
        title = OtherDevelopers.Replace(title, " ");
        return Tech.IsMatch(title) && (!OtherWork.IsMatch(title) || Maker.IsMatch(title));
    }
}
