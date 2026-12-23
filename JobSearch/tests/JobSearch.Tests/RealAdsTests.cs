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
    // Good for me: junior or student
    [InlineData("31785264", 22, "Student job, TypeScript and React")]
    [InlineData("31768820", 19, "Junior frontend")]
    [InlineData("31768067", 19, "Junior fullstack, C# and TypeScript")]
    // Close, but hidden
    [InlineData("31785526", 10, "Part-time research engineer, no experience needed")]
    [InlineData("31711103", 10, "Developer, C# and .NET, no years asked")]
    [InlineData("31697916", 7, "Right skills, but asks for 3 years")]
    [InlineData("31600952", 7, "New graduates only, outside my places")]
    [InlineData("31794128", 6, "IT technician in Boden")]
    [InlineData("31759122", 6, "Part-time IT technician in Norrbotten")]
    [InlineData("31795350", 4, "Asks for solid experience")]
    [InlineData("31763344", 4, "Cyber security systems engineer")]
    // Not for me
    [InlineData("31605088", 2, "Senior in the title")]
    [InlineData("31787175", 0, "Asks for 5 years")]
    [InlineData("31801362", -1, "Asks for 3 years")]
    [InlineData("31805490", -3, "Asks for 4 years")]
    [InlineData("31792850", -12, "Project manager, 5 years")]
    [InlineData("31768318", -16, "Senior specialist, 5 years")]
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
