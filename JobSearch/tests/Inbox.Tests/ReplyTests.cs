using Inbox.Core;

namespace Inbox.Tests;

public class ReplyTests
{
    static MailFull Mail(string subject, string body = "Can you come Tuesday?", string? replyTo = null) => new(
        new MailRow(1, "INBOX", FolderKind.Inbox, "Anna Lind", "anna@firm.se", subject, new DateTime(2026, 12, 3, 9, 30, 0),
            false, false, true, "ai", "work", null, null, null, false),
        "m@x", ["me@test.se"], body, [], replyTo);

    [Theory]
    [InlineData("Interview", "Re: Interview")]
    [InlineData("Re: Interview", "Re: Interview")]
    [InlineData("SV: Re: Interview", "Re: Interview")]
    [InlineData("Sv:Intervju", "Re: Intervju")]
    public void Subjects_get_one_re(string subject, string expected) => Assert.Equal(expected, Replies.Subject(subject));

    [Fact]
    public void The_draft_quotes_their_email_and_goes_to_reply_to()
    {
        var d = Replies.Draft(Mail("Interview", replyTo: "hr@firm.se"), "  Hi Anna,\n\nTuesday works.\n\nAbdalla  ");
        Assert.Equal("hr@firm.se", d.To);
        Assert.StartsWith("Hi Anna,\n\nTuesday works.\n\nAbdalla\n\nOn 3 Dec 2026 at 09:30, Anna Lind <anna@firm.se> wrote:", d.Body);
        Assert.EndsWith("> Can you come Tuesday?", d.Body);
        Assert.Equal("anna@firm.se", Replies.Draft(Mail("Hi"), "x").To);
    }

    [Fact]
    public void The_prompt_has_my_note_and_never_lets_it_invent()
    {
        var p = Replies.Prompt(Mail("Interview"), "Abdalla Nasreldin", "", "yes, 10 works");
        Assert.Contains("What I want to say: yes, 10 works", p);
        Assert.Contains("Never make up facts", p);
        Assert.Contains("End with my name: Abdalla Nasreldin", p);
        Assert.Contains("Can you come Tuesday?", p);
        Assert.Contains("[which day suits me]", Replies.Prompt(Mail("Interview"), "A", "", null));
    }
}
