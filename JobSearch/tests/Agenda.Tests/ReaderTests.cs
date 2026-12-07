using Agenda.Core;

namespace Agenda.Tests;

public class ReaderTests
{
    [Fact]
    public async Task Several_pictures_are_read_one_at_a_time_and_put_together()
    {
        var reader = new FakeReader();
        var now = new DateTime(2027, 3, 1, 9, 0, 0);
        var found = await reader.ReadEachAsync("note", [[1], [2], [1]], now);
        Assert.Equal([("note", 1), ("note", 1), ("note", 1)], reader.Calls);
        // The dentist is in all three pictures but is kept once; the exam is only in the second.
        Assert.Equal(["Dentist", "Exam"], found.Select(d => d.Title));
    }

    static readonly DateTime Now = new(2026, 12, 3, 9, 0, 0); // a Thursday

    [Fact]
    public void Reads_timed_and_all_day_events()
    {
        var list = OllamaEventReader.Read("""
            {"events": [
              {"title": "Tandläkare", "date": "2026-12-04", "start": "14:30", "end": null, "allDay": false, "location": "Mölndal", "notes": null},
              {"title": "Deadline", "date": "2026-12-10", "start": null, "end": null, "allDay": true},
              {"title": "Train", "date": "2026-12-06", "start": "8.15", "end": "11.40"}
            ]}
            """, Now);
        Assert.Equal(3, list.Count);
        Assert.Equal(new EventDraft("Tandläkare", new(2026, 12, 4, 14, 30, 0), new(2026, 12, 4, 15, 30, 0), false, "Mölndal", null), list[0]);
        Assert.True(list[1].AllDay);
        Assert.Equal(new DateTime(2026, 12, 10), list[1].Start);
        Assert.Equal((new DateTime(2026, 12, 6, 8, 15, 0), new DateTime(2026, 12, 6, 11, 40, 0)), (list[2].Start, list[2].End));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"events": "none"}""")]
    [InlineData("""{"events": [{"title": "No date"}, {"title": "Bad", "date": "fredag"}, {"date": "2026-12-04"}]}""")]
    public void Leaves_out_what_it_can_not_use(string json) => Assert.Empty(OllamaEventReader.Read(json, Now));

    [Fact]
    public void The_prompt_spells_out_the_next_days()
    {
        var p = OllamaEventReader.Prompt("Dentist on Saturday", 0, Now);
        Assert.Contains("Today is Thursday 3 December 2026 = 2026-12-03", p);
        Assert.Contains("Saturday 5 December 2026 = 2026-12-05", p);
        Assert.Contains("Thursday 17 December 2026 = 2026-12-17", p);
        Assert.Contains("Dentist on Saturday", p);
        Assert.Contains("the text below", p);
        Assert.Contains("the picture and the text below", OllamaEventReader.Prompt("hi", 1, Now));
    }

    [Fact]
    public void An_expiry_date_keeps_only_what_runs_out_and_when()
    {
        var list = OllamaEventReader.Read("""
            {"events": [{"title": "Pass 12345678 går ut", "date": "2031-03-12", "start": "10:00", "allDay": false, "expires": true,
              "location": "Polisen", "notes": "Personnummer 20050101-1234"}]}
            """, Now);
        var d = Assert.Single(list);
        Assert.Equal(new EventDraft("Pass går ut", new(2031, 3, 12), new(2031, 3, 12), true, null, null, Expires: true), d);
    }

    [Fact]
    public void The_prompt_asks_for_expiry_dates_without_numbers()
    {
        var p = OllamaEventReader.Prompt(null, 1, Now);
        Assert.Contains("Giltig t.o.m.", p);
        Assert.Contains("Never copy ID numbers", p);
    }
}
