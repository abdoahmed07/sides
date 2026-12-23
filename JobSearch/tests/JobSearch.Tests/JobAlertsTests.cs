using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;

namespace JobSearch.Tests;

/// <summary>Job alert emails, with the layouts LinkedIn and Indeed use and made-up jobs.</summary>
public class JobAlertsTests
{
    static readonly SwedishPlaces Places = new(
        new Dictionary<string, string> { ["Stockholm"] = "Stockholms län", ["Göteborg"] = "Västra Götalands län" }, new Dictionary<string, int>());

    static Task<string> NoAi(string _) => throw new LetterException("The local AI (Ollama) isn't running.");

    static MailHeader From(string address, string subject = "Nya jobb", bool bulk = false) =>
        new("INBOX", 1, "<1>", null, address, null, subject, DateTime.Now, bulk);

    [Theory]
    [InlineData("jobs-listings@linkedin.com", "Application Developer and 5 more", false, "LinkedIn")]
    [InlineData("jobs-listings_at_linkedin_com_a1b2c3_d4e5f6@icloud.com", "Nya jobb", false, "LinkedIn")] // Hide My Email
    [InlineData("jobalerts-noreply_at_linkedin_com_a1b2c3@privaterelay.appleid.com", "Nya jobb", false, "LinkedIn")]
    [InlineData("jobs-noreply@linkedin.com", "Your application was sent", false, null)]
    [InlineData("messages-noreply@linkedin.com", "New message", true, null)]
    [InlineData("jobs-listings@linkedin.com.evil.test", "Nya jobb", false, null)]
    [InlineData("donotreply@match.indeed.com", "Developer @ Acme", true, "Indeed")]
    [InlineData("alert@indeed.com", "30 new jobs", false, "Indeed")]
    [InlineData("indeedapply@indeed.com", "Indeed Application: Developer", false, null)]
    [InlineData("noreply@mail.jobbsafari.se", "Nya jobb", true, "Jobbsafari")]
    [InlineData("noreply@jobbsafari.se", "Tack för din ansökan", true, null)]
    [InlineData("anna@acme.test", "Nya jobb", true, null)]
    public void Knows_job_alerts_by_their_sender(string from, string subject, bool bulk, string? site) =>
        Assert.Equal(site, JobAlerts.Site(From(from, subject, bulk)));

    [Fact]
    public async Task Reads_LinkedIn_s_layout()
    {
        const string text = """
            Jobs for you: https://www.linkedin.com/comm/jobs/?midToken=x

            Junior Developer
            Acme AB
            Göteborg
            Actively recruiting
            Se jobb: https://www.linkedin.com/comm/jobs/view/4400000001/?trackingId=abc&midToken=secret

            ---------------------------------------------------------

            Backend Engineer
            Other Labs
            Sverige (Distans)
            Se jobb: https://www.linkedin.com/comm/jobs/view/4400000002/?trackingId=abc

            ---------------------------------------------------------

            Utvikler
            Norsk AS
            Oslo, Norge
            Se jobb: https://www.linkedin.com/comm/jobs/view/4400000003/?trackingId=abc

            See all jobs: https://www.linkedin.com/comm/jobs/search
            """;
        var jobs = await JobAlerts.ReadAsync("LinkedIn", "Nya jobb", text, Places, NoAi);

        Assert.Equal(["linkedin-4400000001", "linkedin-4400000002"], jobs!.Select(j => j.Id)); // Oslo is left out
        var first = jobs![0];
        Assert.Equal(("Junior Developer", "Acme AB", "Göteborg", "Västra Götalands län"), (first.Headline, first.Employer, first.Municipality, first.Region));
        Assert.Equal("https://www.linkedin.com/jobs/view/4400000001/", first.Link); // no tracking in it
        Assert.Equal("Distansarbete", jobs[1].WorkplaceModel);
    }

    [Theory]
    [InlineData("Your job alert for software engineer in Stockholm\n30+ new jobs match your preferences.\n")]
    [InlineData("Your job alert for software engineer in Stockholm\n30+ new jobs match your preferences.\nSee all jobs: https://www.linkedin.com/comm/jobs/search\n\n")]
    [InlineData("Din jobbavisering för utvecklare\nStockholm\n2 nya jobb matchar\n\n")]
    public void The_heading_of_a_LinkedIn_alert_is_not_a_job(string heading)
    {
        const string link = "https://www.linkedin.com/comm/jobs/view/4400000001/?x";
        var jobs = JobAlerts.LinkedIn($"{heading}Junior Developer\nAcme AB\nStockholm\n\n12 connections\nView job: {link}\n\n");
        Assert.Equal([new("Junior Developer", "Acme AB", "Stockholm", "https://www.linkedin.com/jobs/view/4400000001/")], jobs);
    }

    [Fact]
    public async Task Reads_Indeed_s_layout_and_gives_the_same_job_the_same_id()
    {
        static string Text(string link) => $"Hi,\n\nJunior Developer\nAcme AB\nStockholm\n\nView job: https://cts.indeed.com/v3/{link}\n";
        var a = Assert.Single((await JobAlerts.ReadAsync("Indeed", "Junior Developer @ Acme AB", Text("first"), Places, NoAi))!);
        var b = Assert.Single((await JobAlerts.ReadAsync("Indeed", "Junior Developer @ Acme AB", Text("second"), Places, NoAi))!);

        Assert.Equal(("Junior Developer", "Acme AB", "Stockholm", "https://cts.indeed.com/v3/first"), (a.Headline, a.Employer, a.Municipality, a.Link));
        Assert.Equal(a.Id, b.Id);
        Assert.StartsWith("indeed-", a.Id);
    }

    [Fact]
    public async Task The_AI_reads_other_layouts_and_only_what_the_email_says_counts()
    {
        const string text = "Junior Developer hos Acme AB, Stockholm https://jobb.test/1\nSee more https://jobb.test/all";
        const string answer = """
            {"jobs": [{"title": "Junior Developer", "company": "Acme AB", "place": "Stockholm", "link": 1},
                      {"title": "Made Up Developer", "company": "Acme AB", "place": "Stockholm", "link": 1},
                      {"title": "Junior Developer", "company": "Made Up", "place": null, "link": 9}]}
            """;
        string? asked = null;
        var ad = Assert.Single((await JobAlerts.ReadAsync("Jobbsafari", "Nya jobb", text, Places, p => { asked = p; return Task.FromResult(answer); }))!);

        Assert.Equal(("Junior Developer", "Acme AB", "https://jobb.test/1"), (ad.Headline, ad.Employer, ad.Link));
        Assert.Contains("Stockholm [1]", asked); // links go as numbers
        Assert.DoesNotContain("https://", asked);
        Assert.Empty((await JobAlerts.ReadAsync("Jobbsafari", "Nya jobb", text, Places, _ => Task.FromResult("not json")))!);
        Assert.Null(await JobAlerts.ReadAsync("Jobbsafari", "Nya jobb", text, Places, NoAi)); // try again later
    }

    [Fact]
    public void An_HTML_email_keeps_its_links()
    {
        var text = MailText.WithLinks(null, "<style>x</style><p>Hej</p><a class='b' href=\"https://jobb.test/1?a=1&amp;b=2\"><b>Junior</b> Developer</a>");
        Assert.Contains("Junior Developer https://jobb.test/1?a=1&b=2", text);
        Assert.DoesNotContain("<", text);
    }
}
