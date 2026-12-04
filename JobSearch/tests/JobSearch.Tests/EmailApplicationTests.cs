using JobSearch.Core;
using JobSearch.Core.Applying;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;

namespace JobSearch.Tests;

public class EmailApplicationTests
{
    static readonly Profile Me = new() { Name = "Åsa Öberg", Email = "asa@example.com", Phone = "070 000 00 00", Portfolio = "https://asa.example.com" };

    static Ad A(string text = "", string? email = null, string? reference = null) => new()
    {
        Id = "1", Headline = "Systemutvecklare", Employer = "Firma AB", Link = "https://example.com", Text = text,
        ApplyEmail = email, ApplyReference = reference,
    };

    [Theory]
    [InlineData(null, "Skicka din ansökan med CV till jobb@firma.se.", "jobb@firma.se")]
    [InlineData(null, "Send your application and resume to careers@company.com by Friday", "careers@company.com")]
    [InlineData("rekrytering@firma.se", "Kontakta anna@firma.se vid frågor.", "rekrytering@firma.se")]
    [InlineData(null, "Har du frågor? Ring eller mejla Anna, anna@firma.se. Vi ses!", null)]
    [InlineData(null, "Inget här.", null)]
    public void Finds_where_to_send_the_application(string? field, string text, string? expected)
    {
        Assert.Equal(expected, EmailApplication.FindEmail(A(text, field)));
    }

    [Fact]
    public void A_swedish_email_quotes_the_reference()
    {
        var d = EmailApplication.Draft(A(reference: "SU-12"), Me, Language.Swedish, "jobb@firma.se");
        Assert.Equal("Ansökan: Systemutvecklare (ref. SU-12)", d.Subject);
        Assert.Contains("tjänsten som Systemutvecklare hos Firma AB, referens SU-12", d.Body);
        Assert.EndsWith("Åsa Öberg\n070 000 00 00\nhttps://asa.example.com", d.Body);
        Assert.DoesNotContain("—", d.Body);
    }

    [Fact]
    public void An_english_email_without_a_reference()
    {
        var d = EmailApplication.Draft(A(), Me, Language.English, "x@firma.se");
        Assert.Equal("Application: Systemutvecklare", d.Subject);
        Assert.Contains("My CV and cover letter are attached.", d.Body);
    }

    [Fact]
    public void A_reference_that_is_only_the_title_is_left_out()
    {
        var d = EmailApplication.Draft(A(reference: "systemutvecklare"), Me, Language.English, "x@firma.se");
        Assert.Equal("Application: Systemutvecklare", d.Subject);
    }

    [Fact]
    public void Reads_the_apply_email_and_reference_from_platsbanken()
    {
        var json = """{"total":1,"hits":[{"id":"9","headline":"Dev","webpage_url":"https://x","application_details":{"email":" jobb@firma.se ","reference":"SU-12","url":null}}]}""";
        var ad = AdParser.Parse(json).Ads.Single();
        Assert.Equal(("jobb@firma.se", "SU-12"), (ad.ApplyEmail, ad.ApplyReference));
    }
}
