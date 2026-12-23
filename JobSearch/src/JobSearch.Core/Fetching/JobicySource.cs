using System.Globalization;
using System.Text.Json;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Remote tech jobs from Jobicy (jobicy.com/jobs-rss-feed), the last week's. Free, no key.
/// It asks for a link back to the ad there, which is where the list's links go.
/// </summary>
public sealed class JobicySource(HttpClient http, string baseUrl = "https://jobicy.com/api/jobs", TimeSpan? retryDelay = null)
{
    /// <summary>Its names for the kinds of job I look for. "admin" is DevOps.</summary>
    const string Industries = "engineering,data-science,qa-testing,admin,cybersecurity";

    public async Task<List<Ad>> FetchAsync(Settings s, CancellationToken ct = default)
    {
        var country = s.RemoteCountry.ToLowerInvariant().Replace(' ', '-');
        var url = $"{baseUrl}?geo={Uri.EscapeDataString(country)}&industry={Industries}&count=100";
        return Parse(await SitePage.GetAsync(http, url, "Jobicy", retryDelay, ct: ct), s);
    }

    /// <summary>The jobs I can apply for. The search already left out the ones closed to my country.</summary>
    public static List<Ad> Parse(string json, Settings s)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var ads = new List<Ad>();
            foreach (var j in doc.RootElement.GetProperty("jobs").EnumerateArray())
            {
                string? Str(string name) => j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (Str("jobTitle") is not { } title || Str("url") is not { } link) continue;
                var types = j.TryGetProperty("jobTypeSlugs", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.ToString()).ToList() : [];
                var text = HimalayasSource.PlainText(Str("jobDescription") ?? "");
                bool contractor = types.Count > 0 && types.All(x => x is "contract" or "freelance");
                if (RemoteRules.WhyNot(s, [], [], contractor ? "Contractor" : null, title + "\n" + text) is not null) continue;
                var level = Str("jobLevel") ?? "";
                ads.Add(new Ad
                {
                    Id = "jobicy-" + j.GetProperty("id"),
                    Headline = title.Trim(),
                    Employer = Str("companyName"),
                    Municipality = "Remote, " + string.Join(", ", (Str("jobGeo") ?? "worldwide").Split(',', StringSplitOptions.TrimEntries)),
                    Published = Date(Str("pubDate")),
                    Deadline = Date(Str("expiryDate")),
                    Link = link,
                    WorkingHours = types is ["part-time"] ? "Deltid" : null,
                    WorkplaceModel = "Distansarbete",
                    ExperienceRequired = level.Contains("Entry") || level.Contains("Junior") ? false : null,
                    Text = text,
                });
            }
            return ads;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AdSourceException("Jobicy answered with something that doesn't look like jobs.", e);
        }
    }

    static DateTime? Date(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.LocalDateTime : null;
}
