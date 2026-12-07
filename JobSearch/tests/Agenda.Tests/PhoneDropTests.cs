using Agenda.Core;

namespace Agenda.Tests;

public class PhoneDropTests
{
    static readonly DateTime Now = new(2026, 12, 3, 9, 0, 0);
    static readonly AgendaSettings Settings = new() { User = "me@icloud.com", DefaultCalendar = "Home" };

    [Theory]
    [InlineData("cal", true)]
    [InlineData("Cal: dentist", true)]
    [InlineData("Fwd: kalender", true)]
    [InlineData("dentist cal", true)]
    [InlineData("calls tomorrow", false)]
    [InlineData("Calendar invite", true)]
    [InlineData("Lunch", false)]
    public void Knows_which_subjects_are_for_the_calendar(string subject, bool yes) =>
        Assert.Equal(yes, PhoneDrop.IsForCalendar(subject, Settings.MailWords));

    [Fact]
    public void Reads_the_subject_without_the_word_and_drops_the_iPhone_line()
    {
        var m = new PhoneMail("1", "cal dentist", "Friday at 14:30\n\nSkickat från min iPhone", [], Now);
        Assert.Equal("dentist\nFriday at 14:30", PhoneDrop.TextOf(m, Settings.MailWords));
    }

    [Fact]
    public void Adds_what_it_finds_once_and_logs_it()
    {
        using var store = new AgendaStore("Data Source=:memory:");
        var mail = new FakePhoneMail();
        mail.Mails.Add(new("a", "cal", "Dentist", [], Now.AddMinutes(-5)));
        mail.Mails.Add(new("b", "Lunch", "Dentist", [], Now.AddMinutes(-5)));
        mail.Mails.Add(new("c", "cal", "nothing here", [], Now.AddMinutes(-5)));
        var cal = new FakeCalendar();

        var first = PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now).Result;
        var added = Assert.Single(first.Added);
        Assert.Equal(("Dentist", "home"), (added.Title, added.CalendarId)); // the calendar from settings
        Assert.Contains(first.Notes, n => n.Contains("Found no date"));
        Assert.Equal("phone", Assert.Single(store.Recent()).Source);

        var again = PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now.AddMinutes(2)).Result;
        Assert.Empty(again.Added);
        Assert.Single(cal.Events);
    }

    [Fact]
    public void When_the_AI_is_down_it_tries_the_email_again_later()
    {
        using var store = new AgendaStore("Data Source=:memory:");
        var mail = new FakePhoneMail();
        mail.Mails.Add(new("a", "cal", "Dentist", [], Now));
        var cal = new FakeCalendar();
        var reader = new FakeReader { Down = true };

        var r = PhoneDrop.RunAsync(Settings, store, mail, reader, cal, Now).Result;
        Assert.Empty(r.Added);
        Assert.False(store.Handled("a"));

        reader.Down = false;
        Assert.Single(PhoneDrop.RunAsync(Settings, store, mail, reader, cal, Now.AddMinutes(2)).Result.Added);
    }

    [Fact]
    public void When_iCloud_fails_halfway_it_does_not_add_the_same_event_twice()
    {
        using var store = new AgendaStore("Data Source=:memory:");
        var mail = new FakePhoneMail();
        mail.Mails.Add(new("a", "cal", "", [[2]], Now)); // dentist and exam
        var cal = new FakeCalendar { FailAt = 1 };

        var r = PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now).Result;
        Assert.Single(r.Added);
        Assert.Contains(r.Notes, n => n.Contains("Added 1 of 2"));

        cal.FailAt = null;
        Assert.Empty(PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now.AddMinutes(2)).Result.Added);
        Assert.Single(cal.Events);
    }

    [Fact]
    public void When_iCloud_fails_first_it_tries_the_email_again_later()
    {
        using var store = new AgendaStore("Data Source=:memory:");
        var mail = new FakePhoneMail();
        mail.Mails.Add(new("a", "cal", "Dentist", [], Now));
        var cal = new FakeCalendar { FailAt = 0 };

        Assert.Empty(PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now).Result.Added);
        Assert.False(store.Handled("a"));
        cal.FailAt = null;
        Assert.Single(PhoneDrop.RunAsync(Settings, store, mail, new FakeReader(), cal, Now.AddMinutes(2)).Result.Added);
    }

    [Theory]
    [InlineData("icloud.com; dkim=pass header.d=icloud.com; dmarc=pass header.from=icloud.com", false)]
    [InlineData("mx.icloud.com; spf=fail smtp.mailfrom=icloud.com; dmarc=fail (p=quarantine) header.from=icloud.com", true)]
    [InlineData("mx.icloud.com; DMARC = FAIL header.from=icloud.com", true)]
    [InlineData("mx.icloud.com; dmarc=failsafe", false)]
    public void A_faked_sender_is_caught_by_the_DMARC_result(string header, bool faked)
    {
        Assert.Equal(faked, PhoneDrop.FailedDmarc([header]));
        Assert.False(PhoneDrop.FailedDmarc([]));
    }

    [Fact]
    public async Task The_last_used_calendar_wins()
    {
        using var store = new AgendaStore("Data Source=:memory:");
        var cal = new FakeCalendar();
        Assert.Equal("home", await PhoneDrop.DefaultCalendarAsync(Settings, store, cal));
        store.LastCalendar = "work";
        Assert.Equal("work", await PhoneDrop.DefaultCalendarAsync(Settings, store, cal));
        Assert.Equal("work", await PhoneDrop.DefaultCalendarAsync(new AgendaSettings(), new AgendaStore("Data Source=:memory:"), cal));
    }
}
