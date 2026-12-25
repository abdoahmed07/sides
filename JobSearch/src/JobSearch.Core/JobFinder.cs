using JobSearch.Core.Fetching;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Core;

/// <summary>What one place to look gave. Problem says why when it didn't work, or only partly.</summary>
public sealed record SourceResult(string Name, int New, int Fits, string? Problem = null);

/// <summary>
/// What one fetch did, in all and for each place it looked. Ok is false only when nothing answered.
/// Skipped counts Platsbanken ads that looked different than usual.
/// </summary>
public sealed record FindResult(bool Ok, int NewAds, int NewFits, int Skipped, string? Problem, List<SourceResult> Sources);

/// <summary>
/// Fetches new ads, scores them and saves the ones I haven't seen.
/// Used by the command, the website and the runs during the day.
/// </summary>
public static class JobFinder
{
    public static HttpClient MakeHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("JobSearch/0.3 (personal job search tool)");
        return http;
    }

    /// <summary>
    /// Everything published since the last fetch that worked, with an hour
    /// of overlap. The first time, or with <paramref name="everything"/>,
    /// it goes back a year and gives every ad new points.
    /// A site that's down doesn't stop the others.
    /// </summary>
    public static async Task<FindResult> FindAsync(Settings settings, AdStore store, HttpClient http, DateTime now,
        bool everything = false, CancellationToken ct = default)
    {
        // Platsbanken goes first: the others use its places, and the company sites come from its links.
        var (platsbanken, skipped) = await FindPlatsbankenAsync(settings, store, http, now, everything, ct);
        var places = Places(settings, store);
        var sites = store.CareerSites().Union(settings.CompanySites).Union(CompanySites.Known()).ToList();
        var remoteSince = everything || store.LastRemoteFetch is null ? now.AddDays(-60) : store.LastRemoteFetch.Value.AddHours(-1);

        // The rest don't need each other, so ask them all at once and save the answers one by one.
        var company = AskAsync("Company sites", async () =>
        {
            var r = await new CompanySites(http, places).FetchAsync(sites, ct);
            if (r.Read.Count == 0 && sites.Count > 0) throw new AdSourceException("None of the company sites answered.");
            return new Found(r.Ads) { Lists = r.Read.Select(s => s + ":").ToList() };
        });
        var links = AskAsync("Other Swedish sites", async () =>
            new Found(await new JobLinksSource(http).FetchAsync(settings.OccupationFields, settings.Places, ct)) { Lists = ["jl-"], KeepText = true });
        var himalayas = AskAsync("Himalayas (remote)", async () =>
        {
            var r = await new HimalayasSource(http).FetchAsync(settings, remoteSince, ct);
            return new Found(r.Ads) { KeepText = true, Problem = r.Partial ? "Himalayas stopped answering partway. The rest of the remote jobs come next time." : null };
        }, settings.RemoteAbroad);
        var jobicy = AskAsync("Jobicy (remote)", async () =>
            new Found(await new JobicySource(http).FetchAsync(settings, ct)) { KeepText = true }, settings.RemoteAbroad);

        var results = new List<SourceResult> { platsbanken };
        foreach (var (name, found) in await Task.WhenAll(company, links, himalayas, jobicy))
        {
            if (found is null) continue;
            var added = Save(settings, store, found.Ads, now, everything);
            var fits = added.Where(a => a.Points >= settings.MinPoints).ToList();
            foreach (var list in found.Lists) store.SetOpen(list, found.Ads.Select(a => a.Id).ToHashSet(), now);
            if (found.KeepText) store.SaveTexts(fits.Select(a => a.Ad));
            results.Add(new SourceResult(name, added.Count, fits.Count, found.Problem));
        }

        if (himalayas.Result.Found is { Problem: null }) store.LastRemoteFetch = now;

        var problems = results.Select(r => r.Problem).OfType<string>().ToList();
        bool ok = problems.Count < results.Count;
        var problem = !ok ? "Couldn't reach any of the job sites. Check the internet connection." : problems.Count > 0 ? string.Join(" ", problems) : null;
        return new FindResult(ok, results.Sum(r => r.New), results.Sum(r => r.Fits), skipped, problem, results);
    }

    /// <summary>
    /// Reads one ad again from where it came, or null if it's been taken down. For Platsbanken, the companies' own sites
    /// and the pages that take open applications.
    /// </summary>
    public static Task<Ad?> ReadAsync(HttpClient http, SwedishPlaces places, SavedAd job, CancellationToken ct = default) =>
        JobSite.IsOpenApplication(job.Id) ? CompanyPage.ReadAsync(http, job, ct: ct)
        : JobSite.IsCompany(job.Id) ? new CompanySites(http, places).GetAdAsync(job.Id, ct)
        : new JobTechSource(http).GetAdAsync(job.Id, ct);

    public static SwedishPlaces Places(Settings settings, AdStore store) => new(store.Regions(), settings.Places);

    /// <summary>What a site answered.</summary>
    sealed record Found(List<Ad> Ads)
    {
        /// <summary>The start of the ids of every site here that lists all its open jobs, so ads missing from it are closed.</summary>
        public List<string> Lists { get; init; } = [];

        /// <summary>It can't give one ad again later, so the text of the ones that fit is kept.</summary>
        public bool KeepText { get; init; }
        public string? Problem { get; init; }
    }

    static async Task<(string Name, Found? Found)> AskAsync(string name, Func<Task<Found>> ask, bool on = true)
    {
        if (!on) return (name, null);
        try { return (name, await ask()); }
        catch (AdSourceException e) { return (name, new Found([]) { Problem = e.Message }); }
    }

    static async Task<(SourceResult Result, int Skipped)> FindPlatsbankenAsync(
        Settings settings, AdStore store, HttpClient http, DateTime now, bool everything, CancellationToken ct)
    {
        var since = everything || store.LastFetch is null ? now.AddYears(-1) : store.LastFetch.Value.AddHours(-1);
        try
        {
            var source = new JobTechSource(http);
            var fetched = await source.FetchAsync(settings.OccupationFields, since, now.AddMinutes(5), ct);
            var mixed = await source.FetchAsync(settings.MixedFields, since, now.AddMinutes(5), ct);
            var scorer = new Scorer(settings);
            var scored = fetched.Ads.Select(scorer.Score).Concat(mixed.Ads.Select(scorer.Score).Where(s => IsTech(settings, s))).DistinctBy(s => s.Ad.Id).ToList();
            if (everything) store.UpdatePoints(scored);
            var added = store.AddNew(NotHere(store, scored, now), now);
            store.LastFetch = now;
            return (new SourceResult("Platsbanken", added.Count, added.Count(a => a.Points >= settings.MinPoints)), fetched.Skipped + mixed.Skipped);
        }
        catch (AdSourceException e)
        {
            return (new SourceResult("Platsbanken", 0, 0, e.Message), 0);
        }
    }

    /// <summary>
    /// Scores ads from any other site and saves the tech jobs that aren't here already. The ones that don't fit are
    /// saved too, so the same job doesn't look new when another site shows it with only a title.
    /// </summary>
    public static List<ScoredAd> Save(Settings settings, AdStore store, IEnumerable<Ad> ads, DateTime now, bool newPoints = false)
    {
        var scored = ads.Where(a => (a.Deadline is null || a.Deadline >= now.Date) && (a.Published is null || a.Published >= now.AddMonths(-6)))
            .Select(new Scorer(settings).Score).ToList();
        if (newPoints) store.UpdatePoints(scored);
        return store.AddNew(NotHere(store, scored.Where(s => IsTech(settings, s)), now), now);
    }

    /// <summary>For places with every kind of job. A title that doesn't say tech needs an ad that asks for my skills.</summary>
    static bool IsTech(Settings settings, ScoredAd s) => TechJobs.Is(s.Ad.Headline) || s.Skills >= settings.MaxSkillPoints / 2;

    /// <summary>Leaves out new ads for jobs that are here already from another site.</summary>
    static List<ScoredAd> NotHere(AdStore store, IEnumerable<ScoredAd> scored, DateTime now)
    {
        var saved = store.Recent(now);
        var ids = saved.Select(a => a.Id).ToHashSet();
        var same = new SameJob(saved, now);
        var keep = new List<ScoredAd>();
        foreach (var s in scored.Where(s => !ids.Contains(s.Ad.Id) && !same.Has(s.Ad)))
        {
            same.Add(s.Ad);
            keep.Add(s);
        }
        return keep;
    }
}
