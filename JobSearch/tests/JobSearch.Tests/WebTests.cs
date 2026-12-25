using System.Net;
using System.Net.Http.Json;
using JobSearch.Core;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JobSearch.Tests;

/// <summary>Starts the website on a temporary folder with three saved ads.</summary>
public sealed class WebFixture : IDisposable
{
    public string Home { get; } = Path.Combine(Path.GetTempPath(), $"jobsearch-web-{Guid.NewGuid():N}");
    public WebApplicationFactory<Program> Factory { get; }

    public WebFixture()
    {
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("JOBSEARCH_HOME", Home);
        // Emails end up as files in a folder, so a test can never send one.
        var settings = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "settings.example.json")).TrimEnd()[..^1];
        File.WriteAllText(Path.Combine(Home, "settings.json"), settings + $", \"sendToFolder\": {System.Text.Json.JsonSerializer.Serialize(Path.Combine(Home, "out"))} }}");

        using (var store = new AdStore($"Data Source={Path.Combine(Home, "jobs.db")};Pooling=False"))
        {
            var now = DateTime.Now;
            store.AddNew([Ad("1", 15), Ad("2", 13), Ad("3", 2), Ad("linkedin-4", 14)], now);
            store.SetMark("3", Mark.Applied, now);
        }
        using (var mails = new JobSearch.Core.Mail.MailStore($"Data Source={Path.Combine(Home, "jobs.db")};Pooling=False"))
        {
            var h = new JobSearch.Core.Mail.MailHeader("INBOX", 1, "<m1>", "Anna", "no-reply@teamtailor.com", null, "Intervju", DateTime.Now, false);
            mails.Add(h, "Vi vill träffa dig.", null, new JobSearch.Core.Mail.MailSort(JobSearch.Core.Mail.MailKind.Interview, "They want to meet."), DateTime.Now);
        }
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("InboxUrl", "").UseSetting("SendEvery", "0").UseSetting("ApplyEvery", "0"));
    }

    static ScoredAd Ad(string id, int points) => new(
        new Ad { Id = id, Headline = "Ad " + id, Link = "https://example.com/" + id, Deadline = DateTime.Today.AddDays(10) },
        points, [new Reason(points, "test")]);

    public void Dispose()
    {
        Factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Home, recursive: true); } catch (IOException) { }
    }
}

/// <summary>The website reads JOBSEARCH_HOME once, so there can only be one of it in a run.</summary>
[CollectionDefinition("web")]
public sealed class WebCollection : ICollectionFixture<WebFixture>;

[Collection("web")]
public class WebTests(WebFixture web)
{
    record AdDto(string Id, int Points, string Mark);

    HttpClient Client()
    {
        var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        c.DefaultRequestHeaders.Add("X-Jobs", "1");
        return c;
    }

    [Fact]
    public async Task Serves_the_page()
    {
        var html = await Client().GetStringAsync("/");
        Assert.Contains("<title>Jobs</title>", html);
    }

    [Fact]
    public async Task Lists_ads_that_fit_best_first()
    {
        var ads = await Client().GetFromJsonAsync<List<AdDto>>("/api/ads?list=hidden");
        Assert.NotNull(ads);

        var inbox = await Client().GetFromJsonAsync<List<AdDto>>("/api/ads?list=inbox");
        Assert.Equal(["1", "2"], inbox!.Where(a => a.Id is "1" or "2").Select(a => a.Id));
        Assert.DoesNotContain(inbox!, a => a.Id == "3"); // 2 points is below minPoints
    }

    [Fact]
    public async Task An_ad_says_which_site_it_is_from_and_if_its_text_is_missing()
    {
        var ads = await Client().GetFromJsonAsync<List<System.Text.Json.JsonElement>>("/api/ads?list=inbox");
        (string?, bool) About(string id) { var a = ads!.Single(a => a.GetProperty("id").GetString() == id); return (a.GetProperty("source").GetString(), a.GetProperty("wholeAd").GetBoolean()); }
        Assert.Equal(("Platsbanken", true), About("2"));
        Assert.Equal(("LinkedIn", false), About("linkedin-4"));

        var res = await Client().GetAsync("/api/apply/linkedin-4");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Contains("paste it", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Marking_moves_an_ad_between_lists()
    {
        var c = Client();
        var res = await c.PostAsJsonAsync("/api/mark", new { ids = new[] { "2" }, mark = "Rejected" });
        res.EnsureSuccessStatusCode();

        var rejected = await c.GetFromJsonAsync<List<AdDto>>("/api/ads?list=rejected");
        Assert.Contains(rejected!, a => a.Id == "2");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/ads?list=saved")).StatusCode);

        await c.PostAsJsonAsync("/api/mark", new { ids = new[] { "2" }, mark = "None" });
        var inbox = await c.GetFromJsonAsync<List<AdDto>>("/api/ads?list=inbox");
        Assert.Contains(inbox!, a => a.Id == "2");
    }

    [Fact]
    public async Task Changes_without_the_header_are_refused()
    {
        var c = web.Factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/mark", new { ids = new[] { "1" }, mark = "NotInterested" });

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Unknown_lists_are_a_bad_request()
    {
        var res = await Client().GetAsync("/api/ads?list=nope");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    record ProfileDto(string Name, string Email);
    record LetterDto(string? Text);

    [Fact]
    public async Task Details_are_saved_and_read_back()
    {
        var c = Client();
        (await c.PostAsJsonAsync("/api/profile", new { name = "Test Person", email = "t@example.com" })).EnsureSuccessStatusCode();

        var p = await c.GetFromJsonAsync<ProfileDto>("/api/profile");
        Assert.Equal("Test Person", p!.Name);
        Assert.Equal("t@example.com", p.Email);
    }

    [Fact]
    public async Task An_edited_letter_is_kept_for_its_ad()
    {
        var c = Client();
        Assert.Null((await c.GetFromJsonAsync<LetterDto>("/api/letter/1"))!.Text);

        (await c.PostAsJsonAsync("/api/letter/1", new { text = "Hej, ..." })).EnsureSuccessStatusCode();

        Assert.Equal("Hej, ...", (await c.GetFromJsonAsync<LetterDto>("/api/letter/1"))!.Text);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/letter/nope", new { text = "x" })).StatusCode);
    }

    record BookmarkletDto(string Href);

    [Fact]
    public async Task The_fill_button_carries_my_details_and_never_submits()
    {
        var c = Client();
        (await c.PostAsJsonAsync("/api/profile", new { name = "Test Person", email = "t@example.com", phone = "+46 70 000 00 00" })).EnsureSuccessStatusCode();

        var href = (await c.GetFromJsonAsync<BookmarkletDto>("/api/bookmarklet"))!.Href;
        var code = Uri.UnescapeDataString(href["javascript:".Length..]);

        Assert.StartsWith("javascript:", href);
        Assert.StartsWith("(function (P)", code);
        Assert.EndsWith(");void 0", code);
        Assert.Contains("\"name\":\"Test Person\"", code);
        Assert.Contains("t@example.com", code);
        Assert.DoesNotContain(".submit(", code);
        Assert.DoesNotContain(".click()", code);
        Assert.DoesNotContain("Facts", code); // the cover letter facts stay on this Mac
    }

    [Fact]
    public async Task Answers_need_the_questions_first()
    {
        var res = await Client().PostAsJsonAsync("/api/answers", new { questions = "  ", ad = "An ad" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    record FileDto(string File);

    [Fact]
    public async Task A_letter_is_saved_as_a_pdf_file()
    {
        var c = Client();
        var res = await c.PostAsJsonAsync("/api/letter/2/file", new { text = "Hello,\n\nA letter.\n\nTest Person", noFinder = true });
        res.EnsureSuccessStatusCode();

        var file = (await res.Content.ReadFromJsonAsync<FileDto>())!.File;
        var bytes = File.ReadAllBytes(Path.Combine(web.Home, "letters", "2", file));
        Assert.StartsWith("%PDF", System.Text.Encoding.Latin1.GetString(bytes, 0, 4));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/letter/2/file", new { text = " ", noFinder = true })).StatusCode);
    }

    record MailDto(long Id, string Subject, string Kind, string? AdId, string? Job, string? Link, bool Done, bool NoReply);
    record MailListDto(string Account, bool Ready, string AddCommand, List<MailDto> Mails);

    [Fact]
    public async Task The_inbox_app_can_tick_off_an_email_by_its_Message_ID()
    {
        var db = $"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False";
        using (var mails = new JobSearch.Core.Mail.MailStore(db))
            mails.Add(new JobSearch.Core.Mail.MailHeader("INBOX", 2, "<m2>", "Bo", "hr@firm.se", null, "Svar", DateTime.Now, false), "Tack.", null,
                new JobSearch.Core.Mail.MailSort(JobSearch.Core.Mail.MailKind.Received, "They got it."), DateTime.Now);

        var c = Client();
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/mail/by-message", new { messageId = "<m2>", done = true })).StatusCode);
        using (var mails = new JobSearch.Core.Mail.MailStore(db))
            Assert.True(mails.All().Single(m => m.MessageId == "<m2>").Done);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/mail/by-message", new { messageId = "<nope>", done = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/mail/by-message", new { done = true })).StatusCode);
    }

    [Fact]
    public async Task Emails_can_be_linked_to_a_job_and_marked_done()
    {
        var c = Client();
        var list = await c.GetFromJsonAsync<MailListDto>("/api/mail");
        var m = list!.Mails.Single(x => x.Subject == "Intervju");
        Assert.Equal(("Interview", true, false), (m.Kind, m.NoReply, m.Done));
        Assert.Contains("security add-generic-password -s jobsearch-mail", list.AddCommand);

        (await c.PostAsJsonAsync($"/api/mail/{m.Id}", new { adId = "3", done = true })).EnsureSuccessStatusCode();
        m = (await c.GetFromJsonAsync<MailListDto>("/api/mail"))!.Mails.Single();
        Assert.Equal(("3", "Ad 3", true), (m.AdId, m.Job, m.Done));

        var applied = await c.GetStringAsync("/api/ads?list=applied");
        Assert.Contains("\"kind\":\"Interview\"", applied);

        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"/api/mail/{m.Id}", new { adId = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/mail/999", new { done = true })).StatusCode);
        (await c.PostAsJsonAsync($"/api/mail/{m.Id}", new { done = false })).EnsureSuccessStatusCode();

        (await c.PostAsJsonAsync($"/api/mail/{m.Id}/delete", new { })).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await c.GetFromJsonAsync<MailListDto>("/api/mail"))!.Mails, x => x.Id == m.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"/api/mail/{m.Id}/delete", new { })).StatusCode);
    }

    [Fact]
    public async Task A_rejection_moves_its_job_to_Rejected_and_back()
    {
        var c = Client();
        string Mark(string id) => c.GetFromJsonAsync<List<AdDto>>("/api/ads?list=rejected").Result!.Any(a => a.Id == id) ? "Rejected" : "other";
        long id;
        using (var mails = new JobSearch.Core.Mail.MailStore($"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False"))
        {
            var h = new JobSearch.Core.Mail.MailHeader("INBOX", 2, "<no>", null, "hr@x.se", null, "Din ansökan", DateTime.Now, false);
            id = mails.Add(h, "Tyvärr.", null, new JobSearch.Core.Mail.MailSort(JobSearch.Core.Mail.MailKind.Rejection, "No."), DateTime.Now);
        }
        await c.PostAsJsonAsync("/api/mark", new { ids = new[] { "1" }, mark = "Applied" });

        (await c.PostAsJsonAsync($"/api/mail/{id}", new { adId = "1" })).EnsureSuccessStatusCode();
        Assert.Equal("Rejected", Mark("1"));

        (await c.PostAsJsonAsync($"/api/mail/{id}", new { done = true })).EnsureSuccessStatusCode();
        Assert.Equal("Rejected", Mark("1"));                       // marking it done changes nothing

        (await c.PostAsJsonAsync($"/api/mail/{id}", new { kind = "Other" })).EnsureSuccessStatusCode();
        Assert.Equal("other", Mark("1"));                          // sorted wrong: back to Applied
        var applied = await c.GetFromJsonAsync<List<AdDto>>("/api/ads?list=applied");
        Assert.Contains(applied!, a => a.Id == "1");

        (await c.PostAsJsonAsync($"/api/mail/{id}", new { kind = "Rejection" })).EnsureSuccessStatusCode();
        Assert.Equal("Rejected", Mark("1"));
        (await c.PostAsJsonAsync($"/api/mail/{id}/delete", new { })).EnsureSuccessStatusCode();
        Assert.Equal("other", Mark("1"));                          // deleted: back to Applied
        await c.PostAsJsonAsync("/api/mark", new { ids = new[] { "1" }, mark = "None" });
    }

    record AnswerDto(long Id, string Kind, string Summary, bool Done);
    record PersonDto(string Id, string Status, string Subject, string Body, DateTime? At, string? Employer, AnswerDto? Answer);
    record PeopleDto(bool Connected, bool Auto, List<PersonDto> Emails);

    [Fact]
    public async Task Emails_to_people_wait_for_Send_and_can_be_changed_skipped_and_stopped()
    {
        using (var outreach = new JobSearch.Core.People.OutreachStore($"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False"))
            foreach (var id in new[] { "1", "2" })
                outreach.Add(new(id, JobSearch.Core.People.OutreachKind.Ask, JobSearch.Core.Letters.Language.Swedish, "Fråga", "Hej hej", "person" + id), DateTime.Now);
        var c = Client();
        async Task<Dictionary<string, PersonDto>> Get() => (await c.GetFromJsonAsync<PeopleDto>("/api/people"))!.Emails.ToDictionary(e => e.Id);
        Assert.True((await c.GetFromJsonAsync<PeopleDto>("/api/people"))!.Connected);
        Assert.Contains("\"people\":2", await c.GetStringAsync("/api/state"));
        Assert.All((await Get()).Values, e => Assert.Equal(("Ready", true), (e.Status, e.At > DateTime.Now))); // says when it would go

        (await c.PostAsJsonAsync("/api/people/text/1", new { subject = "Ny fråga", body = "Ny text" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/people/text/1", new { subject = "", body = "x" })).StatusCode);
        (await c.PostAsJsonAsync("/api/people/set", new { items = new[] { "2" }, status = "Skipped" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/people/set", new { items = new[] { "1" }, status = "Sent" })).StatusCode);

        // The page sends the ones it showed. One I've skipped stays where it is.
        Assert.Contains("\"queued\":1", await (await c.PostAsJsonAsync("/api/people/send", new { items = new[] { "1", "2" } })).Content.ReadAsStringAsync());
        var now = await Get();
        Assert.Equal(("Queued", "Ny fråga", "Skipped"), (now["1"].Status, now["1"].Subject, now["2"].Status));

        (await c.PostAsJsonAsync("/api/people/set", new { items = new[] { "1" }, status = "Ready" })).EnsureSuccessStatusCode();
        Assert.Equal("Ready", (await Get())["1"].Status);
        (await c.PostAsJsonAsync("/api/people/auto", new { on = true })).EnsureSuccessStatusCode();
        Assert.True((await c.GetFromJsonAsync<PeopleDto>("/api/people"))!.Auto);

        // It goes, and they answer. The answer shows next to my email, and gives the ad.
        var db = $"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False";
        using (var ads = new AdStore(db))
        using (var outreach = new JobSearch.Core.People.OutreachStore(db))
        using (var mails = new JobSearch.Core.Mail.MailStore(db))
        {
            outreach.Queue("1", DateTime.Now);
            outreach.Start("1");
            outreach.Finish("1", JobSearch.Core.People.OutreachStatus.Sent, DateTime.Now.AddHours(-1), "<mine>");
            var h = new JobSearch.Core.Mail.MailHeader("INBOX", 3, "<answer>", "Anna", "anna@firm.se", null, "Sv: Ny fråga", DateTime.Now, false);
            mails.Add(h, "Sök via annonsen.", new(ads.Find("1")!, "it's a reply"), new(JobSearch.Core.Mail.MailKind.Apply, "They want me to apply."), DateTime.Now);
        }
        var answer = (await Get())["1"].Answer!;
        Assert.Equal(("Apply", "They want me to apply.", false), (answer.Kind, answer.Summary, answer.Done));
        var mail = (await c.GetFromJsonAsync<MailListDto>("/api/mail"))!.Mails.Single(m => m.Id == answer.Id);
        Assert.Equal(("Ad 1", "https://example.com/1"), (mail.Job, mail.Link));
        (await c.PostAsJsonAsync($"/api/mail/{mail.Id}/delete", new { })).EnsureSuccessStatusCode();
        Assert.Null((await Get())["1"].Answer);
    }

    record ApplyDto(string? Email, string? Subject, string? Body, string? Language);
    record AttachedDto(List<string> Attached);

    [Fact]
    public async Task An_ad_that_wants_email_gets_a_draft_with_the_CV_and_letter()
    {
        var c = Client();
        var cv = Path.Combine(web.Home, "cv-en.pdf");
        File.WriteAllBytes(cv, JobSearch.Core.Letters.LetterPdf.Make("CV", new Profile { Name = "Test" }));
        (await c.PostAsJsonAsync("/api/profile", new { name = "Test Person", email = "me@example.com", cvEnglish = cv })).EnsureSuccessStatusCode();
        using (var store = new AdStore($"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False"))
        {
            var ad = new Ad { Id = "hm-mail", Headline = "Developer", Employer = "Firm", Link = "https://example.com/hm",
                Text = "Send your application and CV to jobs@firm.example.com today." };
            store.AddNew([new ScoredAd(ad, 9, [])], DateTime.Now);
            store.SaveTexts([ad]);
        }

        var a = await c.GetFromJsonAsync<ApplyDto>("/api/apply/hm-mail");
        Assert.Equal(("jobs@firm.example.com", "English"), (a!.Email, a.Language));

        var res = await c.PostAsJsonAsync("/api/apply/hm-mail/email", new
        {
            to = a.Email, subject = a.Subject, body = a.Body, letter = "Hello,\n\nA letter.\n\nTest Person", language = "English", noOpen = true,
        });
        res.EnsureSuccessStatusCode();
        var attached = (await res.Content.ReadFromJsonAsync<AttachedDto>())!.Attached;
        Assert.Equal(["cv-en.pdf", "Test_Person_Cover_letter_Firm.pdf"], attached);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/apply/hm-mail/email", new { to = "nope", language = "English", noOpen = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/apply/hm-mail/email", new { to = "a@b.se", language = "Swedish", noOpen = true })).StatusCode); // no Swedish CV
    }
}
