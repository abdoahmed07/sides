using System.Net;
using JobSearch.Core;
using JobSearch.Core.Mail;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Tests;

public class MailMatcherTests
{
    static SavedAd Job(string id, string? employer, Mark mark = Mark.Applied) =>
        new(id, "Developer", employer, null, null, null, "https://example.com", null, null, 8, "", DateTime.Today, mark, DateTime.Today);

    static MailHeader Mail(string from, string? name = null, string subject = "Hej", bool bulk = false, string? replyTo = null) =>
        new("INBOX", 1, Guid.NewGuid().ToString(), name, from, replyTo, subject, DateTime.Now, bulk);

    static readonly SavedAd[] Jobs = [Job("e", "Ericsson AB"), Job("v", "Volvo Car Corporation"), Job("g", "Göteborgs Stad"), Job("s", "Sigma Technology Sverige AB")];

    [Fact]
    public void Matches_the_company_s_own_domain()
    {
        var m = MailMatcher.Match(Mail("anna.svensson@ericsson.com"), null, Jobs);
        Assert.Equal("e", m?.Ad.Id);
        Assert.Contains("ericsson.com", m!.Why);
    }

    [Fact]
    public void Matches_the_sender_name_on_a_recruiting_site()
    {
        var m = MailMatcher.Match(Mail("no-reply@teamtailor.com", name: "Volvo Car Corporation"), null, Jobs);
        Assert.Equal("v", m?.Ad.Id);
    }

    [Fact]
    public void Matches_a_domain_without_å_ä_ö()
    {
        Assert.Equal("g", MailMatcher.Match(Mail("rekrytering@goteborgsstad.se"), null, Jobs)?.Ad.Id);
    }

    [Fact]
    public void Words_like_Sverige_and_Technology_alone_don_t_match()
    {
        Assert.Null(MailMatcher.Match(Mail("news@technology-sverige.se", subject: "Nyheter"), null, Jobs));
    }

    [Fact]
    public void A_name_only_in_the_body_needs_job_words_too()
    {
        var plain = Mail("friend@gmail.com", subject: "Middag?");
        Assert.Null(MailMatcher.Match(plain, "Jag såg att Ericsson AB flyttar.", Jobs));

        var jobby = Mail("anna@hr-firma.se", subject: "Din ansökan");
        Assert.Equal("e", MailMatcher.Match(jobby, "Tack för din ansökan till Ericsson.", Jobs)?.Ad.Id);
    }

    [Fact]
    public void A_newsletter_that_names_the_company_isn_t_about_my_application()
    {
        var news = Mail("jobs-noreply@linkedin.com", subject: "Ericsson is hiring", bulk: true);
        Assert.Null(MailMatcher.Match(news, "Apply now to Ericsson", Jobs));
        Assert.False(MailMatcher.Worth(news, null));
    }

    [Fact]
    public void Worth_reading_recruiting_sites_and_job_subjects_only()
    {
        Assert.True(MailMatcher.Worth(Mail("x@candidates.teamtailor-mail.com"), null));
        Assert.True(MailMatcher.Worth(Mail("person@firm.se", subject: "Intervju nästa vecka?"), null));
        Assert.False(MailMatcher.Worth(Mail("mamma@icloud.com", subject: "Middag"), null));
    }

    [Fact]
    public void Applied_beats_saved_when_both_fit()
    {
        var jobs = new[] { Job("saved", "Ericsson AB", Mark.Saved), Job("applied", "Ericsson AB") };
        var m = MailMatcher.Match(Mail("hr@ericsson.com"), null, jobs);
        Assert.Equal("applied", m?.Ad.Id);
        Assert.False(m!.Sure); // two jobs there and the email doesn't say which
    }

    const string EricssonNo = "Thank you for your interest in joining Ericsson. We have taken the time to carefully review your application " +
        "for the position Entry Level: DPD Developer and while your skills and background are impressive, we have received other applicants.";

    [Theory]
    [InlineData(EricssonNo, "Entry Level: DPD Developer")]
    [InlineData("Thanks for applying for the role of Software Engineer. We will be in touch.", "Software Engineer")]
    [InlineData("Tack för din ansökan till tjänsten som Systemutvecklare inom Göteborgs Stad.", "Systemutvecklare")]
    [InlineData("Thank you for applying. The role you applied for has been filled.", null)]
    [InlineData("We review every position carefully.", null)]
    public void Reads_the_role_an_email_names(string text, string? role)
    {
        Assert.Equal(role, MailMatcher.NamedRole(text));
    }

    static SavedAd Titled(string id, string title, string employer) =>
        new(id, title, employer, null, null, null, "https://example.com", null, null, 8, "", DateTime.Today, Mark.Applied, DateTime.Today);

    [Fact]
    public void An_email_about_another_role_at_the_company_isn_t_linked()
    {
        var jobs = new[] { Titled("v", "Entry level: Verification Developer", "Ericsson AB") };
        Assert.Null(MailMatcher.Match(Mail("No.reply@ericsson.com", subject: "Your opinion matters to us!"), EricssonNo, jobs));
    }

    [Fact]
    public void The_role_named_picks_the_right_job_and_is_sure()
    {
        var jobs = new[] { Titled("v", "Entry level: Verification Developer", "Ericsson AB"), Titled("d", "Entry Level: DPD Developer", "Ericsson AB") };
        var m = MailMatcher.Match(Mail("No.reply@ericsson.com", subject: "Your opinion matters to us!"), EricssonNo, jobs);
        Assert.Equal("d", m?.Ad.Id);
        Assert.True(m!.Sure);
        Assert.Contains("names the role", m.Why);
    }

    [Fact]
    public void One_job_at_the_company_and_no_role_named_is_sure()
    {
        var jobs = new[] { Titled("n", "Junior Androidutvecklare", "Nexer Tech Talent AB") };
        var m = MailMatcher.Match(Mail("agnes@nexertechtalentab.teamtailor-mail.com"), "Vi har tagit emot din ansökan!", jobs);
        Assert.Equal("n", m?.Ad.Id);
        Assert.True(m!.Sure);
    }
}

public class MailSorterTests
{
    [Theory]
    [InlineData("Tack för din ansökan", "Vi har tagit emot din ansökan och återkommer.", MailKind.Received)]
    [InlineData("Din ansökan", "Tack för din ansökan. Tyvärr har vi valt att gå vidare med andra kandidater.", MailKind.Rejection)]
    [InlineData("Update on your application", "Unfortunately we will not be moving forward.", MailKind.Rejection)]
    [InlineData("Intervju", "Vi vill gärna träffa dig. Boka en tid i länken.", MailKind.Interview)]
    [InlineData("Next step", "Please book a time for a first call with our team.", MailKind.Interview)]
    [InlineData("Kodtest", "Här är ditt kodtest på Codility, gör det inom 5 dagar.", MailKind.Test)]
    [InlineData("Erbjudande", "Vi vill erbjuda dig en tjänst som utvecklare.", MailKind.Offer)]
    [InlineData("Fråga", "Kan du skicka dina betyg?", MailKind.Other)]
    public void Rules_sort_common_emails(string subject, string body, MailKind expected)
    {
        Assert.Equal(expected, RuleMailSorter.Kind(subject, body));
    }

    [Fact]
    public void Reads_the_AI_s_answer()
    {
        var s = OllamaMailSorter.Read("""{"kind": "Interview", "summary": "They want a call — next week."}""");
        Assert.Equal(MailKind.Interview, s?.Kind);
        Assert.DoesNotContain("—", s!.Summary);
        Assert.Equal(MailKind.NotJob, OllamaMailSorter.Read("""{"kind":"notjob","summary":""}""")?.Kind);
        Assert.Null(OllamaMailSorter.Read("""{"kind":"maybe"}"""));
        Assert.Null(OllamaMailSorter.Read("not json"));
    }

    [Fact]
    public async Task Falls_back_to_the_rules_when_the_AI_is_off()
    {
        using var http = new HttpClient(new Down());
        var sorter = new OllamaMailSorter(http, "http://127.0.0.1:1", "m");
        var h = new MailHeader("INBOX", 1, "id", null, "a@b.se", null, "Intervju", DateTime.Now, false);
        var s = await sorter.SortAsync(h, "Vi vill träffa dig.", null);
        Assert.Equal(MailKind.Interview, s.Kind);
        Assert.Equal("Intervju", s.Summary);
    }

    [Fact]
    public void The_prompt_never_asks_to_send_and_names_the_job()
    {
        var h = new MailHeader("INBOX", 1, "id", "Anna", "a@b.se", null, "Hej", DateTime.Now, false);
        var p = OllamaMailSorter.Prompt(h, new string('x', 5000), "Developer at Ericsson");
        Assert.Contains("Developer at Ericsson", p);
        Assert.True(p.Length < 4500);
    }

    [Theory]
    [InlineData("no-reply@teamtailor.com", true)]
    [InlineData("noreply@varbi.com", true)]
    [InlineData("donotreply@workday.com", true)]
    [InlineData("anna.svensson@ericsson.com", false)]
    public void Knows_addresses_that_take_no_replies(string address, bool noReply)
    {
        Assert.Equal(noReply, ReplyPrompt.NoReply(address));
    }

    sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            throw new HttpRequestException("refused");
    }
}

public class MailWatcherTests : IDisposable
{
    static readonly DateTime Now = new(2026, 12, 10, 9, 0, 0);
    readonly string _db = $"Data Source=file:mail{Guid.NewGuid():N}?mode=memory&cache=shared";
    readonly AdStore _ads;
    readonly MailStore _mails;

    public MailWatcherTests()
    {
        _ads = new AdStore(_db);
        _mails = new MailStore(_db);
        _ads.AddNew([Ad("e", "Ericsson AB"), Ad("v", "Volvo Cars")], Now);
        _ads.SetMark("e", Mark.Applied, Now);
        _ads.SetMark("v", Mark.Saved, Now);
    }

    public void Dispose() { _mails.Dispose(); _ads.Dispose(); }

    static ScoredAd Ad(string id, string employer) =>
        new(new Ad { Id = id, Headline = "Developer", Employer = employer, Link = "https://example.com" }, 8, []);

    static MailHeader H(string id, string from, string subject, string? name = null, bool bulk = false) =>
        new("INBOX", 1, id, name, from, null, subject, Now.AddHours(-1), bulk);

    sealed class FakeSource(List<MailHeader> list, Dictionary<string, string> bodies) : IMailSource
    {
        public List<string> BodiesRead { get; } = [];
        public bool Fail { get; init; }
        public Task<List<MailHeader>> ListAsync(DateTime since, CancellationToken ct = default) =>
            Fail ? throw new MailException("No mail password in the Keychain yet.") : Task.FromResult(list);
        public Task<string> BodyAsync(MailHeader m, CancellationToken ct = default)
        {
            BodiesRead.Add(m.MessageId);
            return Task.FromResult(bodies.GetValueOrDefault(m.MessageId, ""));
        }
        public Task<string> WithLinksAsync(MailHeader m, CancellationToken ct = default) => BodyAsync(m, ct);
    }

    /// <summary>Sorts by rules, but says "not a job" for anything with "newsletter" in it.</summary>
    sealed class FakeSorter : IMailSorter
    {
        public Task<MailSort> SortAsync(MailHeader m, string body, string? job, CancellationToken ct = default) =>
            Task.FromResult(body.Contains("newsletter")
                ? new MailSort(MailKind.NotJob, "")
                : new MailSort(RuleMailSorter.Kind(m.Subject, body), "summary for " + job));
    }

    static readonly Settings Settings = new();

    /// <summary>Like the AI: the kind by rules, and the role and company when the body says "Role: ..." and "Company: ...".</summary>
    sealed class RoleSorter : IMailSorter
    {
        public Task<MailSort> SortAsync(MailHeader m, string body, string? job, CancellationToken ct = default)
        {
            string? Find(string key) => body.Split('\n').FirstOrDefault(l => l.StartsWith(key + ": "))?[(key.Length + 2)..].Trim();
            return Task.FromResult(new MailSort(RuleMailSorter.Kind(m.Subject, body), "summary", Find("Role"), Find("Company")));
        }
    }

    [Fact]
    public async Task A_rejection_for_a_job_not_in_the_list_adds_it_as_Rejected()
    {
        var source = new FakeSource([H("x1", "diana@eccera.com", "Återkoppling kring din ansökan", name: "Diana")],
            new() { ["x1"] = "Tyvärr går vi inte vidare.\nRole: Junior IT-support\nCompany: Eccera" });

        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new RoleSorter(), Now);

        var job = Assert.Single(_ads.Marked(Mark.Rejected));
        Assert.Equal(("Junior IT-support", "Eccera", ""), (job.Headline, job.Employer, job.Link));
        Assert.Equal(job.Id, Assert.Single(r.New).AdId);
    }

    [Fact]
    public async Task Later_emails_about_a_job_added_from_email_find_it()
    {
        var source = new FakeSource([
            H("y1", "jobs@eccera.com", "Tack för din ansökan"),
            H("y2", "jobs@eccera.com", "Din ansökan"),
        ], new() {
            ["y1"] = "Vi har tagit emot din ansökan.\nRole: Junior IT-support\nCompany: Eccera",
            ["y2"] = "Tyvärr har vi valt andra kandidater för Junior IT-support.",
        });

        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new RoleSorter(), Now);

        var job = Assert.Single(_ads.Marked(Mark.Rejected));
        Assert.All(_mails.All(), m => Assert.Equal(job.Id, m.AdId));
        Assert.DoesNotContain(_ads.Marked(Mark.Applied), a => a.Id.StartsWith("mail-"));
    }

    [Fact]
    public async Task A_thanks_for_applying_that_names_no_role_adds_no_job()
    {
        var source = new FakeSource([H("z1", "no-reply@teamtailor.com", "Tack för din ansökan", name: "Bemannica")],
            new() { ["z1"] = "Vi har tagit emot din ansökan." });

        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new RoleSorter(), Now);

        Assert.Null(Assert.Single(_mails.All()).AdId);
        Assert.DoesNotContain(_ads.Marked(Mark.Applied), a => a.Id.StartsWith("mail-"));
    }

    [Fact]
    public async Task Old_rejections_with_no_job_get_one_once()
    {
        var h = H("old", "diana@eccera.com", "Återkoppling");
        _mails.Add(h, "Tyvärr går vi inte vidare.\nRole: Junior IT-support\nCompany: Eccera", null, new MailSort(MailKind.Rejection, "s"), Now);

        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, new FakeSource([], []), new RoleSorter(), Now);
        var job = Assert.Single(_ads.Marked(Mark.Rejected));
        Assert.Equal("Junior IT-support", job.Headline);

        // Unlinked by hand afterwards: it isn't added again.
        _mails.Link(_mails.All()[0].Id, null, null);
        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, new FakeSource([], []), new RoleSorter(), Now);
        Assert.Single(_ads.Marked(Mark.Rejected));
    }

    [Fact]
    public async Task Keeps_job_emails_links_them_and_skips_the_rest()
    {
        var source = new FakeSource([
            H("1", "hr@ericsson.com", "Intervju"),
            H("2", "mamma@icloud.com", "Middag"),
            H("3", "no-reply@teamtailor.com", "Tack för din ansökan", name: "Volvo Cars"),
            H("4", "news@teamtailor.com", "Our newsletter"),
            H("5", "me@icloud.com", "Re: Intervju"),
        ], new() { ["1"] = "Vi vill träffa dig. Boka en tid.", ["3"] = "Vi har tagit emot din ansökan.", ["4"] = "Our newsletter" });

        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);

        Assert.True(r.Ok);
        Assert.Equal(["1", "3"], r.New.Select(m => m.MessageId));
        Assert.DoesNotContain("2", source.BodiesRead);   // a personal email isn't even opened
        Assert.DoesNotContain("5", source.BodiesRead);   // nor my own

        var interview = r.New[0];
        Assert.Equal(MailKind.Interview, interview.Kind);
        Assert.Equal("e", interview.AdId);
        Assert.Equal("summary for Developer at Ericsson AB", interview.Summary);

        // They got my application to Volvo, so it moves from Saved to Applied.
        Assert.Equal(Mark.Applied, _ads.Find("v")!.Mark);
        Assert.Equal(Now, _mails.LastCheck);
    }

    [Fact]
    public async Task A_rejection_moves_the_job_to_Rejected_only_when_sure()
    {
        _ads.AddNew([Ad("e2", "Ericsson AB")], Now);
        _ads.SetMark("e2", Mark.Applied, Now);
        var source = new FakeSource([H("r1", "no-reply@ericsson.com", "Your application")],
            new() { ["r1"] = "Unfortunately we have decided to move forward with other candidates." });

        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);

        // Two Ericsson jobs and no role named: it's linked as a guess, and nothing moves.
        var m = Assert.Single(_mails.All());
        Assert.False(m.Sure);
        Assert.Equal(Mark.Applied, _ads.Find("e")!.Mark);
        Assert.Equal(Mark.Applied, _ads.Find("e2")!.Mark);

        // I say which job it was: now it moves.
        _mails.Link(m.Id, "e2", "you linked it");
        JobStatus.Sync(_ads, _mails, "e2", Now);
        Assert.Equal(Mark.Rejected, _ads.Find("e2")!.Mark);
    }

    [Fact]
    public async Task A_sure_rejection_moves_the_job_by_itself()
    {
        var source = new FakeSource([H("r2", "no-reply@teamtailor.com", "Din ansökan", name: "Volvo Cars")],
            new() { ["r2"] = "Tyvärr har vi valt att gå vidare med andra kandidater." });

        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);

        Assert.Equal(Mark.Rejected, _ads.Find("v")!.Mark);
    }

    [Fact]
    public void A_job_I_rejected_by_hand_stays_rejected()
    {
        _ads.SetMark("e", Mark.Rejected, Now);
        JobStatus.Sync(_ads, _mails, "e", Now);
        Assert.Equal(Mark.Rejected, _ads.Find("e")!.Mark);
        JobStatus.Sync(_ads, _mails, "e", Now, undo: true);
        Assert.Equal(Mark.Applied, _ads.Find("e")!.Mark);
    }

    [Fact]
    public async Task Jobs_in_an_alert_go_in_the_list_and_the_email_doesn_t()
    {
        var settings = new Settings { MinPoints = 5, ShortAd = 5 };
        var alert = H("a", "jobs-listings@linkedin.com", "Nya jobb", bulk: true);
        const string body = "Backend Developer\nNew AB\nSverige\nSe jobb: https://www.linkedin.com/comm/jobs/view/4400000001/?x\n\nEkonom\nNew AB\nSverige\nSe jobb: https://www.linkedin.com/comm/jobs/view/4400000002/?x";
        var source = new FakeSource([alert], new() { ["a"] = body });

        var r = await MailWatcher.CheckAsync(settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);
        var again = await MailWatcher.CheckAsync(settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);

        Assert.Equal((1, 0), (r.Jobs, again.Jobs)); // the economist isn't a tech job
        Assert.Empty(r.New);
        Assert.Equal("Backend Developer", _ads.Find("linkedin-4400000001")!.Headline);
        Assert.Equal(["a"], source.BodiesRead);
    }

    [Fact]
    public async Task An_alert_that_needs_the_AI_waits_until_it_s_on()
    {
        var settings = new Settings { MinPoints = 5, ShortAd = 5 };
        var source = new FakeSource([H("a", "alert@indeed.com", "2 new jobs")], new() { ["a"] = "Backend Developer - New AB - Sverige https://se.indeed.com/1" });
        const string answer = """{"jobs": [{"title": "Backend Developer", "company": "New AB", "place": "Sverige", "link": 1}]}""";

        var off = await MailWatcher.CheckAsync(settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);
        var on = await MailWatcher.CheckAsync(settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now, ask: _ => Task.FromResult(answer));

        Assert.Equal((true, 0, 1), (off.Ok, off.Jobs, on.Jobs));
    }

    [Fact]
    public async Task Doesn_t_read_the_same_email_twice()
    {
        var source = new FakeSource([H("1", "hr@ericsson.com", "Intervju"), H("4", "x@teamtailor.com", "Hej")],
            new() { ["1"] = "Boka en tid.", ["4"] = "newsletter" });
        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now);
        source.BodiesRead.Clear();

        var again = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new FakeSorter(), Now.AddHours(1));

        Assert.Empty(again.New);
        Assert.Empty(source.BodiesRead);
        Assert.Single(_mails.All());
    }

    [Fact]
    public async Task A_mail_problem_comes_back_as_a_message()
    {
        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, new FakeSource([], []) { Fail = true }, new FakeSorter(), Now);
        Assert.False(r.Ok);
        Assert.Contains("Keychain", r.Problem);
        Assert.Null(_mails.LastCheck);
    }

    [Fact]
    public void Store_keeps_my_changes()
    {
        var h = H("x", "hr@ericsson.com", "Hej");
        var id = _mails.Add(h, "body", null, new MailSort(MailKind.Other, "s"), Now);

        Assert.True(_mails.Link(id, "e", "you linked it"));
        Assert.True(_mails.SetKind(id, MailKind.Test));
        Assert.True(_mails.SaveDraft(id, "Hej Anna"));
        Assert.Equal(1, _mails.CountOpen());
        Assert.True(_mails.SetDone(id, true));

        var m = _mails.Find(id)!;
        Assert.Equal(("e", MailKind.Test, "Hej Anna", true), (m.AdId, m.Kind, m.Draft, m.Done));
        Assert.Equal(0, _mails.CountOpen());
        Assert.Equal(id, _mails.NewestByAd()["e"].Id);
        Assert.False(_mails.SetDone(999, true));
    }

    [Fact]
    public void A_deleted_email_doesn_t_come_back()
    {
        var h = H("<gone@x>", "hr@ericsson.com", "Intervju");
        var id = _mails.Add(h, "Boka en tid.", null, new MailSort(MailKind.Interview, "s"), Now);

        Assert.True(_mails.Delete(id));
        Assert.Null(_mails.Find(id));
        Assert.True(_mails.Known("<gone@x>"));
        Assert.False(_mails.Delete(id));
    }

    [Fact]
    public void Skipped_emails_leave_only_a_fingerprint()
    {
        _mails.Skip("<private-id@icloud.com>");
        Assert.True(_mails.Known("<private-id@icloud.com>"));
        Assert.False(_mails.Known("<other@icloud.com>"));
        Assert.Empty(_mails.All());
    }

    [Fact]
    public void Plain_text_comes_from_html_when_there_is_no_text_part()
    {
        var t = MailText.Plain(null, "<html><head><style>p{}</style></head><body><p>Hej Abdalla,</p><p>Boka&nbsp;en tid <a href='x'>här</a>.</p></body></html>");
        Assert.Equal("Hej Abdalla,\nBoka en tid här.", t);
    }
}
