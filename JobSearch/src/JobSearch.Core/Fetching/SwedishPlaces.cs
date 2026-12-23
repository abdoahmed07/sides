using System.Text.RegularExpressions;
using JobSearch.Core.Mail;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Finds the municipality and region of a place written in any way, like "Gothenburg, Sweden" or "Kista".
/// Platsbanken says which region an ad is in, other sites only name a city.
/// </summary>
/// <param name="regionOf">Municipalities and their region, from the ads I already have.</param>
/// <param name="points">Points by region, from my settings. With more than one place, the best one comes first.</param>
public sealed class SwedishPlaces(IReadOnlyDictionary<string, string> regionOf, IReadOnlyDictionary<string, int> points)
{
    // What people write, and the municipality it means. Å, ä and ö are left out on both sides.
    static readonly Dictionary<string, string> AlsoCalled = new()
    {
        ["gothenburg"] = "Göteborg", ["vastra gotaland"] = "Göteborg", ["vastra frolunda"] = "Göteborg", ["askim"] = "Göteborg",
        ["hisings backa"] = "Göteborg", ["hisings karra"] = "Göteborg", ["torslanda"] = "Göteborg",
        ["kista"] = "Stockholm", ["bromma"] = "Stockholm", ["hagersten"] = "Stockholm", ["arsta"] = "Stockholm", ["alvsjo"] = "Stockholm",
        ["johanneshov"] = "Stockholm", ["spanga"] = "Stockholm", ["vallingby"] = "Stockholm", ["kungens kurva"] = "Huddinge",
    };

    readonly Dictionary<string, string> _municipality = Names(regionOf);

    static Dictionary<string, string> Names(IReadOnlyDictionary<string, string> regionOf)
    {
        var all = regionOf.Keys.ToDictionary(Fold);
        foreach (var (name, municipality) in AlsoCalled)
            if (regionOf.ContainsKey(municipality)) all.TryAdd(name, municipality);
        return all;
    }

    // Longest first, so "Upplands Väsby" isn't read as "Väsby". The s is for "Stockholms län".
    Regex? _anyName;
    Regex AnyName => _anyName ??= new(
        $@"(?<![a-z])({string.Join('|', _municipality.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape).DefaultIfEmpty("(?!)"))})s?(?![a-z])",
        RegexOptions.CultureInvariant);

    static string Fold(string s) => MailMatcher.Ascii(s.ToLowerInvariant());

    /// <summary>The Swedish municipalities these places name, best region first. Empty if none is in Sweden.</summary>
    public List<(string Municipality, string Region)> Find(IEnumerable<string> places)
    {
        var text = Fold(string.Join(" ; ", places));
        // "Solna, Stockholm County" is Solna. The county only counts when it's all there is.
        var cities = Regex.Replace(text, @"[^,;]*\b(county|lan)\b", " ");
        var found = AnyName.Matches(cities);
        if (found.Count == 0) found = AnyName.Matches(text);
        return found.Select(m => _municipality[m.Groups[1].Value]).Distinct()
            .Select(m => (m, regionOf[m])).OrderByDescending(x => points.GetValueOrDefault(x.Item2)).ToList();
    }

    static readonly Regex SwedenWord = new(@"\b(sweden|sverige)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex OpenWord = new(@"\b(europe|eu|eea|emea|nordics?|worldwide|anywhere|global)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool SaysSweden(IEnumerable<string> places) => places.Any(p => SwedenWord.IsMatch(p));

    /// <summary>For remote jobs: open to all of Europe or the world, so to Sweden too.</summary>
    public static bool OpenToSweden(IEnumerable<string> places) => places.Any(p => OpenWord.IsMatch(p));
}
