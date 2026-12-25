using Jarvis.Core;
using Xunit;

namespace Jarvis.Tests;

public class PlainTests
{
    [Theory]
    [InlineData("whats today", "what's today")]
    [InlineData("i have dentist tmrw 3pm", "i have dentist tomorrow 3pm")]
    [InlineData("Tmrw at 5", "Tomorrow at 5")]
    [InlineData("can u remind me tonite pls", "can you remind me tonight please")]
    [InlineData("im done", "I'm done")]
    [InlineData("påminn mig imorrn", "påminn mig imorgon")]
    [InlineData("påminn mig i morrn", "påminn mig imorgon")]
    [InlineData("lunch w ali", "lunch with ali")]
    [InlineData("gym fri at 6", "gym friday at 6")]
    [InlineData("dentist fri 2pm", "dentist friday 2pm")]
    [InlineData("remind me on sun to call home", "remind me on sunday to call home")]
    [InlineData("träning tors kl 18", "träning torsdag kl 18")]
    [InlineData("i gotta call the bank", "I have to call the bank")]
    [InlineData("möte kl 1430", "möte kl 14:30")]
    [InlineData("tandläkare den 14. kl 9", "tandläkare den 14 kl 9")]
    [InlineData("exam on the 14. of january", "exam on the 14 of january")]
    [InlineData("gym at 6. buy milk", "gym at 6. buy milk")]
    // These are words of their own.
    [InlineData("look at the sun", "look at the sun")]
    [InlineData("i sat in the car", "i sat in the car")]
    [InlineData("är jag fri", "är jag fri")]
    [InlineData("the u quark and the w boson", "the u quark and the w boson")]
    [InlineData("ta ur diskmaskinen", "ta ur diskmaskinen")]
    [InlineData("open https://im.se/whats/tmrw", "open https://im.se/whats/tmrw")]
    [InlineData("det kostar 1430 kr", "det kostar 1430 kr")]
    [InlineData("say \"im here\"", "say \"I'm here\"")]
    public void Spells_what_I_typed_in_a_hurry(string typed, string meant) => Assert.Equal(meant, Plain.Of(typed));

    static string Read(string typed)
    {
        static string Show(Step s) => $"{s.Do} {s.Title ?? s.Which ?? s.Text}".Trim() + string.Concat(new[] { s.Date, s.Start, s.In is { } i ? $"in {i}" : null, s.Before is { } b ? $"{b} before" : null, s.Shift is { } x ? $"{x} later" : null }.Where(x => x is not null).Select(x => ", " + x));
        return Quick.Read(Plain.Of(typed)) is { } steps ? string.Join(" | ", steps.Select(Show)) : "the AI";
    }

    [Theory]
    [InlineData("whats today", "day, today")]
    [InlineData("what's friday", "day, friday")]
    [InlineData("what is love", "answer What is love")]
    [InlineData("what do i have tmrw", "day, tomorrow")]
    [InlineData("what should i do rn", "day, today")]
    [InlineData("im bored", "thoughts")]
    [InlineData("i got a dentist appointment on friday at 14:30", "event Dentist appointment, friday, 14:30")]
    [InlineData("i got a new laptop on friday", "the AI")] // that has been
    [InlineData("its omars birthday on the 12th", "event Omars birthday, 12")]
    [InlineData("gotta call the bank tmrw", "remind Call the bank, tomorrow")]
    [InlineData("remind me 30 min before the dentist", "remind dentist, 30 before")]
    [InlineData("påminn mig 2 h innan mötet", "remind mötet, 120 before")]
    [InlineData("remind me to text omar later", "remind Text omar")]
    [InlineData("set a timer for 10 minutes", "remind Timer, in 10")]
    [InlineData("5 min timer", "remind Timer, in 5")]
    [InlineData("timer på en halvtimme", "remind Timer, in 30")]
    [InlineData("timer på 25 minuter", "remind Timer, in 25")]
    [InlineData("set an alarm to call mum at 5", "remind Call mum, 17:00")]
    [InlineData("push gym by an hour", "move gym, 60 later")]
    [InlineData("flytta gymmet en timme tidigare", "move gymmet, -60 later")]
    [InlineData("skjut upp mötet två dagar", "move mötet, 2880 later")]
    [InlineData("make it 30 min earlier", "move it, -30 later")]
    [InlineData("make dinner 2 hours", "the AI")]
    [InlineData("move gym to 7", "move gym, 07:00")]
    [InlineData("dentist on the 14. of january at 9", "event Dentist, 14 january, 09:00")]
    [InlineData("where did i put my passport", "notes passport")]
    [InlineData("var la jag passet", "notes passet")]
    [InlineData("where is my dentist appointment", "day dentist appointment")]
    [InlineData("my passport is in the top drawer", "learnt My passport is in the top drawer")]
    [InlineData("my exam is on 14 january at 9", "event Exam, 14 january, 09:00")]
    [InlineData("is my passport in the top drawer?", "the AI")]
    [InlineData("add milk to my shopping list", "thought Buy milk")]
    [InlineData("lägg till mjölk på inköpslistan", "thought Köp mjölk")]
    [InlineData("add call the bank to my todo list", "thought Call the bank")]
    [InlineData("whats on my list", "thoughts")]
    [InlineData("lets study", "study today")]
    [InlineData("im done studying", "study done")]
    // Fajr is before the sun is up, and isha after it's gone.
    [InlineData("remind me to pray fajr at 5:30", "remind Pray fajr, 05:30")]
    [InlineData("suhoor at 4", "event Suhoor, 04:00")]
    [InlineData("remind me to pray isha at 8", "remind Pray isha, 20:00")]
    [InlineData("remind me to pray asr at 2", "remind Pray asr, 14:00")]
    [InlineData("remind me to buy drinks at 10", "remind Buy drinks, 10:00")]
    [InlineData("book a table for 2 tomorrow at 7", "event Table for 2, tomorrow, 19:00")]
    [InlineData("i need to print the lab report before friday", "remind Print the lab report, before friday")]
    [InlineData("12*15", "chat 12*15 = 180")]
    [InlineData("whats 15% of 240", "chat 15% of 240 = 36")]
    [InlineData("split 450 by 3", "chat 450 / 3 = 150")]
    [InlineData("whats 1250 + 2 499,50", "chat 1250 + 2 499,50 = 3 749.5")]
    [InlineData("what is 12 times 15", "chat 12 * 15 = 180")]
    [InlineData("whats 10 / 0", "answer What's 10 / 0")]
    [InlineData("gym today 9-13", "event Gym, today, 09:00")]
    [InlineData("12/1", "the AI")]
    [InlineData("whats the date on friday", "day, friday")]
    [InlineData("what have i learned this week", "notes")]
    [InlineData("what have i learned about mutexes", "notes mutexes")]
    [InlineData("read my thoughts", "thoughts")]
    [InlineData("nvm", "chat Okay.")]
    [InlineData("are you there", "chat Hi! What can I do for you?")]
    [InlineData("good morning", "chat Good morning. | day, today")]
    [InlineData("god natt", "day, tomorrow | chat Sleep well.")]
    public void Reads_it_without_the_AI(string typed, string meant) => Assert.Equal(meant, Read(typed));

    [Theory]
    [InlineData("set an alarm for 7")]
    [InlineData("alarm 7:30 tmrw")]
    [InlineData("sätt ett larm på 7")]
    [InlineData("wake me up at 7")]
    public void An_alarm_is_for_the_clock_app(string typed) => Assert.StartsWith("chat Use the Clock app", Read(typed));
}

public class HurriedTests : IDisposable
{
    readonly Bench _b = new(); // Thursday 24 December 2026, 19:00
    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task A_question_never_ends_up_in_the_calendar()
    {
        foreach (var q in new[] { "whats today", "whats tmrw", "what do i have fri", "whens my dentist appt" }) await _b.Say(q);
        Assert.Empty(_b.Cal.Added);
        Assert.Empty(_b.Ai.Asked);
    }

    [Fact]
    public async Task Everything_without_a_single_capital()
    {
        var h = await _b.Say("empty my head: i gotta call the bank tmrw, dentist tues at 3 and gym at 6. i want to look at a new laptop. meeting at 5 p.m. on monday. i need to do laundry, and call omar on friday at 5. study at 7. and buy milk");
        Assert.Equal([
            "reminder: Call the bank. Tomorrow, 09:00", "event: Dentist. Tuesday 29 December, 15:00", "event: Gym. Tuesday 29 December, 18:00", "thought: A new laptop. I'll look it up",
            "event: Meeting. Monday 28 December, 17:00", "thought: Do laundry. To do", "reminder: Call omar. Tomorrow, 17:00", "event: Study. Tomorrow, 07:00", "thought: Buy milk. To do"],
            h.Card("sorted").Items!.Cast<Card>().Select(c => $"{c.Kind}: {c.Title}. {c.Sub}"));
    }

    [Fact]
    public async Task Tmrw_is_tomorrow()
    {
        await _b.Say("i have dentist tmrw 3pm");
        var d = Assert.Single(_b.Cal.Added);
        Assert.Equal(("Dentist", new DateTime(2026, 12, 25, 15, 0, 0)), (d.Title, d.Start));
    }

    [Fact]
    public async Task Moves_something_an_hour_later_and_back_again()
    {
        _b.Cal.Put("Gym", new(2026, 12, 26, 18, 0, 0), 1.5);
        var h = await _b.Say("push gym by an hour");
        Assert.Equal("Saturday 26 December, 19:00 to 20:30. It was Saturday 26 December, 18:00 to 19:30", h.Card("moved").Sub);
        await _b.Say("make it 30 min earlier");
        Assert.Equal(new(2026, 12, 26, 18, 30, 0), _b.Cal.Events.Single().Start);
        await _b.Say("move gym 2 days later");
        Assert.Equal(new(2026, 12, 28, 18, 30, 0), _b.Cal.Events.Single().Start);
    }

    [Fact]
    public async Task Fajr_is_in_the_morning_and_before_Friday_is_Thursday()
    {
        await _b.Say("remind me to pray fajr at 5:30");
        await _b.Say("i need to print the lab report before wednesday");
        Assert.Equal([new(2026, 12, 25, 5, 30, 0), new(2026, 12, 29, 9, 0, 0)], _b.Cal.Added.Select(e => e.Start));
        Assert.Equal(["Pray fajr", "Print the lab report"], _b.Cal.Added.Select(e => e.Title));
    }

    [Fact]
    public async Task Sets_a_timer()
    {
        var h = await _b.Say("timer 10 min");
        var t = Assert.Single(_b.Cal.Added);
        Assert.Equal(("Timer", new DateTime(2026, 12, 24, 19, 10, 0)), (t.Title, t.Start));
        Assert.Contains("19:10", h.Text);
    }

    [Fact]
    public async Task Good_morning_and_good_night_say_how_the_day_looks()
    {
        _b.Now = new(2026, 12, 25, 8, 0, 0);
        _b.Cal.Put("Dentist", new(2026, 12, 25, 14, 0, 0));
        _b.Cal.Put("Gym", new(2026, 12, 26, 18, 0, 0));
        var h = await _b.Say("good morning");
        Assert.StartsWith("Good morning.", h.Text);
        Assert.Contains("Next is Dentist at 14:00.", h.Text);
        _b.Now = new(2026, 12, 25, 23, 0, 0);
        h = await _b.Say("good night");
        Assert.StartsWith("1 thing tomorrow.", h.Text);
        Assert.EndsWith("Sleep well.", h.Text);
    }

    [Fact]
    public async Task Knows_where_I_put_things()
    {
        Assert.Contains("I have no note about passport", (await _b.Say("where did i put my passport")).Text);
        await _b.Say("my passport is in the top drawer");
        var h = await _b.Say("wheres my passport");
        Assert.StartsWith("You told me this:", h.Text);
        Assert.Contains("My passport is in the top drawer", h.Text);
        Assert.Empty(_b.Ai.Asked);
    }

    [Fact]
    public async Task Keeps_a_shopping_list_among_my_thoughts()
    {
        await _b.Say("add milk to my shopping list");
        await _b.Say("lägg till bröd på inköpslistan");
        using var s = _b.Store();
        Assert.Equal(["Buy milk", "Köp bröd"], s.OpenThoughts(_b.Now).Select(t => t.Title).Order());
        Assert.Empty(_b.Cal.Added);
    }
}
