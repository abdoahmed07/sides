using System.Net;
using System.Text.RegularExpressions;
using JobSearch.Core.Storage;

namespace JobSearch.Core.Fetching;

/// <summary>Reads the page where a company says to email an open application, and gives it back like an ad.</summary>
public static class CompanyPage
{
    static readonly Regex Address = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);

    /// <summary>The page as it is right now, or null if it's gone.</summary>
    public static async Task<Ad?> ReadAsync(HttpClient http, SavedAd job, TimeSpan? retryDelay = null, CancellationToken ct = default)
    {
        string html;
        try { html = await SitePage.GetAsync(http, job.Link, $"{job.Employer}'s website", retryDelay, ct: ct); }
        catch (AdSourceException e) when (e.Message.Contains("answered 404") || e.Message.Contains("answered 410")) { return null; }

        return new Ad
        {
            Id = job.Id, Headline = job.Headline, Employer = job.Employer, Municipality = job.Municipality, Region = job.Region, Link = job.Link,
            Text = HimalayasSource.PlainText(Regex.Replace(html, @"<(script|style)\b.*?</\1>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline)),
            // From the whole page, since an address is often only in the link behind a button.
            Contacts = Address.Matches(WebUtility.HtmlDecode(html)).Select(m => m.Value).Distinct().Select(a => new AdContact(null, a, null)).ToList(),
        };
    }
}
