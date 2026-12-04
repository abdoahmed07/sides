using JobSearch.Core.Fetching;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Core;

/// <summary>What one fetch did.</summary>
public sealed record FindResult(bool Ok, int NewAds, int NewFits, int Skipped, string? Problem,
    int NewRemote = 0, int RemoteNotForMe = 0, string? RemoteProblem = null);

/// <summary>
/// Fetches new ads, scores them and saves the ones I haven't seen.
/// Used by the command, the website and the morning run.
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
    /// </summary>
    public static async Task<FindResult> FindAsync(Settings settings, AdStore store, HttpClient http, DateTime now,
        bool everything = false, CancellationToken ct = default)
    {
        var since = everything || store.LastFetch is null ? now.AddYears(-1) : store.LastFetch.Value.AddHours(-1);
        try
        {
            var fetched = await new JobTechSource(http).FetchAsync(settings.OccupationFields, since, now.AddMinutes(5), ct);
            var scored = fetched.Ads.Select(new Scorer(settings).Score).ToList();
            if (everything) store.UpdatePoints(scored);
            var added = store.AddNew(scored, now);
            store.LastFetch = now;
            var remote = settings.RemoteAbroad ? await FindRemoteAsync(settings, store, http, now, everything, ct) : (0, 0, 0, null);
            return new FindResult(true, added.Count + remote.Added, added.Count(a => a.Points >= settings.MinPoints) + remote.Fits,
                fetched.Skipped, null, remote.Added, remote.NotForMe, remote.Problem);
        }
        catch (AdSourceException e)
        {
            return new FindResult(false, 0, 0, 0, e.Message);
        }
    }

    /// <summary>
    /// Remote jobs from abroad that I can apply for. If Himalayas is down the
    /// Swedish ads still count, so a problem here is only reported.
    /// </summary>
    static async Task<(int Added, int Fits, int NotForMe, string? Problem)> FindRemoteAsync(
        Settings settings, AdStore store, HttpClient http, DateTime now, bool everything, CancellationToken ct)
    {
        var since = everything || store.LastRemoteFetch is null ? now.AddDays(-60) : store.LastRemoteFetch.Value.AddHours(-1);
        try
        {
            var r = await new HimalayasSource(http).FetchAsync(settings, since, ct);
            var open = r.Ads.Where(a => a.Deadline is null || a.Deadline >= now.Date).ToList();
            var scored = open.Select(new Scorer(settings).Score).ToList();
            if (everything) store.UpdatePoints(scored);
            var added = store.AddNew(scored, now);
            store.SaveTexts(added.Where(a => a.Points >= settings.MinPoints).Select(a => a.Ad));
            if (!r.Partial) store.LastRemoteFetch = now;
            return (added.Count, added.Count(a => a.Points >= settings.MinPoints), r.Skipped,
                r.Partial ? "Himalayas stopped answering partway. The rest of the remote jobs come next time." : null);
        }
        catch (AdSourceException e)
        {
            return (0, 0, 0, e.Message);
        }
    }
}
