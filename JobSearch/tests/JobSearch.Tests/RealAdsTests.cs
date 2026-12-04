using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Scoring;

namespace JobSearch.Tests;

/// <summary>
/// Real ads saved on 3 December 2026, scored with the default settings.
/// If a change to the points moves one of these, the test shows which ad
/// and why, so I can decide if the change is right.
/// </summary>
public class RealAdsTests
{
    static readonly Settings Defaults =
        Settings.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "settings.example.json"));

    static readonly Dictionary<string, ScoredAd> Scored =
        AdParser.Parse(Fixture.Read("real-ads.json")).Ads
            .Select(new Scorer(Defaults).Score)
            .ToDictionary(s => s.Ad.Id);

    [Theory]
    // Good for me: junior, student or no experience asked
    [InlineData("31785264", 18, "Student job, TypeScript and React")]
    [InlineData("31768067", 15, "Junior fullstack, C# and TypeScript")]
    [InlineData("31768820", 15, "Junior frontend")]
    [InlineData("31711103", 6, "Developer, C# and .NET, no years asked")]
    [InlineData("31785526", 6, "Part-time research engineer, no experience needed")]
    // Close, but hidden
    [InlineData("31697916", 3, "Right skills, but asks for 3 years")]
    [InlineData("31759122", 3, "Part-time IT technician in Norrbotten")]
    [InlineData("31794128", 3, "IT technician in Boden")]
    [InlineData("31600952", 3, "New graduates only, outside my places")]
    [InlineData("31763344", 0, "Cyber security systems engineer")]
    // Not for me
    [InlineData("31795350", -1, "Asks for solid experience")]
    [InlineData("31605088", -3, "Senior in the title")]
    [InlineData("31787175", -4, "Asks for 5 years")]
    [InlineData("31801362", -5, "Asks for 3 years")]
    [InlineData("31805490", -7, "Asks for 4 years")]
    [InlineData("31792850", -16, "Project manager, 5 years")]
    [InlineData("31768318", -22, "Senior specialist, 5 years")]
    public void Real_ads_get_the_expected_points(string id, int points, string what)
    {
        var s = Scored[id];
        Assert.True(points == s.Points,
            $"{what} ({s.Ad.Headline}): expected {points}, got {s.Points} from {string.Join(", ", s.Reasons)}");
    }

    [Fact]
    public void Every_saved_ad_is_checked()
    {
        Assert.Equal(17, Scored.Count);
    }

    [Fact]
    public void Ads_asking_for_years_of_experience_are_hidden()
    {
        var asking = Scored.Values.Where(s => s.Reasons.Any(r => r.Why.StartsWith("asks for"))).ToList();

        Assert.NotEmpty(asking);
        Assert.All(asking, s => Assert.True(s.Points < Defaults.MinPoints, s.Ad.Headline));
    }

    [Fact]
    public void Junior_titles_beat_everything_that_asks_for_experience()
    {
        int worstJunior = Scored.Values.Where(s => s.Ad.Headline.Contains("Junior")).Min(s => s.Points);
        int bestExperienced = Scored.Values.Where(s => s.Reasons.Any(r => r.Why.StartsWith("asks for"))).Max(s => s.Points);

        Assert.True(worstJunior > bestExperienced);
    }
}
