namespace JobSearch.Core.Fetching;

/// <summary>What one fetch brought back.</summary>
public sealed record FetchResult(List<Ad> Ads, int Skipped);

/// <summary>
/// Fetches ads from Arbetsförmedlingen's JobSearch API (open data, no key).
/// The API returns at most 100 ads per page and stops paging at offset 2000,
/// so a bigger search is split into shorter time windows until each fits.
/// </summary>
public sealed class JobTechSource(HttpClient http, TimeSpan? retryDelay = null)
{
    public const string BaseUrl = "https://jobsearch.api.jobtechdev.se/search";
    const int PageSize = 100;
    const int MaxOffset = 2000;

    /// <summary>Fetches ads in the given fields published after <paramref name="since"/>.</summary>
    public async Task<FetchResult> FetchAsync(IEnumerable<string> fields, DateTime since, DateTime until, CancellationToken ct = default)
    {
        var ads = new Dictionary<string, Ad>();
        int skipped = 0;
        foreach (var field in fields)
        {
            var (got, skip) = await FetchWindowAsync(field, since, until, ct);
            skipped += skip;
            foreach (var ad in got) ads[ad.Id] = ad;
        }
        return new FetchResult(ads.Values.ToList(), skipped);
    }

    /// <summary>One ad by its id, with its full text, or null if it's gone.</summary>
    public async Task<Ad?> GetAdAsync(string id, CancellationToken ct = default)
    {
        var url = $"https://jobsearch.api.jobtechdev.se/ad/{Uri.EscapeDataString(id)}";
        string json;
        try { json = await SitePage.GetAsync(http, url, "Arbetsförmedlingen", retryDelay, ct: ct); }
        catch (AdSourceException e) when (e.Message.Contains("404")) { return null; }
        var page = AdParser.Parse($$"""{"total": 1, "hits": [{{json}}]}""");
        return page.Ads.SingleOrDefault();
    }

    async Task<(List<Ad>, int)> FetchWindowAsync(string field, DateTime from, DateTime to, CancellationToken ct)
    {
        var first = await GetPageAsync(field, from, to, 0, ct);

        // Too many to page through: split the window in two and fetch each half.
        if (first.Total > MaxOffset + PageSize && to - from > TimeSpan.FromHours(1))
        {
            var mid = from + (to - from) / 2;
            var (a, sa) = await FetchWindowAsync(field, from, mid, ct);
            var (b, sb) = await FetchWindowAsync(field, mid, to, ct);
            return ([.. a, .. b], sa + sb);
        }

        var ads = new List<Ad>(first.Ads);
        int skipped = first.Skipped;
        for (int offset = PageSize; offset < first.Total && offset <= MaxOffset; offset += PageSize)
        {
            var page = await GetPageAsync(field, from, to, offset, ct);
            ads.AddRange(page.Ads);
            skipped += page.Skipped;
            if (page.Ads.Count + page.Skipped == 0) break;
        }
        return (ads, skipped);
    }

    async Task<AdPage> GetPageAsync(string field, DateTime from, DateTime to, int offset, CancellationToken ct)
    {
        var url = $"{BaseUrl}?occupation-field={Uri.EscapeDataString(field)}"
            + $"&published-after={from:yyyy-MM-ddTHH:mm:ss}&published-before={to:yyyy-MM-ddTHH:mm:ss}"
            + $"&offset={offset}&limit={PageSize}";
        return AdParser.Parse(await SitePage.GetAsync(http, url, "Arbetsförmedlingen", retryDelay, ct: ct));
    }
}
