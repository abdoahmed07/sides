using Inbox.Core;

namespace Inbox.Tests;

public class StoreTests
{
    static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

    static Email Mail(uint uid, string subject, string body = "Hello", string from = "anna@firm.se",
        string folder = "INBOX", List<string>? attachments = null, string? name = null) =>
        new(folder, 1, uid, $"m{uid}@test", name, from, ["me@test.se"], subject, Now.AddHours(-uid), false, body, attachments ?? []);

    [Fact]
    public void Adds_once_and_finds_it_again()
    {
        using var db = Db.Memory();
        var id = db.Add(Mail(1, "Lunch?", "Shall we eat at noon?", attachments: ["menu.pdf"]), FolderKind.Inbox);
        Assert.True(id > 0);
        Assert.Equal(0, db.Add(Mail(1, "Lunch?"), FolderKind.Inbox));

        var m = db.Find(id)!;
        Assert.Equal("Lunch?", m.Row.Subject);
        Assert.Equal("Shall we eat at noon?", m.Body);
        Assert.Equal(["menu.pdf"], m.Attachments);
        Assert.True(m.Row.HasAttachments);
        Assert.Null(m.Row.Important);
        Assert.Equal(1, db.Counts().Unsorted);
    }

    [Fact]
    public void Search_matches_word_starts_accents_and_phrases()
    {
        using var db = Db.Memory();
        db.Add(Mail(1, "Interview on Friday", "We would like to meet you."), FolderKind.Inbox);
        db.Add(Mail(2, "Din lönespecifikation", "Lön för november finns nu."), FolderKind.Inbox);
        db.Add(Mail(3, "Receipt", "Your order of red shoes has shipped.", folder: "orders", attachments: ["kvitto.pdf"]), FolderKind.Other);

        Assert.Equal("Interview on Friday", Assert.Single(db.Search("inter")).Subject);
        Assert.Equal("Din lönespecifikation", Assert.Single(db.Search("lon")).Subject);
        Assert.Equal("Din lönespecifikation", Assert.Single(db.Search("LÖN november")).Subject);
        Assert.Single(db.Search("\"red shoes\""));
        Assert.Empty(db.Search("\"shoes red\""));
        Assert.Single(db.Search("kvitto"));
        Assert.Equal(3, db.Search("anna").Count); // the sender is searchable too
    }

    [Fact]
    public void Search_marks_the_hits_in_the_snippet()
    {
        using var db = Db.Memory();
        db.Add(Mail(1, "Hi", "The train ticket to Stockholm is attached."), FolderKind.Inbox);
        var hit = Assert.Single(db.Search("ticket"));
        Assert.Contains("\u0001ticket\u0002", hit.Snippet);
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("AND OR NOT")]
    [InlineData("a* (b) c:d -e ^f")]
    [InlineData("   ")]
    public void Odd_searches_never_break(string q)
    {
        using var db = Db.Memory();
        db.Add(Mail(1, "Hi", "Anything"), FolderKind.Inbox);
        db.Search(q); // no exception
    }

    [Fact]
    public void Match_query_keeps_only_words()
    {
        Assert.Equal("\"red\"* \"shoes\"*", InboxStore.MatchQuery("red, shoes!"));
        Assert.Equal("\"red shoes\" \"size\"*", InboxStore.MatchQuery("\"red shoes\" size"));
        Assert.Null(InboxStore.MatchQuery("*** ()"));
    }

    [Fact]
    public void Subject_hits_rank_above_body_hits()
    {
        using var db = Db.Memory();
        db.Add(Mail(1, "Weekly news", "Also a word about the invoice at the end of a long text."), FolderKind.Inbox);
        db.Add(Mail(2, "Invoice 1043", "See attached."), FolderKind.Inbox);
        Assert.Equal("Invoice 1043", db.Search("invoice")[0].Subject);
        Assert.Equal("Weekly news", db.Search("invoice", newestFirst: true)[0].Subject);
    }

    [Fact]
    public void My_mark_beats_the_sender_rule_which_beats_the_sorting()
    {
        using var db = Db.Memory();
        var a = db.Add(Mail(1, "One", from: "shop@store.se"), FolderKind.Inbox);
        var b = db.Add(Mail(2, "Two", from: "shop@store.se"), FolderKind.Inbox);
        db.SetSorted(a, true, "ai", "orders", null);
        db.SetSorted(b, true, "ai", "orders", null);
        Assert.Equal(2, db.Counts().Important);

        db.SetSender("SHOP@store.se", false);
        Assert.Equal(0, db.Counts().Important);
        Assert.Empty(db.List(onlyImportant: true));

        db.SetMark(a, true);
        Assert.Equal("One", Assert.Single(db.List(onlyImportant: true)).Subject);

        db.SetSender("shop@store.se", null);
        db.SetMark(a, null);
        Assert.Equal(2, db.List(onlyImportant: true).Count);
    }

    [Fact]
    public void Only_important_search_skips_other_folders()
    {
        using var db = Db.Memory();
        var a = db.Add(Mail(1, "Meeting notes"), FolderKind.Inbox);
        db.Add(Mail(2, "Meeting invite", folder: "Sent Messages"), FolderKind.Sent);
        db.SetSorted(a, true, "ai", "work", null);
        Assert.Equal(2, db.Search("meeting").Count);
        Assert.Equal("Meeting notes", Assert.Single(db.Search("meeting", onlyImportant: true)).Subject);
    }

    [Fact]
    public void Sent_mail_remembers_who_I_wrote_to()
    {
        using var db = Db.Memory();
        db.Add(new Email("Sent Messages", 1, 1, "s1@test", null, "me@test.se", ["Boss@Work.se", "hr@work.se"],
            "Hi", Now, false, "", []), FolderKind.Sent);
        Assert.True(db.WroteTo("boss@work.se"));
        Assert.True(db.WroteTo("HR@work.se"));
        Assert.False(db.WroteTo("someone@else.se"));
    }

    [Fact]
    public void A_renumbered_folder_starts_over()
    {
        using var db = Db.Memory();
        db.Add(Mail(5, "Old"), FolderKind.Inbox);
        db.SetLastUid("INBOX", 1, 5);
        Assert.Equal(5u, db.LastUid("INBOX", 1));
        Assert.Equal(0u, db.LastUid("INBOX", 2));
        Assert.Equal(0, db.Counts().All);
        Assert.Empty(db.Search("old"));
    }

    [Fact]
    public void Lists_by_category_newest_first()
    {
        using var db = Db.Memory();
        var a = db.Add(Mail(1, "Newer"), FolderKind.Inbox);
        var b = db.Add(Mail(2, "Older"), FolderKind.Inbox);
        var c = db.Add(Mail(3, "Oldest"), FolderKind.Inbox);
        db.SetSorted(a, false, "ai", "ads", null);
        db.SetSorted(b, false, "ai", "news", null);
        db.SetSorted(c, false, "ai", "ads", null);
        Assert.Equal(["Newer", "Older", "Oldest"], db.List(false).Select(r => r.Subject));
        Assert.Equal(["Newer", "Oldest"], db.List(false, "ads").Select(r => r.Subject));
        Assert.Equal(["ads", "news"], db.Categories());
    }
}
