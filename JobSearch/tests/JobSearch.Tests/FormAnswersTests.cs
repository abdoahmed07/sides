using JobSearch.Core;
using JobSearch.Core.Letters;

namespace JobSearch.Tests;

public class FormAnswersTests
{
    static readonly Profile Me = new() { Name = "Test Person", Facts = "Student at LTU. Java and C#." };

    [Fact]
    public void Reads_the_answers_and_tidies_them()
    {
        var json = """{"answers": [{"question": "Kan du arbeta i Göteborg?", "answer": "Ja"}, {"question": "Krav", "answer": "Jag har **Java** — och C#."}, {"question": "Tom", "answer": " "}]}""";
        var a = FormAnswers.Read(json);
        Assert.Equal(2, a.Count);
        Assert.Equal(("Kan du arbeta i Göteborg?", "Ja"), (a[0].Question, a[0].Answer));
        Assert.Equal("Jag har Java, och C#.", a[1].Answer);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"events": []}""")]
    [InlineData("""{"answers": "Ja"}""")]
    public void Broken_answers_give_an_empty_list(string json) => Assert.Empty(FormAnswers.Read(json));

    [Fact]
    public void The_prompt_has_the_questions_the_ad_and_only_my_facts()
    {
        var p = FormAnswers.Build("Junior Java-utvecklare i Göteborg", "Beskriv kort hur du uppfyller kraven, max 80 ord.", Me, Language.Swedish);
        Assert.Contains("in Swedish", p);
        Assert.Contains("max 80 ord", p);
        Assert.Contains("Junior Java-utvecklare", p);
        Assert.Contains("Student at LTU", p);
        Assert.Contains("Never invent", p);
        Assert.Contains("say plainly that I don't have it yet", p);
        Assert.DoesNotContain("The job ad:", FormAnswers.Build(null, "Why us?", Me, Language.English));
    }

    [Theory]
    [InlineData("Ja", 1)]
    [InlineData("Jag läser  andra året\npå LTU.", 6)]
    [InlineData("", 0)]
    public void Counts_words_like_a_form(string text, int words) => Assert.Equal(words, FormAnswers.Words(text));
}
