using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Jobs from companies' own career sites. Many never reach Platsbanken. The sites run on a few systems
/// (Teamtailor, Ashby, Greenhouse, Lever) that each give every open job as open data, with no key.
/// A site is written as the system and its name there, like "ashby:legora" or "teamtailor:career.example.se".
/// </summary>
public sealed class CompanySites(HttpClient http, SwedishPlaces places)
{
    const int AtOnce = 12;

    /// <param name="Read">The sites that answered. They list every job they have, so a saved ad that's missing from here is closed.</param>
    public sealed record Result(List<Ad> Ads, List<string> Read);

    /// <summary>A job the way the site gives it, before I know if it's in Sweden.</summary>
    sealed record Job(string Number, string Title, string? Company, List<string> Places, bool Remote, bool Hybrid,
        DateTime? Published, string Link, string Text, bool PartTime = false);

    static readonly Dictionary<string, (string Url, Func<string, IEnumerable<Job>> Read)> Systems = new()
    {
        ["teamtailor"] = ("https://{0}/jobs.rss?per_page=500", Teamtailor),
        ["ashby"] = ("https://api.ashbyhq.com/posting-api/job-board/{0}", Ashby),
        ["greenhouse"] = ("https://boards-api.greenhouse.io/v1/boards/{0}/jobs?content=true", Greenhouse),
        ["lever"] = ("https://api.lever.co/v0/postings/{0}?mode=json", Lever),
        ["lever-eu"] = ("https://api.eu.lever.co/v0/postings/{0}?mode=json", Lever),
    };

    /// <summary>Career sites I know from old ads, in career-sites.txt.</summary>
    public static List<string> Known()
    {
        using var file = new StreamReader(typeof(CompanySites).Assembly.GetManifestResourceStream("career-sites.txt")!);
        return file.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith('#')).Select(l => "teamtailor:" + l).ToList();
    }

    /// <summary>Every open job in Sweden, or remote and open to Sweden. A site that doesn't answer is left for the next time.</summary>
    public async Task<Result> FetchAsync(IEnumerable<string> sites, CancellationToken ct = default)
    {
        var ads = new ConcurrentBag<Ad>();
        var read = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(sites.Distinct(), new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (site, ct) =>
        {
            try
            {
                foreach (var ad in await ReadAsync(site, ct)) ads.Add(ad);
                read.Add(site);
            }
            catch (AdSourceException) { }
        });
        return new Result(ads.ToList(), read.ToList());
    }

    /// <summary>One ad again with its full text, or null if it's been taken down.</summary>
    public async Task<Ad?> GetAdAsync(string id, CancellationToken ct = default) =>
        (await ReadAsync(id[..id.LastIndexOf(':')], ct)).FirstOrDefault(a => a.Id == id);

    async Task<List<Ad>> ReadAsync(string site, CancellationToken ct)
    {
        var name = site[(site.IndexOf(':') + 1)..];
        if (!Systems.TryGetValue(site.Split(':')[0], out var system))
            throw new AdSourceException($"I don't know the job system in \"{site}\".");
        var body = await SitePage.GetAsync(http, string.Format(system.Url, Uri.EscapeDataString(name)), name, tries: 1, ct: ct);
        try { return system.Read(body).Select(j => ToAd(site, name, j)).OfType<Ad>().ToList(); }
        catch (Exception e) when (e is XmlException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AdSourceException($"{name} answered with something that doesn't look like jobs.", e);
        }
    }

    /// <summary>Null if the job is in another country.</summary>
    Ad? ToAd(string site, string name, Job j)
    {
        var where = places.Find(j.Places);
        bool sweden = where.Count > 0 || j.Places.Count == 0 || SwedishPlaces.SaysSweden(j.Places);
        if (!sweden && !(j.Remote && SwedishPlaces.OpenToSweden(j.Places))) return null;
        var cities = where.Count > 2 ? $"{where[0].Municipality} and {where.Count - 1} more places" : string.Join(", ", where.Select(w => w.Municipality));
        return new Ad
        {
            Id = $"{site}:{j.Number}",
            Headline = j.Title.Trim(),
            Employer = string.IsNullOrWhiteSpace(j.Company) ? Company(name) : j.Company.Trim(),
            Municipality = cities.Length > 0 ? cities : j.Remote ? sweden ? "Remote, Sweden" : "Remote, Europe" : null,
            Region = where.Count > 0 ? where[0].Region : null,
            Published = j.Published,
            Link = j.Link,
            WorkingHours = j.PartTime ? "Deltid" : null,
            WorkplaceModel = j.Remote ? "Distansarbete" : j.Hybrid ? "Hybridarbete" : null,
            Text = j.Text,
        };
    }

    /// <summary>The company from its name in the address: "tandem-health" is Tandem Health and "seb" is SEB.</summary>
    static string Company(string name) =>
        name.Length <= 3 ? name.ToUpperInvariant() : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace('-', ' '));

    static IEnumerable<Job> Teamtailor(string xml)
    {
        XNamespace tt = "https://teamtailor.com/locations";
        var channel = XDocument.Parse(xml).Root?.Element("channel") ?? throw new XmlException("no channel");
        foreach (var i in channel.Elements("item"))
        {
            var link = (string?)i.Element("link") ?? "";
            var number = Regex.Match(link, @"/jobs/(\d+)");
            var title = (string?)i.Element("title");
            if (!number.Success || string.IsNullOrWhiteSpace(title)) continue;

            string Part(XElement l, string name) => ((string?)l.Element(tt + name))?.Trim() ?? "";
            var all = i.Descendants(tt + "location").ToList();
            var here = all.Where(l => Part(l, "country") is "" or "Sweden")
                .Select(l => $"{(Part(l, "city") is { Length: > 0 } city ? city : Part(l, "name"))}, {Part(l, "country")}").ToList();
            if (all.Count > 0 && here.Count == 0) continue;

            var remote = (string?)i.Element("remoteStatus");
            yield return new Job(number.Groups[1].Value, title, (string?)i.Element("company_name") ?? (string?)channel.Element("title"), here,
                remote == "fully", remote is "hybrid" or "temporary", Date((string?)i.Element("pubDate")), link,
                HimalayasSource.PlainText((string?)i.Element("description") ?? ""));
        }
    }

    static IEnumerable<Job> Ashby(string json) => Items(json, "jobs", j =>
    {
        var where = new List<string>();
        void Place(JsonElement e)
        {
            var country = Str(Obj(Obj(e, "address"), "postalAddress"), "addressCountry");
            where.Add($"{Str(e, "location")}, {country}");
        }
        Place(j);
        if (j.TryGetProperty("secondaryLocations", out var more) && more.ValueKind == JsonValueKind.Array)
            foreach (var m in more.EnumerateArray()) Place(m);
        var model = Str(j, "workplaceType");
        return new Job(Str(j, "id")!, Str(j, "title")!, null, where, model is "Remote", model is "Hybrid", Date(Str(j, "publishedAt")),
            Str(j, "jobUrl")!, Str(j, "descriptionPlain") ?? "", Str(j, "employmentType") == "PartTime");
    });

    static IEnumerable<Job> Greenhouse(string json) => Items(json, "jobs", j =>
    {
        var place = Str(Obj(j, "location"), "name") ?? "";
        return new Job(j.GetProperty("id").ToString(), Str(j, "title")!, Str(j, "company_name"), [place],
            Regex.IsMatch(place, "remote|home.?based", RegexOptions.IgnoreCase), false, Date(Str(j, "first_published") ?? Str(j, "updated_at")),
            Str(j, "absolute_url")!, HimalayasSource.PlainText(WebUtility.HtmlDecode(Str(j, "content") ?? "")));
    });

    static IEnumerable<Job> Lever(string json) => Items(json, null, j =>
    {
        var c = Obj(j, "categories");
        var where = c is { } k && k.TryGetProperty("allLocations", out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().Select(x => x.ToString()).ToList() : [Str(c, "location") ?? ""];
        var lists = j.TryGetProperty("lists", out var l) && l.ValueKind == JsonValueKind.Array
            ? string.Join("\n", l.EnumerateArray().Select(x => Str(x, "text") + "\n" + HimalayasSource.PlainText(Str(x, "content") ?? ""))) : "";
        var model = Str(j, "workplaceType");
        return new Job(Str(j, "id")!, Str(j, "text")!, null, where, model == "remote", model == "hybrid",
            j.TryGetProperty("createdAt", out var at) && at.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null,
            Str(j, "hostedUrl")!, $"{Str(j, "descriptionPlain")}\n{lists}\n{Str(j, "additionalPlain")}",
            Str(c, "commitment")?.Contains("part", StringComparison.OrdinalIgnoreCase) == true);
    });

    /// <summary>Jobs without an id, title or link are left out.</summary>
    static List<Job> Items(string json, string? list, Func<JsonElement, Job> read)
    {
        using var doc = JsonDocument.Parse(json);
        var items = list is null ? doc.RootElement : doc.RootElement.GetProperty(list);
        return items.EnumerateArray().Select(read).Where(j => j.Number is not null && j.Title is not null && j.Link is not null).ToList();
    }

    static JsonElement? Obj(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    static string? Str(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static DateTime? Date(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.LocalDateTime : null;
}
