using System.Net;

namespace JobSearch.Core.Fetching;

/// <summary>
/// Reads one page from a job site and tries again when the site has a bad moment.
/// Every way it can fail comes out as AdSourceException, so one site that's down never stops the others.
/// </summary>
static class SitePage
{
    static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    /// <param name="who">The site's name, for the message when it doesn't work.</param>
    public static async Task<string> GetAsync(HttpClient http, string url, string who,
        TimeSpan? retryDelay = null, int tries = 3, CancellationToken ct = default)
    {
        if (!Uri.IsWellFormedUriString(url, UriKind.Absolute)) throw new AdSourceException($"{who} isn't an address I can open.");
        var delay = retryDelay ?? TimeSpan.FromSeconds(2);
        for (int attempt = 1; ; attempt++)
        {
            string problem;
            var wait = delay * attempt;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/json, */*;q=0.8");
                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode) return await res.Content.ReadAsStringAsync(ct);

                problem = $"it answered {(int)res.StatusCode} {res.ReasonPhrase}";
                bool tooMany = res.StatusCode == HttpStatusCode.TooManyRequests;
                if (!tooMany && (int)res.StatusCode < 500) throw new AdSourceException($"{who} turned the search down: {problem}.");
                // Too many requests: wait as long as it asks, at most a minute.
                if (tooMany && delay > TimeSpan.Zero)
                {
                    wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(20);
                    if (wait > LongestWait) wait = LongestWait;
                }
            }
            catch (HttpRequestException e) { problem = e.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { problem = "it took too long to answer"; }

            if (attempt >= tries)
                throw new AdSourceException($"Couldn't reach {who} after {tries} {(tries == 1 ? "try" : "tries")}: {problem}.");
            await Task.Delay(wait, ct);
        }
    }
}
