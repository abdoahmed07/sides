using System.Text.Json;

namespace JobSearch.Core.Fetching;

/// <summary>One page of search results.</summary>
public sealed record AdPage(int Total, List<Ad> Ads, int Skipped);

/// <summary>
/// Turns the JobSearch API's JSON into ads. Ads that are missing their id,
/// headline or link are skipped and counted, so one odd ad doesn't stop the rest.
/// </summary>
public static class AdParser
{
    public static AdPage Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new AdSourceException("The answer from Arbetsförmedlingen wasn't valid JSON.", e); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("total", out var totalEl))
            {
                throw new AdSourceException("The answer from Arbetsförmedlingen looks different than before (no \"hits\" or \"total\"). The API may have changed.");
            }

            // "total" is {"value": 123} today, but accept a plain number too.
            int total = totalEl.ValueKind == JsonValueKind.Number ? totalEl.GetInt32()
                : totalEl.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32()
                : throw new AdSourceException("The answer from Arbetsförmedlingen has a \"total\" this tool doesn't understand.");

            var ads = new List<Ad>();
            int skipped = 0;
            foreach (var hit in hits.EnumerateArray())
            {
                // Removed ads are expected, so they are dropped without counting.
                if (hit.ValueKind == JsonValueKind.Object && Bool(hit, "removed") == true) continue;
                var ad = ParseAd(hit);
                if (ad is null) skipped++;
                else ads.Add(ad);
            }
            return new AdPage(total, ads, skipped);
        }
    }

    static Ad? ParseAd(JsonElement h)
    {
        if (h.ValueKind != JsonValueKind.Object) return null;

        var id = Str(h, "id");
        var headline = Str(h, "headline");
        var link = Str(h, "webpage_url");
        if (id is null || headline is null || link is null) return null;

        var address = Obj(h, "workplace_address");
        var apply = Obj(h, "application_details");

        return new Ad
        {
            Id = id,
            Headline = headline.Trim(),
            Employer = Str(Obj(h, "employer"), "name"),
            Municipality = Str(address, "municipality"),
            Region = Str(address, "region"),
            Published = Date(h, "publication_date"),
            Deadline = Date(h, "application_deadline"),
            Link = link,
            ApplyLink = Str(apply, "url"),
            ApplyEmail = Str(apply, "email")?.Trim(),
            ApplyReference = Str(apply, "reference")?.Trim(),
            Contacts = Contacts(h),
            WorkingHours = Str(Obj(h, "working_hours_type"), "label"),
            WorkplaceModel = Str(Obj(h, "workplace_model"), "label"),
            ExperienceRequired = Bool(h, "experience_required"),
            Text = Str(Obj(h, "description"), "text") ?? "",
        };
    }

    // Usually a list, but some ads have one person on its own, or plain text in the list.
    static List<AdContact> Contacts(JsonElement h)
    {
        if (!h.TryGetProperty("application_contacts", out var c)) return [];
        return (c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [c])
            .Where(p => Str(p, "email") is not null)
            .Select(p => new AdContact(Str(p, "name")?.Trim(), Str(p, "email")!.Trim(), $"{Str(p, "description")} {Str(p, "contact_type")}".Trim()))
            .ToList();
    }

    static JsonElement? Obj(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Object ? p : null;

    static string? Str(JsonElement? e, string name)
    {
        if (e is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty(name, out var p)) return null;
        var s = p.ValueKind switch
        {
            JsonValueKind.String => p.GetString(),
            JsonValueKind.Number => p.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;

    static DateTime? Date(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}
