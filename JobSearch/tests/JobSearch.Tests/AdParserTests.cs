using JobSearch.Core.Fetching;

namespace JobSearch.Tests;

public class AdParserTests
{
    [Fact]
    public void Reads_the_fields_the_tool_needs()
    {
        var page = AdParser.Parse(Fixture.Read("page.json"));
        var ad = page.Ads.Single(a => a.Id == "100");

        Assert.Equal(4, page.Total);
        Assert.Equal("Junior utvecklare", ad.Headline);
        Assert.Equal("Testbolaget AB", ad.Employer);
        Assert.Equal("Stockholm", ad.Municipality);
        Assert.Equal("Stockholms län", ad.Region);
        Assert.Equal("Deltid", ad.WorkingHours);
        Assert.Equal("Hybridarbete", ad.WorkplaceModel);
        Assert.Equal("https://jobs.testbolaget.se/100", ad.ApplyLink);
        Assert.False(ad.ExperienceRequired);
        Assert.Equal(new DateTime(2026, 12, 20, 23, 59, 59), ad.Deadline);
        Assert.Contains("TypeScript", ad.Text);
    }

    [Fact]
    public void Skips_ads_without_an_id_and_removed_ads()
    {
        var page = AdParser.Parse(Fixture.Read("page.json"));

        Assert.Equal(["100", "101"], page.Ads.Select(a => a.Id));
        Assert.Equal(1, page.Skipped);
    }

    [Fact]
    public void Never_keeps_contact_details()
    {
        var page = AdParser.Parse(Fixture.Read("page.json"));
        var everything = string.Join(" ", page.Ads.Select(a => a.ToString()));

        Assert.DoesNotContain("Anna", everything);
        Assert.DoesNotContain("@testbolaget.se", everything);
        Assert.DoesNotContain("070-", everything);
    }

    [Fact]
    public void Accepts_total_as_a_plain_number()
    {
        Assert.Equal(7, AdParser.Parse("""{"total": 7, "hits": []}""").Total);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"results": []}""")]
    [InlineData("""{"total": {"value": 1}, "hits": {}}""")]
    [InlineData("[]")]
    public void Says_so_when_the_answer_looks_different(string json)
    {
        Assert.Throws<AdSourceException>(() => AdParser.Parse(json));
    }
}
