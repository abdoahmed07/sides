using System.Text.Json;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Ads from other Swedish job boards, like The Hub, Ingenjörsjobb and Studentjob, through Arbetsförmedlingen's
/// JobAd Links (open data, no key). It gives the start of each ad and a link to the site it's on.
/// </summary>
public sealed class JobLinksSource(HttpClient http, TimeSpan? retryDelay = null)
{
    public const string BaseUrl = "https://links.api.jobtechdev.se/joblinks";
    const int PageSize = 100;
    const int MaxOffset = 2000;

    /// <summary>Every open ad in these fields that isn't on Platsbanken.</summary>
    public async Task<List<Ad>> FetchAsync(IEnumerable<string> fields, IReadOnlyDictionary<string, int> placePoints, CancellationToken ct = default)
    {
        var ads = new List<Ad>();
        foreach (var field in fields)
        {
            for (int offset = 0; offset <= MaxOffset; offset += PageSize)
            {
                var url = $"{BaseUrl}?occupation-field={Uri.EscapeDataString(field)}&exclude_source=arbetsformedlingen.se&offset={offset}&limit={PageSize}";
                var (total, page) = Parse(await SitePage.GetAsync(http, url, "JobAd Links", retryDelay, ct: ct), placePoints);
                ads.AddRange(page);
                if (offset + PageSize >= total) break;
            }
        }
        return ads;
    }

    public static (int Total, List<Ad> Ads) Parse(string json, IReadOnlyDictionary<string, int> placePoints)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var ads = new List<Ad>();
            foreach (var h in doc.RootElement.GetProperty("hits").EnumerateArray())
            {
                var link = List(h, "source_links").Select(l => Str(l, "url")).FirstOrDefault(u => u is not null);
                if (Str(h, "id") is not { } id || Str(h, "headline") is not { } title || link is null) continue;
                var place = List(h, "workplace_addresses").OrderByDescending(a => placePoints.GetValueOrDefault(Str(a, "region") ?? "")).FirstOrDefault();
                ads.Add(new Ad
                {
                    Id = "jl-" + id,
                    Headline = title.Trim(),
                    Employer = h.TryGetProperty("employer", out var e) ? Str(e, "name") : null,
                    Municipality = Str(place, "municipality"),
                    Region = Str(place, "region"),
                    Published = DateTime.TryParse(Str(h, "publication_date"), out var d) ? d : null,
                    Link = link,
                    Text = Str(h, "brief") ?? "",
                });
            }
            return (doc.RootElement.GetProperty("total").GetProperty("value").GetInt32(), ads);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AdSourceException("JobAd Links answered with something that doesn't look like jobs.", e);
        }
    }

    static List<JsonElement> List(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : [];

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
