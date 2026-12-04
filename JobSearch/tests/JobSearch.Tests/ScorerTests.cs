using JobSearch.Core;
using JobSearch.Core.Scoring;

namespace JobSearch.Tests;

public class ScorerTests
{
    static Settings MySettings() => new()
    {
        Places = new() { ["Stockholms län"] = 3, ["Västra Götalands län"] = 3 },
        OtherPlaces = -1,
        Remote = 2,
        PartTime = 1,
        Skills = new() { ["TypeScript"] = 3, ["React"] = 2, ["Java"] = 2, ["C#"] = 2, [".NET"] = 1, ["C++"] = 2 },
        MaxSkillPoints = 6,
        Words = new() { ["junior"] = 3, ["senior"] = -4 },
        TitleWords = new() { ["erfaren"] = -6 },
        MaxYears = 2,
        TooManyYears = -5,
        NoExperienceNeeded = 2,
    };

    static Ad MakeAd(string text, string headline = "Utvecklare", string? region = "Stockholms län",
        string? hours = "Heltid", string? model = null, bool? experience = null) => new()
    {
        Id = "1", Headline = headline, Link = "https://example.com", Text = text,
        Region = region, WorkingHours = hours, WorkplaceModel = model, ExperienceRequired = experience,
    };

    static List<string> Reasons(ScoredAd s) => s.Reasons.Select(r => r.ToString()).ToList();

    [Fact]
    public void Adds_up_points_and_shows_why()
    {
        var s = new Scorer(MySettings()).Score(
            MakeAd("Vi bygger med TypeScript och React.", headline: "Junior utvecklare", hours: "Deltid", experience: false));

        Assert.Equal(3 + 1 + 5 + 6 + 2, s.Points);
        Assert.Equal(["+3 Stockholms län", "+1 part-time", "+5 TypeScript, React", "+6 junior (in title)", "+2 no experience needed"], Reasons(s));
    }

    [Fact]
    public void Too_many_years_of_experience_loses_points()
    {
        var s = new Scorer(MySettings()).Score(MakeAd("Senior roll. Du har minst 5 års erfarenhet av Java.", experience: true));

        Assert.Contains("-5 asks for 5 years of experience", Reasons(s));
        Assert.Contains("-4 senior", Reasons(s));
    }

    [Fact]
    public void Words_in_the_text_count_once_and_in_the_title_twice()
    {
        var scorer = new Scorer(MySettings());

        Assert.Contains("+3 junior", Reasons(scorer.Score(MakeAd("Passar dig som är junior."))));
        Assert.Contains("+6 junior (in title)", Reasons(scorer.Score(MakeAd("Passar dig som är junior.", headline: "Junior utvecklare"))));
    }

    [Fact]
    public void Title_words_are_ignored_in_the_text()
    {
        var scorer = new Scorer(MySettings());

        Assert.DoesNotContain(Reasons(scorer.Score(MakeAd("Du får en erfaren mentor."))), r => r.Contains("erfaren"));
        Assert.Contains("-6 erfaren (in title)", Reasons(scorer.Score(MakeAd("", headline: "Erfaren utvecklare"))));
    }

    [Fact]
    public void Skill_points_are_capped()
    {
        var s = new Scorer(MySettings()).Score(MakeAd("TypeScript, React, Java, C# and C++."));

        Assert.Contains("+6 TypeScript, React, Java, C#, C++ (capped)", Reasons(s));
    }

    [Fact]
    public void Remote_counts_instead_of_the_place()
    {
        var s = new Scorer(MySettings()).Score(MakeAd("", region: "Skåne län", model: "Distansarbete"));

        Assert.Equal(["+2 remote"], Reasons(s));
    }

    [Fact]
    public void Other_places_get_their_own_points()
    {
        var s = new Scorer(MySettings()).Score(MakeAd("", region: "Skåne län"));


        Assert.Equal(["-1 Skåne län"], Reasons(s));
    }

    [Theory]
    [InlineData("We use JavaScript", "Java", false)]
    [InlineData("Java och Kotlin", "Java", true)]
    [InlineData("Erfarenhet av C# och .NET", "C#", true)]
    [InlineData("Erfarenhet av C# och .NET", ".NET", true)]
    [InlineData("ASP.NET Core", ".NET", false)]
    [InlineData("Modern C++17", "C++", false)]
    [InlineData("C++ och Rust", "C++", true)]
    [InlineData("C++ och Rust", "C#", false)]
    [InlineData("Seniorkonsult", "senior", false)]
    [InlineData("SENIOR developer", "senior", true)]
    public void Words_only_match_on_their_own(string text, string word, bool matches)
    {
        Assert.Equal(matches, Scorer.WordRegex(word).IsMatch(text));
    }

    [Theory]
    [InlineData("Du har minst 5 års erfarenhet av backend.", 5)]
    [InlineData("Minst tre års erfarenhet krävs.", 3)]
    [InlineData("3-5 years of experience with Java", 3)]
    [InlineData("5+ years of professional experience", 5)]
    [InlineData("You have worked as a developer for 4 years", 4)]
    [InlineData("2 års erfarenhet och gärna 6 års erfarenhet av ledarskap", 6)]
    [InlineData("Minst tre års dokumenterad frontendutveckling.", 3)]
    [InlineData("Vi har funnits i 20 år och växer.", null)]
    [InlineData("Tjänsten är ett vikariat på 1 år.", null)]
    [InlineData("Ingen erfarenhet krävs.", null)]
    public void Finds_the_years_of_experience_asked_for(string text, int? years)
    {
        Assert.Equal(years, Scorer.YearsAsked(text));
    }
}
