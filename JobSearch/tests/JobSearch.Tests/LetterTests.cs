using System.Net;
using System.Text.Json;
using JobSearch.Core;
using JobSearch.Core.Letters;
using JobSearch.Core.Storage;

namespace JobSearch.Tests;

public class LetterTests
{
    static readonly Profile Me = new() { Name = "Test Person", Facts = "Second-year student. Built a card game in TypeScript with 81 tests." };

    static LetterRequest Request(Language lang = Language.English) =>
        new("Junior developer", "Testbolaget AB", "We want TypeScript and tests.", Me, lang);

    [Theory]
    [InlineData("Vi söker dig som har erfarenhet av C# och som vill jobba med oss i Göteborg.", Language.Swedish)]
    [InlineData("We are looking for a developer who wants to work with our team in Stockholm.", Language.English)]
    public void Detects_the_language_of_the_ad(string text, Language expected)
    {
        Assert.Equal(expected, LetterPrompt.Detect(text));
    }

    const string SwedishAd = "Vi söker dig som vill utveckla system och jobba med oss i Göteborg. ", EnglishAd = "We are looking for a developer who wants to work with our team. ";

    [Theory]
    [InlineData(SwedishAd, Language.Swedish)]
    [InlineData(EnglishAd, Language.English)]
    [InlineData(SwedishAd + "Skicka din ansökan med CV på engelska till oss.", Language.English)]
    [InlineData(SwedishAd + "Vi läser bara ansökningar på engelska!", Language.English)]
    [InlineData(SwedishAd + "Bifoga ett CV på svenska, gärna i Word.", Language.Swedish)]
    [InlineData(SwedishAd + "Skicka din ansökan på svenska eller engelska.", Language.Swedish)]
    [InlineData(SwedishAd + "Skicka din ansökan! Du skriver och talar obehindrat på engelska.", Language.Swedish)]
    [InlineData(SwedishAd + "I din ansökan visar du att du kan kommunicera på engelska.", Language.Swedish)]
    [InlineData(EnglishAd + "Send your CV, preferably in English, to Anna.", Language.English)]
    [InlineData(EnglishAd + "Send your CV and cover letter in Swedish.", Language.Swedish)]
    [InlineData(EnglishAd + "You may send your application in Swedish or English.", Language.English)]
    [InlineData("Mail us your CV (in English). " + SwedishAd + SwedishAd + "Mejla ditt CV (på engelska).", Language.English)]
    [InlineData("Java and Spring for our team.\n\nÖppen för alla\nVi fokuserar på din kompetens, inte dina övriga förutsättningar. Vi är öppna för att anpassa rollen eller arbetsplatsen efter dina behov.", Language.English)]
    public void Writes_in_the_language_they_ask_for(string ad, Language expected) => Assert.Equal(expected, LetterPrompt.ForAd(ad));

    [Fact]
    public void The_prompt_holds_the_ad_the_facts_and_the_rules()
    {
        var prompt = LetterPrompt.Build(Request(Language.Swedish));

        Assert.Contains("in Swedish", prompt);
        Assert.Contains("Junior developer at Testbolaget AB", prompt);
        Assert.Contains("We want TypeScript and tests.", prompt);
        Assert.Contains("81 tests", prompt);
        Assert.Contains("Never invent", prompt);
        Assert.Contains("End with my name: Test Person", prompt);
    }

    [Fact]
    public void Very_long_ads_are_cut()
    {
        var prompt = LetterPrompt.Build(Request() with { AdText = new string('x', 20000) });
        Assert.True(prompt.Length < 9000);
    }

    [Fact]
    public void Cleaning_removes_em_dashes_and_markdown()
    {
        Assert.Equal("Hello, I built **this** well, it works.".Replace("**", ""),
            LetterPrompt.Clean("```\nHello, I built **this** well — it works.\n```"));
    }

    sealed class FakeOllama(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            LastBody = r.Content is null ? null : await r.Content.ReadAsStringAsync(ct);
            return answer(r);
        }
    }

    [Fact]
    public async Task Asks_the_local_model_and_returns_the_letter()
    {
        var fake = new FakeOllama(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { response = "Hello,\nI build things — and test them.\nTest Person" })),
        });
        var writer = new OllamaLetterWriter(new HttpClient(fake), "http://127.0.0.1:11434", "some-model");

        var letter = await writer.WriteAsync(Request());

        Assert.Equal("Hello,\nI build things, and test them.\nTest Person", letter);
        Assert.Contains("\"model\":\"some-model\"", fake.LastBody);
        Assert.Contains("\"stream\":false", fake.LastBody);
    }

    [Fact]
    public async Task Says_when_the_model_is_not_downloaded()
    {
        var fake = new FakeOllama(_ => new(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"model not found\"}") });
        var writer = new OllamaLetterWriter(new HttpClient(fake), "http://127.0.0.1:11434", "missing");

        var e = await Assert.ThrowsAsync<LetterException>(() => writer.WriteAsync(Request()));
        Assert.Contains("ollama pull missing", e.Message);
    }

    [Fact]
    public async Task Says_when_ollama_is_not_running()
    {
        var fake = new FakeOllama(_ => throw new HttpRequestException("Connection refused"));
        var writer = new OllamaLetterWriter(new HttpClient(fake), "http://127.0.0.1:11434", "m");

        var e = await Assert.ThrowsAsync<LetterException>(() => writer.WriteAsync(Request()));
        Assert.Contains("isn't running", e.Message);
    }

    [Fact]
    public void Profile_is_saved_and_read_back()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"jobsearch-profile-{Guid.NewGuid():N}");
        try
        {
            new Profile { Name = "Åsa Öberg", Email = "a@example.com", Facts = "Line 1\nLine 2" }.Save(dir);
            var back = Profile.Load(dir);

            Assert.Equal("Åsa Öberg", back.Name);
            Assert.Equal("Line 1\nLine 2", back.Facts);
            Assert.Contains("Åsa", File.ReadAllText(Profile.PathIn(dir)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_missing_profile_is_empty()
    {
        Assert.Equal("", Profile.Load(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid())).Name);
    }

    [Fact]
    public void Letters_are_saved_per_ad()
    {
        using var store = new AdStore("Data Source=:memory:");
        Assert.Null(store.Letter("1"));

        store.SaveLetter("1", "First", DateTime.Now);
        store.SaveLetter("1", "Edited", DateTime.Now);

        Assert.Equal("Edited", store.Letter("1"));
        Assert.Null(store.Letter("2"));
    }

    [Fact]
    public void Why_answers_are_saved_per_ad_apart_from_the_letter()
    {
        using var store = new AdStore("Data Source=:memory:");
        Assert.Null(store.Why("1"));
        store.SaveWhy("1", "First", DateTime.Now);
        store.SaveWhy("1", "Edited", DateTime.Now);
        Assert.Equal("Edited", store.Why("1"));
        Assert.Null(store.Letter("1"));
    }

    [Fact]
    public void Why_prompt_is_short_and_uses_only_my_facts()
    {
        var prompt = LetterPrompt.BuildWhy(Request(Language.Swedish));
        Assert.Contains("Write my answer in Swedish", prompt);
        Assert.Contains("Two to four sentences", prompt);
        Assert.Contains("Use only facts from \"About me\"", prompt);
        Assert.Contains("No greeting, no name", prompt);
    }
}
