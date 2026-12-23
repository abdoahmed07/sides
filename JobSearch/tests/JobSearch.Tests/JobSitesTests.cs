using System.Net;
using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Tests;

/// <summary>The company sites and other job boards, with made-up ads. No real site is asked.</summary>
public class JobSitesTests
{
    static readonly DateTime Now = new(2026, 12, 22, 9, 0, 0);

    static readonly SwedishPlaces Places = new(
        new Dictionary<string, string>
        {
            ["Stockholm"] = "Stockholms län", ["Solna"] = "Stockholms län", ["Göteborg"] = "Västra Götalands län", ["Malmö"] = "Skåne län",
            ["Väsby"] = "Skåne län", ["Upplands Väsby"] = "Stockholms län",
        },
        new Dictionary<string, int> { ["Stockholms län"] = 7, ["Västra Götalands län"] = 7 });

    /// <summary>Answers with the page whose key is in the address. Anything else isn't there.</summary>
    sealed class FakeWeb(Dictionary<string, string> pages) : HttpMessageHandler
    {
        public Dictionary<string, string> Pages { get; } = pages;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.ToString();
            var page = Pages.FirstOrDefault(p => url.Contains(p.Key)).Value;
            if (page == "timeout") throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
            return Task.FromResult(page is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page) });
        }
    }

    static string Teamtailor(params string[] items) =>
        $"""<?xml version="1.0"?><rss version="2.0" xmlns:tt="https://teamtailor.com/locations"><channel><title>Acme</title>{string.Concat(items)}</channel></rss>""";

    static string Item(int number, string title, string city, string country = "Sweden", string remote = "none", string text = "Bygg saker.") =>
        $"<item><title>{title}</title><description>&lt;p&gt;{text}&lt;/p&gt;</description><pubDate>Mon, 14 Dec 2026 09:00:00 +0100</pubDate><link>https://jobb.acme.test/jobs/{number}-x</link>"
        + $"<remoteStatus>{remote}</remoteStatus><tt:locations><tt:location><tt:name>Kontoret</tt:name><tt:city>{city}</tt:city><tt:country>{country}</tt:country></tt:location></tt:locations></item>";

    const string Ashby = """
        {"jobs": [{"id": "a1", "title": "Engineer", "location": "Stockholm", "workplaceType": "Hybrid", "publishedAt": "2026-12-01T10:00:00Z",
          "jobUrl": "https://jobs.ashbyhq.com/acme-labs/a1", "descriptionPlain": "Build it.", "address": {"postalAddress": {"addressCountry": "Sweden"}}}]}
        """;
    const string Greenhouse = """
        {"jobs": [{"id": 42, "title": "Engineer", "company_name": "Acme Labs", "location": {"name": "Home based - EMEA"}, "first_published": "2026-12-01T10:00:00Z",
          "absolute_url": "https://example.com/42", "content": "&lt;p&gt;Build it.&lt;/p&gt;"}]}
        """;
    const string Lever = """
        [{"id": "l1", "text": "Engineer", "createdAt": 1796119200000, "hostedUrl": "https://jobs.lever.co/acme-labs/l1", "workplaceType": "onsite",
          "categories": {"location": "Gothenburg", "allLocations": ["Berlin", "Gothenburg"]}, "descriptionPlain": "Build it.", "lists": [{"text": "You", "content": "<li>C#</li>"}]}]
        """;

    [Theory]
    [InlineData("ashby:acme-labs", Ashby, "Stockholm", "Stockholms län", "Hybridarbete")]
    [InlineData("greenhouse:acme-labs", Greenhouse, "Remote, Europe", null, "Distansarbete")]
    [InlineData("lever-eu:acme-labs", Lever, "Göteborg", "Västra Götalands län", null)]
    public async Task Reads_every_job_system(string site, string answer, string place, string? region, string? model)
    {
        var http = new HttpClient(new FakeWeb(new() { ["acme-labs"] = answer }));
        var ad = Assert.Single((await new CompanySites(http, Places).FetchAsync([site])).Ads);

        Assert.StartsWith(site + ":", ad.Id);
        Assert.Equal(("Engineer", "Acme Labs", place, region, model), (ad.Headline, ad.Employer, ad.Municipality, ad.Region, ad.WorkplaceModel));
        Assert.Contains("Build it.", ad.Text);
        Assert.Equal(2026, ad.Published!.Value.Year);
        Assert.Equal(ad.Id, (await new CompanySites(http, Places).GetAdAsync(ad.Id))!.Id);
    }

    [Fact]
    public async Task Keeps_jobs_in_Sweden_and_remote_ones_and_leaves_a_site_that_is_down_for_next_time()
    {
        var feed = Teamtailor(Item(1000001, "Utvecklare", "Göteborg"), Item(1000002, "Utvikler", "Oslo", "Norway"), Item(1000003, "Developer", "", remote: "fully"));
        var http = new HttpClient(new FakeWeb(new() { ["jobb.acme.test/jobs.rss"] = feed, ["slow.test"] = "timeout" }));

        var r = await new CompanySites(http, Places).FetchAsync(["teamtailor:jobb.acme.test", "teamtailor:slow.test", "teamtailor:gone.test", "what:is this"]);

        Assert.Equal(["teamtailor:jobb.acme.test"], r.Read);
        Assert.Equal([("teamtailor:jobb.acme.test:1000001", "Göteborg"), ("teamtailor:jobb.acme.test:1000003", "Remote, Sweden")],
            r.Ads.OrderBy(a => a.Id).Select(a => (a.Id, a.Municipality!)));
        Assert.All(r.Ads, a => Assert.Equal(("Acme", "Bygg saker."), (a.Employer, a.Text)));
    }

    [Theory]
    [InlineData("Gothenburg, Sweden", "Göteborg")]
    [InlineData("Kista", "Stockholm")]
    [InlineData("Solna, Stockholm County, Sweden", "Solna")]
    [InlineData("Stockholms län", "Stockholm")]
    [InlineData("Upplands Vasby", "Upplands Väsby")]
    [InlineData("Malmö; Göteborg", "Göteborg")] // the one with more points first
    [InlineData("Oslo, Norway", null)]
    public void Finds_the_municipality_however_it_is_written(string place, string? municipality) =>
        Assert.Equal(municipality, Places.Find([place]).Select(p => p.Municipality).FirstOrDefault());

    [Theory]
    [InlineData("Junior utvecklare", true)]
    [InlineData("Embedded Software Engineer", true)]
    [InlineData("AI & Automation Intern - Sales", true)]
    [InlineData("Affärsutvecklare", false)]
    [InlineData("Business Developer", false)]
    [InlineData("Junior jurist inom AI", false)]
    [InlineData("Sjuksköterska", false)]
    public void Tells_tech_jobs_by_their_title(string title, bool tech) => Assert.Equal(tech, TechJobs.Is(title));

    [Fact]
    public void Reads_ads_from_other_Swedish_boards()
    {
        var (total, ads) = JobLinksSource.Parse("""
            {"total": {"value": 2}, "hits": [{"id": "abc", "headline": "Utvecklare ", "brief": "Vi söker", "employer": {"name": "Acme"}, "publication_date": "2026-12-20T00:00:00",
              "source_links": [{"label": "thehub.io", "url": "https://thehub.io/jobs/abc"}],
              "workplace_addresses": [{"municipality": "Malmö", "region": "Skåne län"}, {"municipality": "Solna", "region": "Stockholms län"}]},
              {"id": "def", "headline": "Tester", "source_links": [{"url": "https://x.test"}], "workplace_addresses": [{"municipality": "", "region": ""}]}]}
            """, new Dictionary<string, int> { ["Stockholms län"] = 7 });

        Assert.Equal((2, 2), (total, ads.Count));
        Assert.Null(ads[1].Region); // an empty place is no place
        var ad = ads[0];
        Assert.Equal(("jl-abc", "Utvecklare", "Solna", "Vi söker"), (ad.Id, ad.Headline, ad.Municipality, ad.Text));
        Assert.Equal("thehub.io", JobSite.Name(ad.Id, ad.Link));
        Assert.Throws<AdSourceException>(() => JobLinksSource.Parse("{}", new Dictionary<string, int>()));
    }

    [Fact]
    public void Reads_remote_jobs_from_Jobicy_that_I_can_apply_for()
    {
        const string json = """
            {"jobs": [
              {"id": 7, "url": "https://jobicy.com/jobs/7", "jobTitle": "Junior Developer", "companyName": "Acme", "jobTypeSlugs": ["full-time"], "jobGeo": "Europe,  Sweden", "jobLevel": "Junior", "jobDescription": "<p>Build it.</p>", "pubDate": "2026-12-20T10:00:00+00:00"},
              {"id": 8, "url": "https://jobicy.com/jobs/8", "jobTitle": "Developer", "companyName": "Acme", "jobTypeSlugs": ["freelance"], "jobGeo": "Europe", "jobDescription": "x"}]}
            """;
        var ad = Assert.Single(JobicySource.Parse(json, new Settings()));

        Assert.Equal(("jobicy-7", "Remote, Europe, Sweden", "Distansarbete", false), (ad.Id, ad.Municipality, ad.WorkplaceModel, ad.ExperienceRequired!.Value));
    }

    static SavedAd Saved(string id, string title, string employer, string? place, string link = "https://x.test") =>
        new(id, title, employer, place, null, null, link, null, null, 12, "", Now);

    [Theory]
    [InlineData("Utvecklare", "Acme AB", "Göteborg", "https://x.test", true)]
    [InlineData("utvecklare!", "Acme Sverige", null, "https://x.test", true)]
    [InlineData("Utvecklare", "Acme", "Malmö", "https://x.test", false)]
    [InlineData("Utvecklare", "Another", "Göteborg", "https://x.test", false)]
    [InlineData("Developer", "Acme", "Malmö", "https://jobb.acme.test/jobs/1000001-dev", true)] // the job's own number
    public void Knows_a_job_that_is_here_already(string title, string employer, string? place, string link, bool same)
    {
        var saved = Saved("123", "Utvecklare", "Acme", "Göteborg", "https://jobb.acme.test/jobs/1000001-utvecklare");
        var ad = new Ad { Id = "linkedin-1", Headline = title, Employer = employer, Municipality = place, Link = link };
        Assert.Equal(same, new SameJob([saved], Now).Has(ad));
    }

    [Fact]
    public void A_job_posted_for_two_cities_on_Platsbanken_stays_as_two()
    {
        var saved = Saved("123", "Utvecklare", "Acme", "Göteborg", "https://jobb.acme.test/jobs/1000001");
        var other = new Ad { Id = "124", Headline = "Utvecklare", Employer = "Acme", Municipality = "Malmö", Link = "https://jobb.acme.test/jobs/1000001" };
        Assert.False(new SameJob([saved], Now).Has(other));
    }

    const string Empty = """{"total": {"value": 0}, "hits": []}""";
    static readonly Settings Mine = new()
    {
        MinPoints = 5, RemoteAbroad = false, CompanySites = ["teamtailor:jobb.acme.test"],
        Places = new() { ["Västra Götalands län"] = 7 }, Skills = new() { ["C#"] = 2 }, MaxSkillPoints = 8,
    };

    [Fact]
    public async Task A_site_that_is_down_does_not_stop_the_others()
    {
        using var store = new AdStore("Data Source=:memory:");
        var feed = Teamtailor(Item(1000001, "Utvecklare", "Göteborg"), Item(1000002, "Sjuksköterska", "Göteborg"));
        var http = new HttpClient(new FakeWeb(new() { ["jobb.acme.test"] = feed, ["joblinks"] = Empty })); // Platsbanken isn't there

        var r = await JobFinder.FindAsync(Mine, store, http, Now);

        Assert.True(r.Ok);
        Assert.Contains("Arbetsförmedlingen", r.Problem);
        Assert.Equal(1, r.NewAds); // the nurse isn't a tech job
        Assert.Equal("teamtailor:jobb.acme.test:1000001", Assert.Single(store.Open(Now, -99)).Id);
        Assert.Null(store.LastFetch); // so the next run asks Platsbanken for everything it missed
    }

    [Fact]
    public async Task Nothing_answering_is_a_problem()
    {
        using var store = new AdStore("Data Source=:memory:");
        var r = await JobFinder.FindAsync(Mine, store, new HttpClient(new FakeWeb([])), Now);
        Assert.False(r.Ok);
        Assert.Contains("internet", r.Problem);
    }

    [Fact]
    public async Task A_job_gone_from_the_company_s_site_is_closed_and_opens_if_it_comes_back()
    {
        using var store = new AdStore("Data Source=:memory:");
        var web = new FakeWeb(new() { ["jobsearch.api"] = Empty, ["joblinks"] = Empty });
        async Task<int> Open(string? feed)
        {
            if (feed is null) web.Pages.Remove("jobb.acme.test"); else web.Pages["jobb.acme.test"] = feed;
            await JobFinder.FindAsync(Mine, store, new HttpClient(web), Now);
            return store.Open(Now, -99).Count;
        }

        Assert.Equal(1, await Open(Teamtailor(Item(1000001, "Utvecklare", "Göteborg"))));
        Assert.Equal(1, await Open(null)); // the site is down, so nothing is known
        Assert.Equal(0, await Open(Teamtailor()));
        Assert.Equal(1, await Open(Teamtailor(Item(1000001, "Utvecklare", "Göteborg"))));
    }

    [Fact]
    public async Task Reads_a_page_that_takes_open_applications_like_an_ad()
    {
        var web = new FakeWeb(new()
        {
            ["firma.test/jobb"] = "<style>a{}</style><script>var x = 'spam';</script><h1>Jobba h&ouml;s oss</h1><p>Skriv till Anna Berg.</p><a href=\"mailto:anna.berg&#64;firma.test?subject=Hej\">Mejla</a>",
            ["trasig.test"] = "timeout",
        });
        Task<Ad?> Read(string page) => CompanyPage.ReadAsync(new HttpClient(web),
            new SavedAd("open-firma.test", "Spontanansökan", "Firma", "Solna", "Stockholms län", null, page, null, null, 0, "", Now), TimeSpan.Zero);

        var ad = (await Read("https://firma.test/jobb"))!;
        Assert.Equal(("open-firma.test", "Firma", "Jobba hös oss\nSkriv till Anna Berg.\nMejla"), (ad.Id, ad.Employer, ad.Text.Replace(" \n", "\n").Replace("\n ", "\n")));
        Assert.Equal(new JobSearch.Core.People.Person("anna.berg@firma.test", "Anna"), JobSearch.Core.People.AdPeople.Find(ad).Single());
        Assert.Null(await Read("https://firma.test/borta"));
        Assert.Contains("Firma's website", (await Assert.ThrowsAsync<AdSourceException>(() => Read("https://trasig.test/"))).Message);
        Assert.Equal("Company site", JobSite.Name(ad.Id, ad.Link));
    }

    [Fact]
    public void Ads_without_a_deadline_leave_the_list_after_45_days()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([new ScoredAd(new Ad { Id = "linkedin-1", Headline = "Dev", Link = "https://x.test" }, 12, [])], Now);
        Assert.Single(store.Open(Now.AddDays(45), 12));
        Assert.Empty(store.Open(Now.AddDays(46), 12));
    }

    [Fact]
    public void A_tech_title_without_its_ad_gets_points_for_that()
    {
        var scorer = new Scorer(new Settings { ShortAd = 5, MaxSkillPoints = 8, Skills = new() { ["C#"] = 2 } });
        Assert.Equal(5, scorer.Score(new Ad { Id = "linkedin-1", Headline = "Utvecklare", Link = "" }).Points);
        Assert.Equal(0, scorer.Score(new Ad { Id = "linkedin-2", Headline = "Ekonom", Link = "" }).Points);
        Assert.Equal(2, scorer.Score(new Ad { Id = "1", Headline = "Utvecklare", Link = "", Text = "C# " + new string('x', 700) }).Points);
    }
}
