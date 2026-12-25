using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Jarvis.Core;

namespace Jarvis.Tests;

public class StudyPlanTests
{
    // Friday 25 December, in the morning.
    static readonly DateTime Now = new(2026, 12, 25, 8, 0, 0);
    static StudyExam Exam(string key, int day, int level = 0, int hour = 9, params string[] parts) =>
        new(key, key, new(2027, 1, day, hour, 0, 0), new(2027, 1, day, hour + 5, 0, 0), level, parts);
    static List<StudyBlock> Make(StudyHabits h, StudyExam[] exams, List<Agenda.Core.EventItem>? events = null, List<StudyBlock>? before = null, DateTime? now = null) =>
        StudyPlan.Make(now ?? Now, new(2027, 1, 20), h, exams, events ?? [], before ?? []);

    [Fact]
    public void Fills_the_days_until_the_exam_and_leaves_the_free_ones()
    {
        var plan = Make(new() { Best = DayPart.Evening, Block = 45, Hours = 2, Off = [DayOfWeek.Friday] }, [Exam("X1234Y", 14)]);
        Assert.All(plan, b => Assert.True(b.Day < new DateOnly(2027, 1, 14)));
        Assert.DoesNotContain(plan, b => b.Day.DayOfWeek == DayOfWeek.Friday);
        Assert.All(plan.GroupBy(b => b.Day), d => Assert.InRange(d.Sum(b => b.Minutes), 45, 135));
        Assert.All(plan, b => Assert.True(b.Start.Hour >= 18 && b.End.TimeOfDay <= new TimeSpan(22, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 26, 18, 0, 0), plan[0].Start);
        Assert.Equal(new DateTime(2026, 12, 26, 19, 0, 0), plan[1].Start); // 45 minutes and a break
        // First all of it, then practice, then whole exams, and nothing new the day before.
        Assert.Equal(["learn", "practice", "exam", "repeat"], plan.Select(b => b.Kind).Distinct());
        Assert.All(plan.Where(b => b.Day == new DateOnly(2027, 1, 13)), b => Assert.Equal("repeat", b.Kind));
    }

    [Fact]
    public void Goes_around_what_is_in_the_calendar()
    {
        var cal = new FakeCalendar();
        cal.Put("Dinner", new(2026, 12, 25, 18, 30, 0), 2);
        cal.Put("Holiday", new(2026, 12, 25), allDay: true);
        var today = Make(new() { Best = DayPart.Evening, Hours = 2 }, [Exam("A", 14)], cal.Events).Where(b => b.Day == new DateOnly(2026, 12, 25)).ToList();
        Assert.Equal(["13:00", "14:00", "20:45"], today.Select(b => $"{b.Start:HH:mm}")); // what doesn't fit in the evening goes in the afternoon
    }

    [Fact]
    public void Shares_the_time_by_how_much_is_left_and_how_soon_it_is()
    {
        var plan = Make(new() { Hours = 3 }, [Exam("Soon", 11), Exam("Later", 16)]);
        var before = plan.Where(b => b.Day < new DateOnly(2027, 1, 10)).ToList();
        Assert.InRange(before.Count(b => b.Exam == "Soon"), before.Count(b => b.Exam == "Later") + 1, before.Count * 3 / 4);
        Assert.All(plan.Where(b => b.Day == new DateOnly(2027, 1, 10)), b => Assert.Equal("Soon", b.Exam));
        Assert.DoesNotContain(plan, b => b.Day == new DateOnly(2027, 1, 11)); // the next one is five days away
        Assert.Contains(plan, b => b.Day == new DateOnly(2027, 1, 12) && b.Exam == "Later");
        // Knowing most of it already means less of the time.
        var known = Make(new() { Hours = 3 }, [Exam("Soon", 14, level: 2), Exam("Later", 14)]);
        Assert.True(known.Count(b => b.Exam == "Soon") * 2 < known.Count(b => b.Exam == "Later"));
    }

    [Fact]
    public void Two_exams_in_a_row_leave_the_evening_between_them()
    {
        var plan = Make(new() { Hours = 4 }, [Exam("Mon", 11), Exam("Tue", 12)]);
        var between = plan.Where(b => b.Day == new DateOnly(2027, 1, 11)).ToList();
        Assert.All(between, b => Assert.Equal(("Tue", "repeat"), (b.Exam, b.Kind)));
        Assert.All(between, b => Assert.True(b.Start >= new DateTime(2027, 1, 11, 16, 0, 0))); // two hours after the first one
        Assert.InRange(between.Count, 1, 3);
        // One that's written down as the whole day isn't over until the evening.
        var whole = Exam("Mon", 11) with { Start = new(2027, 1, 11), End = new(2027, 1, 11, 23, 59, 0) };
        Assert.All(Make(new() { Hours = 4 }, [whole, Exam("Tue", 12)]).Where(b => b.Day == new DateOnly(2027, 1, 11)), b => Assert.True(b.Start.Hour >= 18));
    }

    [Fact]
    public void Goes_through_the_parts_in_order_and_what_was_missed_comes_back()
    {
        var exam = Exam("A", 14, 0, 9, "Rocks", "Minerals", "Maps");
        var plan = Make(new() { Hours = 3 }, [exam]);
        Assert.Equal(["Rocks", "Minerals", "Maps"], plan.Where(b => b.Kind == "learn").Select(b => b.Part!).Distinct());
        var count = plan.Count(b => b.Part == "Rocks" && b.Kind == "learn");
        StudyBlock Was(string state) => new(1, "A", new(2026, 12, 24, 13, 0, 0), 45, "learn", "Rocks", state);
        Assert.Equal(count, Make(new() { Hours = 3 }, [exam], before: [Was("missed"), Was("open")]).Count(b => b.Part == "Rocks" && b.Kind == "learn"));
        Assert.Equal(count - 1, Make(new() { Hours = 3 }, [exam], before: [Was("done")]).Count(b => b.Part == "Rocks" && b.Kind == "learn"));
    }

    [Fact]
    public void Learns_when_it_works_and_how_long()
    {
        List<StudyBlock> Did(int hour, params string[] states) => [.. states.Select((s, i) => new StudyBlock(i, "A", new DateTime(2026, 12, 1, hour, 0, 0).AddDays(i), 90, "learn", null, s))];
        var habits = new StudyHabits { Best = DayPart.Evening, Block = 90 };
        Assert.Equal(DayPart.Evening, StudySeen.From(habits, Did(18, "missed")).Order[0]); // one bad evening says nothing
        var seen = StudySeen.From(habits, [.. Did(18, "missed", "missed", "missed", "missed"), .. Did(9, "done", "done", "done", "done")]);
        Assert.Equal(DayPart.Morning, seen.Order[0]);
        Assert.Contains(seen.Lines, l => l.Contains("morning works better for you than the evening"));
        Assert.Equal(90, seen.Block);
        Assert.Equal(45, StudySeen.From(habits, Did(18, "half", "half", "done", "half", "half")).Block);
    }

    [Theory]
    [InlineData("2 hours", 2.0), InlineData("half an hour", .5), InlineData("en och en halv timme", 1.5), InlineData("90 min", 1.5), InlineData("2,5", 2.5), InlineData("three hours", 3.0), InlineData("lots", null), InlineData("40 hours", null)]
    public void Reads_hours(string said, double? hours) => Assert.Equal(hours, StudyWords.Hours(said));

    [Theory]
    [InlineData("2h", 2.0), InlineData("like 2hrs", 2.0), InlineData("90min", 1.5), InlineData("1 and a half hours", 1.5), InlineData("half an hr", .5), InlineData("an hr", 1.0), InlineData("1.5h", 1.5)]
    public void Reads_hours_typed_in_a_hurry(string said, double hours) => Assert.Equal(hours, StudyWords.Hours(said));

    [Theory]
    [InlineData("50%", 1), InlineData("like 10%", 0), InlineData("80 percent", 2), InlineData("barely", 0), InlineData("not that much", 0), InlineData("not a lot", 0), InlineData("inte så mycket", 0)]
    [InlineData("not all of it", 1), InlineData("a lil bit", 1), InlineData("the basics", 1), InlineData("idk", 1), InlineData("everything", 2), InlineData("pretty much all of it", 2), InlineData("hmm", null)]
    public void Reads_how_much_I_know(string said, int? level) => Assert.Equal(level, StudyWords.Level(said));

    [Theory]
    [InlineData("Yes", 2), InlineData("Almost", 1), InlineData("No", 0), InlineData("ye", 2), InlineData("yup", 2), InlineData("i knew it", 2), InlineData("almost", 1), InlineData("kinda", 1), InlineData("not quite", 1)]
    [InlineData("nah", 0), InlineData("not really", 0), InlineData("idk", 0), InlineData("i forgot", 0), InlineData("nästan", 1), InlineData("nej", 0), InlineData("whats today", null), InlineData("yoga at 5", null)]
    public void Reads_if_I_knew_it(string said, int? level) => Assert.Equal(level, StudyWords.Knew(said));

    [Fact]
    public void Asks_the_same_thing_only_once()
    {
        const string text = "[page 1]\nSlow cooling deep in the crust gives large crystals. Fast cooling at the surface gives fine grains. Quartz scratches glass.";
        List<Asked> made =
        [
            new("What is the difference between cooling in the crust and at the surface?", "Slow cooling deep in the crust gives large crystals, and fast cooling at the surface gives fine grains.", 1),
            new("Why do some rocks have larger crystals than others?", "Slow cooling deep in the crust gives large crystals. Fast cooling at the surface gives fine grains.", 1),
            new("Which mineral scratches glass?", "Quartz.", 1), // short answers can belong to many questions
        ];
        Assert.Equal([made[0], made[2]], Slides.Good(made, text, [("What is sandstone made of?", "Quartz.")]));
        Assert.Equal([made[2]], Slides.Good(made, text, [("An older question", made[1].Answer)]));

        // The same answer with "Darcy's law says that" in front is a repeat. Half of a longer answer isn't.
        const string more = "[page 2]\nDarcy's law says that the flow is the permeability times the slope of the water level. A syncline is a fold that bends downwards. An anticline is a fold that bends upwards, with the oldest layers in the middle.";
        Asked flow = new("How is the flow calculated?", "The flow is the permeability times the slope of the water level.", 2), fold = new("What is a syncline?", "A syncline is a fold that bends downwards.", 2);
        Assert.Equal([fold], Slides.Good([flow, fold], more, [("What does Darcy's law say?", "Darcy's law says that the flow is the permeability times the slope of the water level."),
            ("How do a syncline and an anticline differ?", "A syncline is a fold that bends downwards, while an anticline is a fold that bends upwards, with the oldest layers in the middle.")]));
    }

    [Fact]
    public void Reads_the_rest_in_a_hurry()
    {
        Assert.Equal((60, 45, 45), (StudyWords.Minutes("1h"), StudyWords.Minutes("45min"), StudyWords.Minutes("45m")));
        Assert.Equal((DayPart.Evening, DayPart.Afternoon), (StudyWords.Part("after work"), StudyWords.Part("after school")));
        Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], StudyWords.Days("wknds")!);
        Assert.Empty(StudyWords.Days("nah")!);
        Assert.Equal(("old exams", "questions", "notes"), (StudyWords.Way("past papers"), StudyWords.Way("flashcards"), StudyWords.Way("youtube videos")));
        Assert.Equal(["Rocks", "Minerals"], StudyWords.Parts("rocks, minerals, idk what else"));
        Assert.Empty(StudyWords.Parts("i don't know yet"));
    }

    [Fact]
    public void Reads_the_other_answers()
    {
        Assert.Equal((25, 60, null), (StudyWords.Minutes("25 minutes"), StudyWords.Minutes("an hour"), StudyWords.Minutes("no idea")));
        Assert.Equal([DayOfWeek.Friday, DayOfWeek.Sunday], StudyWords.Days("söndagar och fredagar")!);
        Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], StudyWords.Days("the weekend")!);
        Assert.Empty(StudyWords.Days("None")!);
        Assert.Null(StudyWords.Days("hmm"));
        Assert.Equal((DayPart.Evening, DayPart.Morning, null), (StudyWords.Part("kvällarna"), StudyWords.Part("early"), StudyWords.Part("It varies")));
        Assert.Equal(("old exams", "exercises", "notes", "questions"), (StudyWords.Way("Old exams"), StudyWords.Way("räkna uppgifter"), StudyWords.Way("My own notes"), StudyWords.Way("Getting questions")));
        Assert.Equal((0, 1, 2), (StudyWords.Level("Hardly anything"), StudyWords.Level("ungefär hälften"), StudyWords.Level("Most of it")));
        Assert.Equal(["Sorting", "Graphs", "Trees 2.1"], StudyWords.Parts("sorting, graphs and trees 2.1."));
    }

    [Fact]
    public void The_note_can_be_changed_by_hand()
    {
        var path = Path.GetTempFileName();
        try
        {
            var h = new StudyHabits { Best = DayPart.Evening, Block = 25, Hours = 1.5, Off = [DayOfWeek.Friday, DayOfWeek.Sunday], Helps = "old exams" };
            h.Save(path, ["Evening: 2 of 3 blocks done."]);
            Assert.Equivalent(h, StudyHabits.Load(path), strict: true);
            File.WriteAllText(path, File.ReadAllText(path).Replace("- Best time: evening", "-  best time: mornings").Replace("- A day: 1.5 hours", "- A day: 3"));
            var changed = StudyHabits.Load(path)!;
            Assert.Equal((DayPart.Morning, 3, 25), (changed.Best, changed.Hours, changed.Block));
            File.WriteAllText(path, "nothing useful");
            Assert.Equal((null, 45, 2), (StudyHabits.Load(path)!.Best, StudyHabits.Load(path)!.Block, StudyHabits.Load(path)!.Hours));
        }
        finally { File.Delete(path); }
    }
}

public class StudyTalkTests
{
    static Bench WithExam(int hour = 0)
    {
        var b = new Bench(); // Thursday 24 December 19:00
        File.WriteAllText(b.Home.Dates, """[{ "title": "Exams", "from": "2027-01-11", "to": "2027-01-16" }]""");
        if (hour == 0) b.Cal.Put("X1234Y 0009", new(2027, 1, 14), 23.98); else b.Cal.Put("X1234Y 0009", new(2027, 1, 14, hour, 0, 0), 5);
        return b;
    }

    static async Task<Heard> SetUp(Bench b)
    {
        Assert.Contains("I can see X1234Y on Thursday 14 January", (await b.Say("make a study plan")).Text);
        Assert.Contains("2 of 7", (await b.Say("Evening")).Text);
        await b.Say("45 minutes");
        await b.Say("2 hours");
        await b.Say("fridays");
        Assert.Contains("6 of 7.** How much of X1234Y", (await b.Say("Old exams")).Text);
        Assert.Contains("What's in X1234Y?", (await b.Say("Some of it")).Text);
        return await b.Say("rocks, minerals and maps");
    }

    [Theory]
    [InlineData("im done", "Well done."), InlineData("done", "Well done."), InlineData("only half", "Good that you started.")]
    public async Task Done_is_the_block_on_the_clock(string said, string answer)
    {
        using var b = WithExam();
        await SetUp(b);
        var id = (await Study(b)).GetProperty("today")[0].GetProperty("id").GetInt64();
        await b.Jarvis.BlockAsync(id, "start");
        Assert.StartsWith(answer, (await b.Say(said)).Text);
        Assert.Empty(b.Ai.Asked);
    }

    [Theory]
    [InlineData("nah"), InlineData("no"), InlineData("nope")]
    public async Task Hurried_answers_make_the_same_plan(string free)
    {
        using var b = WithExam();
        foreach (var said in new[] { "make me a study plan", "at night", "1h", "idk", free, "past papers", "like 30%" }) await b.Say(said);
        var h = await b.Say("rocks, minerals n maps, idk what else");
        Assert.StartsWith("Your plan is ready. 21 days left to X1234Y", h.Text);
        var so = StudyHabits.Load(b.Home.Study)!;
        Assert.Equal((DayPart.Evening, 60, 2, 0, "old exams"), (so.Best, so.Block, so.Hours, so.Off.Count, so.Helps));
        Assert.Empty(b.Ai.Asked);
    }

    static async Task<JsonElement> Study(Bench b) => JsonSerializer.SerializeToElement(await b.Jarvis.StudyStateAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Fact]
    public async Task Asks_seven_things_and_has_a_plan()
    {
        using var b = WithExam();
        var before = await Study(b);
        Assert.False(before.GetProperty("setUp").GetBoolean());
        Assert.Equal(("X1234Y", 21), (before.GetProperty("exam").GetProperty("name").GetString(), before.GetProperty("exam").GetProperty("days").GetInt32()));

        var h = await SetUp(b);
        Assert.StartsWith("Your plan is ready. 21 days left to X1234Y", h.Text);
        var lines = h.Card("agenda").Items!.Cast<AgendaLine>().ToList();
        Assert.Equal(("Today", "19:00", "Rocks"), (lines[0].Day, lines[1].When, lines[1].Title));
        Assert.Contains("Best time: evening", File.ReadAllText(b.Home.Study));
        Assert.Empty(b.Ai.Asked); // all of it with plain rules
        Assert.Empty(b.Cal.Added); // the plan stays out of my calendar

        var s = await Study(b);
        var today = s.GetProperty("today").EnumerateArray().ToList();
        Assert.Equal(["19:00", "20:00"], today.Select(x => x.GetProperty("time").GetString()));
        Assert.Contains("Rocks", today[0].GetProperty("first").GetString());

        // Asking again shows it, without the questions.
        Assert.StartsWith("21 days left", (await b.Say("show my study plan")).Text);
        Assert.Contains("2 blocks left today", (await b.Say("what should I study today?")).Text);
        Assert.Contains("2 study blocks, the first at 19:00", (await b.Say("what do I have today?")).Text);
    }

    [Fact]
    public async Task Without_an_exam_it_says_what_to_do()
    {
        using var b = new Bench();
        Assert.Contains("I can't see an exam", (await b.Say("make a study plan")).Text);
        Assert.False((await Study(b)).TryGetProperty("exam", out var e) && e.ValueKind != JsonValueKind.Null);
        b.Cal.Down = true;
        Assert.Equal("iCloud didn't answer.", (await b.Say("make a study plan")).Problem);
    }

    [Fact]
    public async Task A_tap_counts_and_what_did_not_happen_moves()
    {
        using var b = WithExam();
        await SetUp(b);
        var ids = (await Study(b)).GetProperty("today").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        await b.Jarvis.BlockAsync(ids[0], "start");
        b.Now = b.Now.AddMinutes(20);
        var on = (await Study(b)).GetProperty("today")[0];
        Assert.Equal(("on", 25 * 60), (on.GetProperty("state").GetString(), on.GetProperty("left").GetInt32()));
        await b.Jarvis.BlockAsync(ids[0], "done");
        Assert.Equal(.8, (await Study(b)).GetProperty("exams")[0].GetProperty("done").GetDouble());

        // It gets a new time half an hour from now, as long as there's an evening left.
        b.Now = new(2026, 12, 24, 20, 20, 0);
        Assert.Equal("New time: 20:50.", await b.Jarvis.BlockAsync(ids[1], "missed"));
        var today = (await Study(b)).GetProperty("today").EnumerateArray().ToList();
        Assert.Equal(["done", "missed", "planned"], today.Select(x => x.GetProperty("state").GetString()));
        b.Now = new(2026, 12, 24, 21, 10, 0);
        Assert.Equal("It moves to the days after.", await b.Jarvis.BlockAsync(today[2].GetProperty("id").GetInt64(), "missed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Jarvis.BlockAsync(ids[0], "dance"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Jarvis.BlockAsync(999, "done"));
    }

    [Fact]
    public async Task Shows_a_bar_for_each_day_up_to_the_exam()
    {
        using var b = WithExam();
        await SetUp(b);
        var ids = (await Study(b)).GetProperty("today").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        await b.Jarvis.BlockAsync(ids[0], "done");
        await b.Jarvis.BlockAsync(ids[1], "half");
        var s = await Study(b);
        var days = s.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(22, days.Count); // today, the exam, and all between
        Assert.Equal((67, 0, true), (days[0].GetProperty("did").GetInt32(), days[0].GetProperty("plan").GetInt32(), days[0].GetProperty("today").GetBoolean()));
        Assert.Equal((0, 0), (days[1].GetProperty("did").GetInt32(), days[1].GetProperty("plan").GetInt32())); // Friday is free
        Assert.True(days[2].GetProperty("plan").GetInt32() > 0);
        Assert.Equal("X1234Y", days[^1].GetProperty("exam").GetString());
        Assert.Equal("on Saturday 26 December at 18:00", s.GetProperty("next").GetProperty("at").GetString());
        // It starts where I began, two weeks back at most.
        b.Now = b.Now.AddDays(5);
        Assert.Equal(67, (await Study(b)).GetProperty("days")[0].GetProperty("did").GetInt32());
        b.Now = b.Now.AddDays(12);
        Assert.Equal(13 + 1 + 4, (await Study(b)).GetProperty("days").GetArrayLength());
    }

    [Fact]
    public async Task Changing_the_note_plans_today_again()
    {
        using var b = WithExam();
        await SetUp(b);
        b.Now = new(2026, 12, 26, 8, 0, 0);
        Assert.Equal("18:00", (await Study(b)).GetProperty("today")[0].GetProperty("time").GetString());
        File.WriteAllText(b.Home.Study, File.ReadAllText(b.Home.Study).Replace("Best time: evening", "Best time: morning").Replace("One block: 45", "One block: 25"));
        var first = (await Study(b)).GetProperty("today")[0];
        Assert.Equal(("09:00", 25), (first.GetProperty("time").GetString(), first.GetProperty("minutes").GetInt32()));
    }

    [Fact]
    public async Task Says_when_a_block_begins_and_when_the_time_is_up()
    {
        using var b = WithExam();
        Assert.Null(await b.Jarvis.StudyNoticeAsync()); // no plan, no notices
        await SetUp(b);
        Assert.Equal(("Time to study: Rocks", "Open your slides about Rocks. Only open them, you don't have to read."), await b.Jarvis.StudyNoticeAsync());
        Assert.Null(await b.Jarvis.StudyNoticeAsync()); // only once
        var first = (await Study(b)).GetProperty("today")[0].GetProperty("id").GetInt64();
        await b.Jarvis.BlockAsync(first, "start");
        b.Now = b.Now.AddMinutes(44);
        Assert.Null(await b.Jarvis.StudyNoticeAsync());
        b.Now = b.Now.AddMinutes(1);
        Assert.Equal("Time's up", (await b.Jarvis.StudyNoticeAsync())!.Value.Title);
        Assert.Null(await b.Jarvis.StudyNoticeAsync());
        await b.Jarvis.BlockAsync(first, "done");

        // The next one is at 20:00, but something new is in the way.
        b.Cal.Put("Call with Sara", new(2026, 12, 24, 20, 0, 0), .5);
        b.Now = new(2026, 12, 24, 19, 59, 30);
        Assert.Null(await b.Jarvis.StudyNoticeAsync());
        b.Now = new(2026, 12, 24, 20, 45, 0);
        Assert.NotNull(await b.Jarvis.StudyNoticeAsync());

        // A new day gets its plan without anyone opening the page.
        b.Now = new(2026, 12, 26, 18, 0, 0);
        Assert.NotNull(await b.Jarvis.StudyNoticeAsync());
        b.Now = new(2026, 12, 26, 19, 30, 0); // half an hour late helps nobody
        Assert.Null(await b.Jarvis.StudyNoticeAsync());
        using var store = b.Store();
        store.Paused = true;
        b.Now = new(2026, 12, 27, 18, 0, 0);
        Assert.Null(await b.Jarvis.StudyNoticeAsync());
    }

    [Fact]
    public async Task Something_new_in_my_calendar_moves_the_blocks_around_it()
    {
        using var b = WithExam();
        await SetUp(b);
        b.Cal.Put("Call with Sara", new(2026, 12, 24, 20, 0, 0), .5);
        var times = (await Study(b)).GetProperty("today").EnumerateArray().Select(x => x.GetProperty("time").GetString()!).ToList();
        Assert.DoesNotContain("20:00", times);
        Assert.Contains("20:45", times);
    }

    [Fact]
    public async Task The_next_day_is_new_and_asks_about_the_last_one()
    {
        using var b = WithExam();
        await SetUp(b);
        b.Now = new(2026, 12, 26, 8, 0, 0); // Friday was free
        var s = await Study(b);
        Assert.Equal(2, s.GetProperty("open").GetProperty("ids").GetArrayLength());
        Assert.Equal("Thursday 24 December", s.GetProperty("open").GetProperty("day").GetString());
        Assert.Equal("18:00", s.GetProperty("today")[0].GetProperty("time").GetString());
        foreach (var id in s.GetProperty("open").GetProperty("ids").EnumerateArray()) Assert.Null(await b.Jarvis.BlockAsync(id.GetInt64(), "done"));
        s = await Study(b);
        Assert.False(s.TryGetProperty("open", out var o) && o.ValueKind != JsonValueKind.Null);
        Assert.Equal(1.5, s.GetProperty("exams")[0].GetProperty("done").GetDouble());
    }

    [Fact]
    public async Task The_exam_gets_its_time_from_the_calendar()
    {
        using var b = WithExam();
        await SetUp(b);
        b.Cal.Events[0] = b.Cal.Events[0] with { Start = new(2027, 1, 13, 9, 0, 0), End = new(2027, 1, 13, 14, 0, 0) };
        b.Now = b.Now.AddDays(2);
        var e = (await Study(b)).GetProperty("exams")[0];
        Assert.Equal(("Wednesday 13 January", "09:00"), (e.GetProperty("day").GetString(), e.GetProperty("time").GetString()));
        // After it there's nothing left to plan.
        b.Now = new(2027, 1, 20, 9, 0, 0);
        Assert.Equal(0, (await Study(b)).GetProperty("exams").GetArrayLength());
    }

    [Fact]
    public async Task I_cant_start_gives_one_tiny_step_and_ten_minutes()
    {
        using var b = WithExam();
        await SetUp(b);
        var h = await b.Say("I can't start");
        Assert.Contains("Open your slides about Rocks", h.Text);
        Assert.Equal(["Done, what now?", "Even smaller"], h.Choices);
        Assert.Contains("phone face down", (await b.Say("Even smaller")).Text);
        Assert.Contains("until 19:10", (await b.Say("Done, what now?")).Text);
        var on = (await Study(b)).GetProperty("today")[0];
        Assert.True(on.GetProperty("isShort").GetBoolean());
        Assert.Equal(600, on.GetProperty("left").GetInt32());
        // Going on gives it the whole block.
        b.Now = b.Now.AddMinutes(10);
        await b.Jarvis.BlockAsync(on.GetProperty("id").GetInt64(), "start");
        Assert.Equal(35 * 60, (await Study(b)).GetProperty("today")[0].GetProperty("left").GetInt32());
        Assert.StartsWith("Well done. Rocks: done.", (await b.Say("I'm done studying")).Text);
    }

    [Fact]
    public async Task Works_without_a_plan_too()
    {
        using var b = new Bench();
        Assert.Contains("Put the one thing", (await b.Say("jag kommer inte igång")).Text);
        Assert.Contains("until 19:10", (await b.Say("Done, what now?")).Text);
        Assert.Contains("Nothing is waiting", (await b.Say("I've got 20 minutes")).Text);
        Assert.Contains("I need to know your exams", (await b.Say("quiz me")).Text);
    }

    [Theory]
    [InlineData("make a study plan", "plan"), InlineData("Help me study for the exam", "plan"), InlineData("gör en pluggplan", "plan"), InlineData("hjälp mig plugga inför tentan", "plan"), InlineData("plan my studies", "plan")]
    [InlineData("What should I study today?", "today"), InlineData("vad ska jag plugga idag?", "today"), InlineData("what do I have to study now?", "today")]
    [InlineData("I can't start", "start"), InlineData("i can't get started", "start"), InlineData("I don't feel like studying", "start"), InlineData("jag orkar inte plugga", "start"), InlineData("I can’t focus", "start")]
    [InlineData("quiz me", "quiz"), InlineData("ask me some questions about geology", "quiz"), InlineData("förhör mig", "quiz"), InlineData("ställ några frågor", "quiz")]
    [InlineData("I've got 20 minutes", "gap"), InlineData("jag har en halvtimme över", "gap"), InlineData("I have an hour free", "gap"), InlineData("what can I do in 15 minutes?", "gap")]
    [InlineData("I'm done studying", "done"), InlineData("jag har pluggat", "done"), InlineData("I didn't study today", "missed"), InlineData("change how I study", "change")]
    public void Understands_right_away(string said, string which)
    {
        var s = Assert.Single(Quick.Read(said)!);
        Assert.Equal(("study", which), (s.Do, s.Which));
    }

    [Theory]
    [InlineData("study with Omar tomorrow at 6", "event"), InlineData("I can't start the car", null), InlineData("remind me to study at 5", "remind"), InlineData("dentist in 20 minutes", "event"), InlineData("jag ska plugga imorgon kl 10", "event")]
    public void Leaves_other_things_alone(string said, string? what) => Assert.Equal(what, Quick.Read(said) is [var s] ? s.Do : null);

    static long Questions(Bench b, int n)
    {
        using var store = b.Store();
        var file = store.AddFile("X1234Y", "Lecture 3.pdf");
        for (var i = 1; i <= n; i++) store.AddQuestion(file, i, $"Question number {i}?", $"Answer {i}.", b.Now);
        store.SetFile(file, "ready", 1, 1);
        return file;
    }

    [Fact]
    public async Task Asks_questions_and_brings_back_the_ones_I_did_not_know()
    {
        using var b = WithExam();
        await SetUp(b);
        Assert.Contains("I have no questions yet", (await b.Say("quiz me")).Text);
        Questions(b, 3);
        Assert.Equal(3, (await Study(b)).GetProperty("due").GetInt32());

        var asked = await b.Say("quiz me");
        Assert.StartsWith("**1 of 3.** Question number", asked.Text);
        var answer = await b.Say("I think it's because of the pressure");
        Assert.Contains("(Lecture 3.pdf, page", answer.Text);
        Assert.Equal(["Yes", "Almost", "No", "Bad question"], answer.Choices);
        Assert.StartsWith("**2 of 3.**", (await b.Say("Yes")).Text);
        await b.Say("Show the answer");
        Assert.StartsWith("**3 of 3.**", (await b.Say("nope")).Text);
        await b.Say("Show the answer");
        Assert.Contains("You knew 1 of 3. The others come back tomorrow.", (await b.Say("almost")).Text);
        Assert.Contains("been through all of them", (await b.Say("quiz me")).Text);

        b.Now = b.Now.AddDays(1);
        Assert.Equal(3, (await Study(b)).GetProperty("due").GetInt32());
        for (var i = 0; i < 3; i++) { await b.Say(i == 0 ? "quiz me" : "Yes"); await b.Say("Show the answer"); }
        Assert.Contains("You knew every one", (await b.Say("Yes")).Text);
        b.Now = b.Now.AddDays(1);
        using var store = b.Store();
        Assert.Single(store.DueQuestions(b.Now)); // the two I knew better wait three days
    }

    [Fact]
    public async Task A_bad_question_never_comes_back_and_stop_stops()
    {
        using var b = WithExam();
        await SetUp(b);
        Questions(b, 2);
        await b.Say("quiz me");
        await b.Say("Show the answer");
        await b.Say("Bad question");
        Assert.Contains("OK", (await b.Say("stop")).Text);
        using var store = b.Store();
        Assert.Equal(1, store.QuestionCount("X1234Y"));
    }

    [Fact]
    public async Task Twenty_minutes_gives_one_thing()
    {
        using var b = WithExam();
        await SetUp(b);
        Assert.Contains("Begin early: 20 minutes of Rocks", (await b.Say("I've got 20 minutes")).Text);
        Questions(b, 6);
        Assert.Contains("6 questions on X1234Y, about 12 minutes?", (await b.Say("I've got 20 minutes")).Text);
        Assert.StartsWith("**1 of 6.**", (await b.Say("Ask me")).Text);
    }
}

public class SlidesTests
{
    const string Heap = "Heapsort is not stable. It sorts in place and always runs in n log n time, because the heap has that depth.";

    static (Bench, Slides, FakeMaker) Start()
    {
        var b = new Bench();
        using (var store = b.Store()) store.SaveExam(new("X1234Y", "X1234Y 0009", new(2027, 1, 14), new(2027, 1, 15), 0, []));
        var maker = new FakeMaker();
        return (b, new Slides(b.Home, maker, () => b.Now), maker);
    }

    static Stream Text(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task Makes_questions_from_a_file_and_leaves_out_the_bad_ones()
    {
        var (b, slides, maker) = Start();
        using var _ = b;
        maker.Make = _ =>
        [
            new("Why isn't heapsort slower for some lists?", "It always runs in n log n time, because of the depth of the heap.", 1),
            new("Who invented quicksort?", "Tony Hoare invented quicksort around 1960 in Moscow.", 1), // not in the slides
            new("What does the slide say about heapsort?", "Heapsort is not stable.", 1), // about the slide itself
            new("Why isn't heapsort slower for some lists", "It always runs in n log n time.", 1), // the same again
        ];
        var id = await slides.AddAsync("X1234Y", "../../Lecture 3.txt", Text(Heap));
        Assert.Equal(id, await slides.AddAsync("X1234Y", "Lecture 3.txt", Text(Heap))); // twice is still once
        await slides.WorkAsync();
        using var store = b.Store();
        var f = Assert.Single(store.StudyFiles());
        Assert.Equal(("Lecture 3.txt", "ready"), (f.Name, f.State));
        var q = Assert.Single(store.DueQuestions(b.Now));
        Assert.Equal(("Why isn't heapsort slower for some lists?", 1), (q.Question, q.Page));
        Assert.Single(Directory.GetFiles(b.Home.Slides));
        slides.Remove(id);
        Assert.Empty(store.DueQuestions(b.Now));
        Assert.Empty(Directory.GetFiles(b.Home.Slides));
    }

    [Fact]
    public async Task Goes_on_where_it_stopped_when_the_AI_was_off()
    {
        var (b, slides, maker) = Start();
        using var _ = b;
        await slides.AddAsync("X1234Y", "Long.md", Text(string.Join("\n", Enumerable.Range(0, 120).Select(i => $"Row {i}. {Heap}"))));
        maker.Make = t => { maker.Down = maker.Read.Count == 2; return []; };
        await slides.WorkAsync();
        using var store = b.Store();
        var half = Assert.Single(store.StudyFiles());
        Assert.Equal(("waiting", 2), (half.State, half.Done));
        Assert.True(half.Total > 3);
        maker.Down = false;
        maker.Make = _ => [];
        await slides.WorkAsync();
        Assert.Equal("ready", store.StudyFiles()[0].State);
        Assert.Equal(half.Total, maker.Read.Count); // nothing was read twice
    }

    [Fact]
    public async Task Says_what_is_wrong_with_a_file()
    {
        var (b, slides, _) = Start();
        using var __ = b;
        await Assert.ThrowsAsync<InvalidDataException>(() => slides.AddAsync("X1234Y", "song.mp3", Text("x")));
        await Assert.ThrowsAsync<InvalidDataException>(() => slides.AddAsync("Other", "a.pdf", Text("x")));
        await Assert.ThrowsAsync<InvalidDataException>(() => slides.AddAsync("X1234Y", "a.pdf", Text("")));
        Assert.Empty(Directory.GetFiles(b.Home.Slides));
        await slides.AddAsync("X1234Y", "Empty.txt", Text("Welcome"));
        await slides.AddAsync("X1234Y", "Broken.pptx", Text("this isn't a zip file"));
        await slides.WorkAsync();
        using var store = b.Store();
        Assert.Equal(["There's no text in it, only pictures.", "I couldn't open it. Try saving it as a PDF."], store.StudyFiles().Select(f => f.Problem));
    }

    [Fact]
    public async Task Reads_powerpoint_in_the_order_of_the_slides()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pptx");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var n in new[] { 10, 2, 1 })
                {
                    using var w = new StreamWriter(zip.CreateEntry($"ppt/slides/slide{n}.xml").Open());
                    w.Write($"""<p:sld xmlns:p="p" xmlns:a="a"><a:p><a:r><a:t>Slide </a:t></a:r><a:r><a:t>{n}</a:t></a:r></a:p><a:p><a:r><a:t>Å &amp; Ö</a:t></a:r></a:p></p:sld>""");
                }
            Assert.Equal(["Slide 1\nÅ & Ö", "Slide 2\nÅ & Ö", "Slide 10\nÅ & Ö"], (await SlideText.ReadAsync(path)).Select(t => t.ReplaceLineEndings("\n")));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Puts_pages_together_and_keeps_their_numbers()
    {
        var pieces = SlideText.Pieces(["Title", new string('a', 2000), new string('b', 2000), new string('c', 500)]);
        Assert.Equal(2, pieces.Count);
        Assert.StartsWith("[page 2]", pieces[0]);
        Assert.Contains("[page 3]", pieces[1]);
        Assert.Contains("[page 4]", pieces[1]);
    }
}
