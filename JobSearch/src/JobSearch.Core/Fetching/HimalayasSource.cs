using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JobSearch.Core.Fetching;

/// <summary>Why a remote job was left out, or null if I can apply.</summary>
public static class RemoteRules
{
    // Ads that need a work permit or citizenship I don't have, or a place I don't live in.
    static readonly Regex NotForMe = new(
        @"\b(us|u\.s\.|united states|american) citizens?(hip)?\b|authori[sz]ed to work in the (us|u\.s\.|united states|uk|united kingdom|canada)|" +
        @"right to work in the (uk|united kingdom|us|united states|canada|australia)|must (reside|live|be based|be located) in the (us|u\.s\.|united states|uk|united kingdom|canada|usa)|" +
        @"(us|u\.s\.|usa)-based (only|candidates)|security clearance|green card|\bw-?2\b only|located in (the )?(us|usa|united states) only",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex ContractorWords = new(
        @"independent contractor|\bb2b\b|contract(or)? basis|as a (freelancer|contractor)|1099\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <param name="countries">Countries the job allows. Empty means anywhere.</param>
    /// <param name="timezones">UTC offsets the job allows. Empty means any.</param>
    public static string? WhyNot(Settings s, IReadOnlyList<string> countries, IReadOnlyList<double> timezones,
        string? employmentType, string text)
    {
        if (countries.Count > 0 && !countries.Contains(s.RemoteCountry, StringComparer.OrdinalIgnoreCase))
            return $"not open to {s.RemoteCountry}";
        if (timezones.Count > 0 && !timezones.Any(t => s.RemoteTimezones.Contains(t)))
            return "working hours outside my time zone";
        if (!s.RemoteContractors && (string.Equals(employmentType, "Contractor", StringComparison.OrdinalIgnoreCase) || ContractorWords.IsMatch(text)))
            return "contractor, not employed";
        if (NotForMe.Match(text) is { Success: true } m)
            return $"asks for \"{m.Value}\"";
        return null;
    }
}

/// <summary>
/// Remote jobs from anywhere, from Himalayas (himalayas.app/jobs/api). Free, no key.
/// Its terms allow a personal tool like this one within the documented rate limits.
/// </summary>
public sealed class HimalayasSource(HttpClient http, string baseUrl = "https://himalayas.app/jobs/api/search", TimeSpan? pause = null)
{
    public sealed record Page(int Total, List<RemoteJob> Jobs);

    /// <summary>One remote job, with the fields the rules need.</summary>
    public sealed record RemoteJob(Ad Ad, IReadOnlyList<string> Countries, IReadOnlyList<double> Timezones, string? EmploymentType);

    public sealed record Result(List<Ad> Ads, int Skipped, Dictionary<string, int> SkippedWhy)
    {
        /// <summary>Himalayas stopped answering partway, so some searches are missing.</summary>
        public bool Partial { get; init; }
    }

    /// <summary>
    /// Every remote job open to my country for each search, newest first, until
    /// it reaches jobs published before <paramref name="since"/> or maxPages.
    /// </summary>
    public async Task<Result> FetchAsync(Settings s, DateTime since, CancellationToken ct = default)
    {
        var seen = new HashSet<string>();
        var ads = new List<Ad>();
        var why = new Dictionary<string, int>();
        foreach (var query in s.RemoteSearches)
        {
            for (int page = 1; page <= s.RemoteMaxPages; page++)
            {
                var url = $"{baseUrl}?q={Uri.EscapeDataString(query)}&country={Uri.EscapeDataString(s.RemoteCountry)}&sort=recent&page={page}";
                Page p;
                try { p = Parse(await GetAsync(url, ct)); }
                catch (AdSourceException) when (ads.Count + why.Count > 0)
                {
                    // Keep what came before. The next fetch starts from the last one that worked.
                    return new Result(ads, why.Values.Sum(), why) { Partial = true };
                }
                foreach (var j in p.Jobs.Where(j => seen.Add(j.Ad.Id)))
                {
                    var no = RemoteRules.WhyNot(s, j.Countries, j.Timezones, j.EmploymentType, j.Ad.Headline + "\n" + j.Ad.Text);
                    if (no is null) { ads.Add(j.Ad); continue; }
                    var key = no.StartsWith("asks for") ? "asks for work rights or a place I don't have" : no;
                    why[key] = why.GetValueOrDefault(key) + 1;
                }
                if (p.Jobs.Count < 20 || p.Jobs.All(j => j.Ad.Published < since)) break;
                await Task.Delay(pause ?? TimeSpan.FromSeconds(1.5), ct); // be gentle, there is no key
            }
        }
        return new Result(ads, why.Values.Sum(), why);
    }

    async Task<string> GetAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            HttpResponseMessage res;
            try { res = await http.GetAsync(url, ct); }
            catch (HttpRequestException e) when (attempt >= 3)
            {
                throw new AdSourceException("Couldn't reach Himalayas. Remote jobs are skipped this time.", e);
            }
            catch (HttpRequestException)
            {
                await Task.Delay((pause ?? TimeSpan.FromSeconds(1)) * 2, ct);
                continue;
            }
            using (res)
            {
                // Too many requests: wait as long as it asks, at most a minute.
                if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 4)
                {
                    var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(20);
                    await Task.Delay(pause is { } p ? p : (wait > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : wait) + TimeSpan.FromSeconds(1), ct);
                    continue;
                }
                if ((int)res.StatusCode >= 500 && attempt < 3)
                {
                    await Task.Delay((pause ?? TimeSpan.FromSeconds(1)) * 3 * attempt, ct);
                    continue;
                }
                if (!res.IsSuccessStatusCode)
                    throw new AdSourceException($"Himalayas answered {(int)res.StatusCode}. Remote jobs are skipped this time.");
                return await res.Content.ReadAsStringAsync(ct);
            }
        }
    }

    public static Page Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var jobs = new List<RemoteJob>();
            foreach (var j in root.GetProperty("jobs").EnumerateArray())
            {
                var guid = Str(j, "guid");
                var title = Str(j, "title");
                if (guid is null || title is null) continue;
                var type = Str(j, "employmentType");
                var seniority = Strings(j, "seniority");
                var ad = new Ad
                {
                    Id = Id(guid),
                    Headline = title.Trim(),
                    Employer = Str(j, "companyName"),
                    Municipality = Place(Strings(j, "locationRestrictions")),
                    Region = Place(Strings(j, "locationRestrictions")),
                    Published = Unix(j, "pubDate"),
                    Deadline = Unix(j, "expiryDate"),
                    Link = guid,
                    ApplyLink = Str(j, "applicationLink"),
                    WorkingHours = type switch { "Full Time" => "Heltid", "Part Time" => "Deltid", _ => type },
                    WorkplaceModel = "Distansarbete",
                    ExperienceRequired = seniority.Count == 0 ? null : !seniority.Any(x => x.StartsWith("Entry", StringComparison.OrdinalIgnoreCase)),
                    Text = PlainText(Str(j, "description") ?? Str(j, "excerpt") ?? ""),
                };
                var tz = j.TryGetProperty("timezoneRestrictions", out var t) && t.ValueKind == JsonValueKind.Array
                    ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToList()
                    : [];
                jobs.Add(new RemoteJob(ad, Strings(j, "locationRestrictions"), tz, type));
            }
            int total = root.TryGetProperty("totalCount", out var tc) && tc.ValueKind == JsonValueKind.Number ? tc.GetInt32() : jobs.Count;
            return new Page(total, jobs);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AdSourceException("Himalayas answered with something that doesn't look like jobs.", e);
        }
    }

    /// <summary>A short, stable id that can't clash with Platsbanken's numbers.</summary>
    public static string Id(string guid) =>
        "hm-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(guid)))[..12].ToLowerInvariant();

    /// <summary>Where it's open, in a few words: "Remote, worldwide", "Remote, Sweden" or "Remote, 40 countries".</summary>
    static string Place(List<string> countries) => countries.Count switch
    {
        0 => "Remote, worldwide",
        1 => $"Remote, {countries[0]}",
        <= 3 => $"Remote, {string.Join(", ", countries)}",
        _ => $"Remote, {countries.Count} countries",
    };

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    static DateTime? Unix(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        long? s = v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt64(),
            JsonValueKind.String when long.TryParse(v.GetString(), out var n) => n,
            _ => null,
        };
        return s is null ? null : DateTimeOffset.FromUnixTimeSeconds(s.Value).LocalDateTime;
    }

    static string PlainText(string html)
    {
        var t = Regex.Replace(html, @"<br\s*/?>|</p>|</li>|</h\d>", "\n", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, "<[^>]+>", " ");
        t = WebUtility.HtmlDecode(t);
        t = Regex.Replace(t, @"[ \t ]+", " ");
        return Regex.Replace(t, @"\n\s*\n+", "\n").Trim();
    }
}
