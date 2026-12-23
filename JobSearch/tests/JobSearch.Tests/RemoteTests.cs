using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Storage;

namespace JobSearch.Tests;

public class RemoteTests
{
    static readonly Settings Me = new() { RemoteSearches = ["developer"], RemoteMaxPages = 3 };

    [Fact]
    public void Parses_a_real_page()
    {
        var page = HimalayasSource.Parse(Fixture.Read("himalayas-page.json"));

        Assert.Equal(20, page.Jobs.Count);
        Assert.True(page.Total > 20);
        Assert.All(page.Jobs, j =>
        {
            Assert.StartsWith("hm-", j.Ad.Id);
            Assert.Equal(15, j.Ad.Id.Length);
            Assert.Equal("Distansarbete", j.Ad.WorkplaceModel);
            Assert.StartsWith("Remote, ", j.Ad.Municipality);
            Assert.NotNull(j.Ad.Published);
            Assert.DoesNotContain("<p>", j.Ad.Text);
        });
        Assert.Equal(page.Jobs.Count, page.Jobs.Select(j => j.Ad.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(new string[0], new double[0], "Full Time", "Build our app.", null)]
    [InlineData(new[] { "Sweden", "Norway" }, new[] { 1.0 }, "Full Time", "Build our app.", null)]
    [InlineData(new[] { "United States" }, new double[0], "Full Time", "Build our app.", "not open to Sweden")]
    [InlineData(new string[0], new[] { -8.0, -5.0 }, "Full Time", "Build our app.", "working hours outside my time zone")]
    [InlineData(new string[0], new double[0], "Contractor", "Build our app.", "contractor, not employed")]
    [InlineData(new string[0], new double[0], "Full Time", "This is a B2B contract.", "contractor, not employed")]
    [InlineData(new string[0], new double[0], "Full Time", "You must be a US citizen.", "asks for")]
    [InlineData(new string[0], new double[0], "Full Time", "Must have the right to work in the UK.", "asks for")]
    [InlineData(new string[0], new double[0], "Part Time", "Rate AI answers in Swedish.", null)]
    public void Leaves_out_jobs_I_can_t_apply_for(string[] countries, double[] zones, string type, string text, string? why)
    {
        var no = RemoteRules.WhyNot(Me, countries, zones, type, text);
        if (why is null) Assert.Null(no);
        else Assert.StartsWith(why, no);
    }

    [Fact]
    public void Contractors_can_be_turned_on()
    {
        Assert.Null(RemoteRules.WhyNot(new Settings { RemoteContractors = true }, [], [], "Contractor", "B2B"));
    }

    sealed class FakeApi(Func<Uri, string> answer) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add(r.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(r.RequestUri!)) });
        }
    }

    /// <summary>The real page, with every job set to this publish time and made employable.</summary>
    static string PageAt(DateTime published, string idPrefix)
    {
        var doc = JsonNode.Parse(Fixture.Read("himalayas-page.json"))!;
        int i = 0;
        foreach (var j in doc["jobs"]!.AsArray())
        {
            j!["pubDate"] = new DateTimeOffset(published).ToUnixTimeSeconds();
            j["guid"] = $"https://example.com/{idPrefix}/{i++}";
            j["employmentType"] = "Full Time";
            j["locationRestrictions"] = new JsonArray();
            j["timezoneRestrictions"] = new JsonArray();
            j["description"] = "Build things.";
        }
        return doc.ToJsonString();
    }

    [Fact]
    public async Task Stops_paging_at_jobs_older_than_the_last_fetch()
    {
        var since = new DateTime(2026, 12, 1);
        var api = new FakeApi(u => u.Query.Contains("page=1") ? PageAt(since.AddDays(1), "a") : PageAt(since.AddDays(-3), "b"));

        var r = await new HimalayasSource(new HttpClient(api), pause: TimeSpan.Zero).FetchAsync(Me, since);

        Assert.Equal(4, api.Calls.Count); // entry level first and then all, and page 2 was all older, so no page 3
        Assert.Contains("seniority=Entry-level", api.Calls[0].Query);
        Assert.DoesNotContain("seniority", api.Calls[2].Query);
        Assert.Contains("country=Sweden", api.Calls[0].Query);
        Assert.Equal(40, r.Ads.Count);
    }

    [Fact]
    public async Task Counts_what_it_left_out_from_the_real_page()
    {
        var api = new FakeApi(_ => Fixture.Read("himalayas-page.json"));
        var r = await new HimalayasSource(new HttpClient(api), pause: TimeSpan.Zero).FetchAsync(Me, DateTime.MaxValue);

        Assert.Equal(2, api.Calls.Count);
        Assert.True(r.SkippedWhy.GetValueOrDefault("contractor, not employed") >= 12);
        Assert.Equal(20, r.Ads.Count + r.Skipped);
    }

    [Fact]
    public void The_store_keeps_remote_ad_texts()
    {
        using var store = new AdStore("Data Source=:memory:");
        var ad = new Ad { Id = "hm-abc", Headline = "Dev", Link = "https://x", Text = "Build things." };
        store.SaveTexts([ad]);
        store.SaveTexts([ad with { Text = "Build more things." }]);
        Assert.Equal("Build more things.", store.Text("hm-abc"));
        Assert.Null(store.Text("123"));

        Assert.Null(store.LastRemoteFetch);
        store.LastRemoteFetch = new DateTime(2026, 12, 3);
        Assert.Equal(new DateTime(2026, 12, 3), store.LastRemoteFetch);
    }
}
