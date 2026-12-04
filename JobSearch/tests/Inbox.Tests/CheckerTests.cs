using Inbox.Core;

namespace Inbox.Tests;

public class CheckerTests
{
    static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);
    static readonly InboxSettings Settings = new() { MailUser = "me@test.se", SearchDaysBack = 365, SortDaysBack = 30 };

    [Fact]
    public async Task First_check_reads_everything_and_sorts_only_the_recent_inbox_with_the_ai()
    {
        var src = new FakeSource();
        src.Add("Sent Messages", "me@test.se", "Hi boss", Now.AddDays(-90), to: ["boss@work.se"]);
        src.Add("INBOX", "boss@work.se", "Quick question", Now.AddDays(-1));
        src.Add("INBOX", "shop@store.se", "Big sale", Now.AddDays(-2), bulk: true);
        src.Add("INBOX", "client@firm.se", "Meeting on Monday", Now.AddDays(-3));
        src.Add("INBOX", "old@firm.se", "Meeting long ago", Now.AddDays(-100));
        src.Add("INBOX", "ancient@firm.se", "Too old to keep", Now.AddDays(-400));
        src.Add("orders", "shop@store.se", "Your receipt", Now.AddDays(-50));
        var ai = new FakeAi();
        using var db = Db.Memory();

        var result = await Checker.RunAsync(Settings, db, src, ai, Now);

        Assert.True(result.Ok);
        Assert.Equal(6, result.Read);           // not the one older than a year
        Assert.Equal(4, result.Sorted);          // the inbox ones
        Assert.Equal(["Quick question", "Big sale", "Meeting on Monday"], ai.Asked);
        Assert.Equal(Now, db.LastCheck);

        var important = db.List(onlyImportant: true).Select(r => r.Subject).ToList();
        // The boss gets in because I've written to them, even though the AI said no.
        Assert.Equal(["Quick question", "Meeting on Monday"], important);
        var old = Assert.Single(db.Search("long ago"));
        Assert.Equal("rules", old.JudgedBy);
        Assert.False(old.IsImportant);
        Assert.Single(db.Search("receipt"));
    }

    [Fact]
    public async Task Next_check_only_downloads_new_mail()
    {
        var src = new FakeSource();
        src.Add("INBOX", "a@firm.se", "One", Now.AddDays(-1));
        src.Add("orders", "shop@store.se", "Receipt", Now.AddDays(-1));
        using var db = Db.Memory();
        await Checker.RunAsync(Settings, db, src, new FakeAi(), Now);
        var before = src.Fetched;

        src.Add("INBOX", "b@firm.se", "Two", Now);
        var result = await Checker.RunAsync(Settings, db, src, new FakeAi(), Now.AddMinutes(15));

        Assert.Equal(1, result.Read);
        Assert.Equal(before + 1, src.Fetched);
        Assert.Equal(2, db.Counts().All);
    }

    [Fact]
    public async Task Never_important_senders_and_my_own_mail_skip_the_ai()
    {
        var src = new FakeSource();
        src.Add("INBOX", "news@paper.se", "Meeting the editors", Now.AddDays(-1));
        src.Add("INBOX", "me@test.se", "Note to self", Now.AddDays(-1));
        var ai = new FakeAi();
        using var db = Db.Memory();
        db.SetSender("news@paper.se", false);

        await Checker.RunAsync(Settings, db, src, ai, Now);

        Assert.Empty(ai.Asked);
        Assert.Equal(0, db.Counts().Unsorted);
        Assert.Equal(0, db.Counts().Important);
    }

    [Fact]
    public async Task When_the_ai_is_down_it_says_so_and_sorts_later()
    {
        var src = new FakeSource();
        src.Add("INBOX", "a@firm.se", "Meeting", Now.AddDays(-1));
        var ai = new FakeAi { Down = true };
        using var db = Db.Memory();

        var result = await Checker.RunAsync(Settings, db, src, ai, Now);
        Assert.False(result.Ok);
        Assert.Contains("Ollama", result.Problem);
        Assert.Equal(1, db.Counts().Unsorted);
        Assert.Null(db.LastCheck);
        Assert.Single(db.Search("meeting")); // still searchable

        ai.Down = false;
        result = await Checker.RunAsync(Settings, db, src, ai, Now);
        Assert.True(result.Ok);
        Assert.Equal(1, db.Counts().Important);
    }

    [Fact]
    public async Task Reports_progress_and_ends_with_no_problem()
    {
        var src = new FakeSource();
        src.Add("INBOX", "a@firm.se", "Hello", Now);
        var status = new CheckStatus();
        using var db = Db.Memory();
        var result = await Checker.RunAsync(Settings, db, src, new FakeAi(), Now, status);
        status.Finish(result.Problem);
        var snap = System.Text.Json.JsonSerializer.Serialize(status.Snapshot());
        Assert.Contains("\"running\":false", snap);
        Assert.Contains("\"problem\":null", snap);
    }
}

public class SorterTests
{
    [Fact]
    public void Reads_the_ai_answer()
    {
        var s = OllamaMailAi.Read("""{"important": true, "category": "School", "summary": "Exam moved to Friday."}""")!;
        Assert.True(s.Important);
        Assert.Equal("school", s.Category);
        Assert.Equal("Exam moved to Friday.", s.Summary);
    }

    [Theory]
    [InlineData("""{"category": "ads"}""")]
    [InlineData("""{"important": "yes"}""")]
    [InlineData("not json")]
    public void Rejects_answers_without_a_clear_yes_or_no(string json) => Assert.Null(OllamaMailAi.Read(json));

    [Fact]
    public void Unknown_categories_become_other() =>
        Assert.Equal("other", OllamaMailAi.Read("""{"important": false, "category": "spam"}""")!.Category);

    [Fact]
    public void The_prompt_has_the_email_and_what_I_know()
    {
        var row = new MailRow(1, "INBOX", FolderKind.Inbox, "Anna", "anna@firm.se", "Lunch", DateTime.Now,
            true, false, null, null, null, null, null, null, false);
        var p = OllamaMailAi.Prompt(new MailFull(row, "m@x", [], new string('x', 3000), ["a.pdf"]), wroteTo: true, "I study.");
        Assert.Contains("Anna <anna@firm.se>", p);
        Assert.Contains("I have written to this address before.", p);
        Assert.Contains("unsubscribe", p);
        Assert.Contains("About me: I study.", p);
        Assert.Contains("a.pdf", p);
        Assert.DoesNotContain(new string('x', 1600), p);
    }
}
