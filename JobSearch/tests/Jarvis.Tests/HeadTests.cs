using Jarvis.Core;

namespace Jarvis.Tests;

public class HeadRulesTests
{
    /// <summary>"remind Call the bank, tomorrow | todo Buy milk | look A new laptop": what each thing became, in order.</summary>
    static string Sorted(string said) => string.Join(" | ", Head.Split(said).Select(t =>
    {
        var (s, todo) = Head.Read(t.Text);
        return string.Join(", ", new[] { $"{(todo ? "todo" : s.LookUp ? "look" : s.Do)} {s.Title}", s.Date, s.Start, s.Repeat }.Where(x => x is not null)).Trim();
    }));

    [Theory]
    [InlineData("Empty my head", "")]
    [InlineData("Jarvis, help me empty my head before bed.", "")]
    [InlineData("I want to clear my mind", "")]
    [InlineData("brain dump", "")]
    [InlineData("I've got so much on my mind right now", "")]
    [InlineData("Empty my head: call mum, and buy milk", "call mum, and buy milk")]
    [InlineData("I have a lot on my mind, I need to call mum", "I need to call mum")]
    [InlineData("Töm huvudet", "")]
    [InlineData("Kan du hjälpa mig? Töm mitt huvud", null)]
    [InlineData("Jag har så mycket i huvudet ikväll", "")]
    [InlineData("Rensa mina tankar: ring mamma", "ring mamma")]
    [InlineData("Empty the trash", null)]
    [InlineData("I have a lot on Thursday", null)]
    [InlineData("What's on my mind?", null)]
    [InlineData("My head hurts", null)]
    public void Knows_when_I_want_to_empty_my_head(string said, string? rest) => Assert.Equal(rest, Head.After(said));

    [Theory]
    // The way it comes out when I talk: no full stops, and words in between.
    [InlineData("okay so I need to call the bank tomorrow and then I was thinking about the exam and I haven't started with the rocks chapter and also I should text Omar about the weekend",
        "remind Call the bank, tomorrow | thought The exam | thought I haven't started with the rocks chapter | todo Text Omar about the weekend")]
    [InlineData("um so yeah the exam is on 14 January at 9 and I need to study more and um I also want to buy headphones", "event Exam, 14 january, 09:00 | todo Study more | look Buy headphones")]
    [InlineData("I need to call the bank tomorrow, and I have to buy milk, and the assignment is due on Friday. Oh, and I want to look at a new laptop. I'm also worried about the exam.",
        "remind Call the bank, tomorrow | todo Buy milk | event Assignment is due, friday | look A new laptop | thought I'm worried about the exam")]
    // As the speech model wrote it, with my pauses. It can also get stuck on a sentence.
    [InlineData("Um, okay, so I need to call the bank tomorrow. And I have to buy new shoes. And then, um, I was thinking about the exam I haven't started with the rocks chapter. Dentist on Tuesday at 3, and gym at 6. Oh, and I want to look at a new laptop. I should text Omar about the weekend. That's all.",
        "remind Call the bank, tomorrow | todo Buy new shoes | thought The exam I haven't started with the rocks chapter | event Dentist, tuesday, 15:00 | event Gym, 18:00 | look A new laptop | todo Text Omar about the weekend")]
    [InlineData("Call mum. I have to buy milk. And I have to buy milk. And I have to buy milk! Call mum", "todo Call mum | todo Buy milk")]
    // Only names of things, in a row or on lines.
    [InlineData("Dentist on Tuesday at 3. Gym at 6. Pay the rent.", "event Dentist, tuesday, 15:00 | event Gym, 18:00 | todo Pay the rent")]
    [InlineData("dentist on Tuesday at 3, gym at 6, dinner with Omar and Sara on Friday at 8, laundry", "event Dentist, tuesday, 15:00 | event Gym, 18:00 | event Dinner with Omar and Sara, friday, 20:00 | thought Laundry")]
    [InlineData("- call mum\n- fix the bike\n2. dentist 7 january at 14:30\n- idea: a night mode for the game", "todo Call mum | todo Fix the bike | event Dentist, 7 january, 14:30 | thought A night mode for the game")]
    [InlineData("laundry, CV and a present", "thought Laundry | thought CV | thought A present")]
    // More of the same is still one thing.
    [InlineData("buy milk, eggs and bread tomorrow", "remind Buy milk, eggs and bread, tomorrow")]
    [InlineData("call mum, dad and Omar tomorrow at 5", "remind Call mum, dad and Omar, tomorrow, 17:00")]
    [InlineData("I have to print and sign the contract", "todo Print and sign the contract")]
    [InlineData("I need to buy milk and call the bank tomorrow", "remind Buy milk and call the bank, tomorrow")]
    [InlineData("buy milk and eggs on Friday at 5", "remind Buy milk and eggs, friday, 17:00")]
    [InlineData("buy milk and the dentist on Tuesday at 3", "todo Buy milk | event Dentist, tuesday, 15:00")]
    [InlineData("cancel gym and dentist on Tuesday at 3", "todo Cancel gym and dentist on Tuesday at 3")]
    [InlineData("I need to go and buy shoes on Friday", "remind Go and buy shoes, friday")]
    [InlineData("Omar and I need to fix the car on Saturday", "event Omar and I need to fix the car, saturday")]
    // The day can come first, and dots don't always end a sentence.
    [InlineData("Tomorrow I have to call the bank, and on Friday I need to buy shoes", "remind Call the bank, tomorrow | remind Buy shoes, friday")]
    [InlineData("The dentist is at 3 p.m. on Tuesday. Gym at 6 p.m. Then I need to call mum", "event Dentist, tuesday, 15:00 | event Gym, 18:00 | todo Call mum")]
    [InlineData("I have to hand in the lab by Thursday", "remind Hand in the lab, thursday")]
    [InlineData("I have to work on Saturday and I have to be at the airport on Friday at 6", "event Work, saturday | event Airport, friday, 18:00")]
    [InlineData("Every Monday I have to take out the trash", "remind Take out the trash, monday, weekly")]
    // How it was and how I feel isn't an appointment, and nothing is lost.
    [InlineData("I'm stressed about the exam on Monday and my back hurts today. The meeting on Monday went badly.", "thought I'm stressed about the exam on Monday | thought My back hurts today | thought The meeting on Monday went badly")]
    [InlineData("I should really text Omar about Friday. Maybe I should apply for that job", "todo Text Omar about Friday | todo Apply for that job")]
    [InlineData("Look up the cheapest train to Stockholm. What's the best way to learn algorithms?", "look The cheapest train to Stockholm | thought What's the best way to learn algorithms")]
    [InlineData("I need new shoes. Cancel the gym membership. Today I learnt that a hash index can't do ranges", "todo New shoes | todo Cancel the gym membership | learnt A hash index can't do ranges")]
    [InlineData("I need to renew my passport, book a haircut, and reply to Sara's email. That's all.", "todo Renew my passport | todo Book a haircut | todo Reply to Sara's email")]
    public void Finds_where_one_thing_ends_and_the_next_begins(string said, string things) => Assert.Equal(things, Sorted(said));

    [Theory]
    [InlineData("Jag måste ringa banken imorgon, och jag behöver köpa mjölk. På fredag ska jag träffa Omar kl 15. Sen måste jag betala hyran och städa lägenheten. Det var allt.",
        "remind Ringa banken, imorgon | todo Köpa mjölk | event Träffa Omar, fredag, 15:00 | todo Betala hyran | todo Städa lägenheten")]
    [InlineData("alltså jag är orolig för tentan och jag måste börja plugga och imorgon ska jag ringa CSN", "thought Jag är orolig för tentan | todo Börja plugga | remind Ringa CSN, imorgon")]
    [InlineData("tandläkaren på tisdag kl 15, gym kl 18, tvätten", "event Tandläkaren, tisdag, 15:00 | event Gym, 18:00 | thought Tvätten")]
    [InlineData("köp mjölk och ring banken imorgon", "remind Köp mjölk och ring banken, imorgon")]
    [InlineData("Jag vill kolla på en ny dator. Inget mer.", "look En ny dator")]
    public void Swedish_too(string said, string things) => Assert.Equal(things, Sorted(said));

    [Theory]
    [InlineData("That's all")]
    [InlineData("no that's it, thanks")]
    [InlineData("Nothing else.")]
    [InlineData("I'm done")]
    [InlineData("det var allt")]
    [InlineData("Nej, inget mer")]
    public void Knows_when_that_was_it(string said) => Assert.True(Head.IsOver(said));

    [Fact]
    public void Those_were_not_the_last_words() => Assert.All(["I'm done with the lab", "nothing works", "that's all I need to buy: milk", "no milk left"], s => Assert.False(Head.IsOver(s)));
}

public class HeadTests : IDisposable
{
    readonly Bench _b = new();
    public void Dispose() => _b.Dispose();

    static string[] Rows(Heard h) => [.. h.Card("sorted").Items!.Cast<Card>().Select(c => $"{c.Kind}: {c.Title}. {c.Sub}")];
    List<string> Thoughts() { using var s = _b.Store(); return [.. s.OpenThoughts(_b.Now).Select(t => t.Title).Order()]; }

    [Fact]
    public async Task Sorts_what_I_say_into_the_calendar_and_thoughts()
    {
        var h = await _b.Say("Empty my head");
        Assert.StartsWith("Go ahead.", h.Text);
        Assert.Contains(h.Lines, l => l.Patient == true); // the microphone waits while I think
        Assert.Empty(h.Choices);

        h = await _b.Say("I need to call the bank tomorrow and buy new shoes. Dentist on Tuesday at 3 and gym at 6. I want to look at a new laptop. I'm worried about the exam.");
        Assert.Equal([
            "reminder: Call the bank. Tomorrow, 09:00", "thought: Buy new shoes. To do", "event: Dentist. Tuesday 29 December, 15:00",
            "event: Gym. Tuesday 29 December, 18:00", "thought: A new laptop. I'll look it up", "thought: I'm worried about the exam. A thought"], Rows(h));
        Assert.StartsWith("That's 6 things. Here's where they went.", h.Text);
        Assert.EndsWith("Anything more?", h.Text);
        Assert.Equal(["That's all", "Remind me tomorrow at 09:00"], h.Choices);
        Assert.Equal(["A new laptop", "Buy new shoes", "I'm worried about the exam"], Thoughts());
        Assert.Empty(_b.Claude.Jobs); // it looks things up later, one at a time
        Assert.Empty(_b.Ai.Asked);

        h = await _b.Say("oh and I have to pay the rent");
        Assert.Equal(["thought: Pay the rent. To do"], Rows(h));
        h = await _b.Say("Remind me tomorrow at 09:00");
        Assert.Equal("Buy new shoes, pay the rent", _b.Cal.Added[^1].Title);
        Assert.Equal("- Buy new shoes\n- Pay the rent", _b.Cal.Added[^1].Notes);
        Assert.Equal(new(2026, 12, 25, 9, 0, 0), _b.Cal.Added[^1].Start);
        Assert.EndsWith("Good, it's all saved. 1 thing tomorrow: Call the bank at 09:00.", h.Text);
        Assert.DoesNotContain("Sleep well", h.Text); // it's 19:00
        Assert.StartsWith("I didn't get that", (await _b.Say("yes")).Text); // it isn't waiting for more
    }

    [Fact]
    public async Task All_in_one_go_and_then_good_night()
    {
        _b.Now = new(2026, 12, 24, 23, 10, 0);
        var h = await _b.Say("Töm huvudet: jag måste ringa banken på måndag, och jag behöver köpa mjölk");
        Assert.Equal(["reminder: Ringa banken. Monday 28 December, 09:00", "thought: Köpa mjölk. To do"], Rows(h));
        h = await _b.Say("det var allt");
        Assert.Equal("Good, it's all saved. Nothing in your calendar tomorrow. Sleep well.", h.Text);
        Assert.Empty(h.Cards);
    }

    [Fact]
    public async Task Never_asks_back_about_one_of_the_things()
    {
        _b.Cal.Put("Dentist", new(2027, 1, 7, 14, 0, 0));
        // No time, a time that has passed today, a thing it can't find, and one that's there already.
        var h = await _b.Say("Empty my head. Remind me to call mum. Remind me an hour before the barber. Remind me an hour before the dentist. Dentist on 7 January at 14:00. Meet Omar at 5.");
        Assert.Equal([
            "thought: Call mum. To do", "thought: Remind me an hour before the barber. To do", "reminder: Dentist. Thursday 7 January, 13:00",
            "event: Dentist. That's in your calendar already", "event: Meet Omar. Tomorrow, 17:00"], Rows(h));
        Assert.Null(h.Card("sorted").Items!.Cast<Card>().ElementAt(3).Undo); // I put it there myself
        Assert.EndsWith("Anything more?", h.Text);
    }

    [Fact]
    public async Task Says_what_it_clashes_with_and_each_can_be_undone()
    {
        _b.Cal.Put("Lab", new(2026, 12, 29, 14, 30, 0));
        var h = await _b.Say("Empty my head: dentist on Tuesday at 3. Buy milk. Today I learnt that heapsort isn't stable.");
        Assert.Equal(["event: Dentist. Tuesday 29 December, 15:00. It's at the same time as Lab (14:30 to 15:30)", "thought: Buy milk. To do", "note: Heapsort isn't stable. In your notes"], Rows(h));
        foreach (var c in h.Card("sorted").Items!.Cast<Card>()) await _b.Jarvis.UndoAsync(c.Undo!.Value);
        Assert.Equal(["Lab"], _b.Cal.Events.Select(e => e.Title));
        Assert.Empty(Thoughts());
        Assert.Empty(Directory.GetFiles(_b.Home.Notes));
    }

    [Fact]
    public async Task Nothing_is_lost_when_the_calendar_is_down()
    {
        _b.Cal.Down = true;
        var h = await _b.Say("Empty my head. Dentist on Tuesday at 3. Call the bank tomorrow. Buy milk.");
        Assert.Equal(["thought: Dentist on Tuesday at 3. A thought", "thought: Call the bank tomorrow. To do", "thought: Buy milk. To do"], Rows(h));
        Assert.Equal("iCloud didn't answer. What belongs there is under Thoughts for now.", h.Problem);
        h = await _b.Say("Remind me tomorrow");
        Assert.Equal("iCloud didn't answer. They're all under Thoughts.", h.Problem);
        Assert.Equal("Good, it's all saved.", h.Text);
    }

    [Fact]
    public async Task A_question_in_between_gets_its_answer()
    {
        _b.Cal.Put("Dentist", new(2026, 12, 25, 14, 0, 0));
        await _b.Say("Empty my head: buy milk");
        Assert.Contains("1 thing tomorrow", (await _b.Say("What do I have tomorrow?")).Text);
        await _b.Say("Empty my head: buy milk"); // the same again
        Assert.Equal(["Buy milk"], Thoughts());
        Assert.Equal("Undone: Saved Buy milk.", (await _b.Say("undo that")).Text);
        Assert.Empty(Thoughts());
        // And it starts over when another question is waiting.
        await _b.Say("Remind me tomorrow at 9");
        Assert.StartsWith("Go ahead.", (await _b.Say("empty my head")).Text);
        Assert.Equal("OK.", (await _b.Say("never mind")).Text);
        Assert.StartsWith("Go ahead.", (await _b.Say("empty my head")).Text);
        Assert.StartsWith("Go ahead, I'm listening.", (await _b.Say("yes")).Text);
    }

    [Fact]
    public async Task The_phone_button_gets_it_in_words()
    {
        var h = await _b.Say("Empty my head. Dentist on Tuesday at 3. Call the bank tomorrow. Buy milk. Laundry.", quick: true);
        Assert.Equal("That's 4 things. 1 in your calendar, 1 reminder and 2 thoughts.", h.Text);
        Assert.Empty(h.Cards);
        Assert.StartsWith("Say it in one go", (await _b.Say("Empty my head", quick: true)).Text);
        Assert.Equal("Got it: Fix the bike. To do.", (await _b.Say("Empty my head: fix the bike", quick: true)).Text);
        Assert.StartsWith("I didn't get that", (await _b.Say("yes")).Text); // it isn't waiting for more
    }

    [Fact]
    public async Task Several_clear_things_at_once_need_no_AI()
    {
        var h = await _b.Say("I need to call the bank tomorrow, buy milk and dentist on Tuesday at 3, and I want to look at a new laptop");
        Assert.Equal(["reminder: Call the bank. Tomorrow, 09:00", "thought: Buy milk. To do", "event: Dentist. Tuesday 29 December, 15:00", "thought: A new laptop. I'll look it up"], Rows(h));
        Assert.Equal("That's 4 things. Here's where they went.", h.Text);
        Assert.Empty(h.Choices);
        Assert.Empty(_b.Ai.Asked);
        // These need someone who reads them: a question, a story, and nothing for the calendar.
        string[] others = ["Call Omar tomorrow and what's the weather like in Stockholm on Friday?", "Call Omar tomorrow, he said the car is broken again and it was my fault",
            "make the header blue, change the font and add a photo"];
        foreach (var s in others) await _b.Say(s);
        Assert.Equal(others, _b.Ai.Asked);
    }

    [Fact]
    public async Task A_long_list_ends_in_one_thought()
    {
        var h = await _b.Say("Empty my head:\n" + string.Join("\n", Enumerable.Range(1, 60).Select(i => $"thing number {i}")));
        Assert.Equal(40, h.Card("sorted").Items!.Count);
        Assert.Contains(Thoughts(), t => t.StartsWith("Thing number 40, thing number 41"));
    }

    [Fact]
    public async Task Many_things_to_do_become_one_reminder_that_fits_on_a_phone()
    {
        await _b.Say("Empty my head. I need to renew my passport, book a haircut, reply to Sara's email, clean the kitchen and call the landlord");
        Assert.EndsWith("Good, it's all saved. Nothing else in your calendar tomorrow.", (await _b.Say("remind me tomorrow")).Text);
        Assert.Equal("Renew my passport, book a haircut, reply to Sara's email and 2 more", _b.Cal.Added[^1].Title);
        Assert.Equal(5, _b.Cal.Added[^1].Notes!.Split('\n').Length);
        // The same again isn't a second reminder.
        await _b.Say("Empty my head. I need to renew my passport, book a haircut, reply to Sara's email, clean the kitchen and call the landlord");
        Assert.StartsWith("You have that one already, tomorrow at 09:00.", (await _b.Say("påminn mig imorgon")).Text);
        Assert.Single(_b.Cal.Added);
    }
}

public class LateNightTests : IDisposable
{
    readonly Bench _b = new() { Now = new(2026, 12, 25, 0, 35, 0) }; // Thursday night: it's Friday already, but I haven't slept
    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData("tomorrow", "2026-12-25")]
    [InlineData("imorgon", "2026-12-25")]
    [InlineData("today", "2026-12-25")]
    [InlineData("the day after tomorrow", "2026-12-26")]
    [InlineData("saturday", "2026-12-26")]
    [InlineData("in 2 days", "2026-12-27")]
    [InlineData("tomorrow to sunday", "2026-12-25 2026-12-27")]
    public void Tomorrow_is_the_day_I_wake_up_to(string words, string days)
    {
        var (from, to) = Days.Read(words, new(2026, 12, 25), late: true)!.Value;
        Assert.Equal(days, from == to ? $"{from:yyyy-MM-dd}" : $"{from:yyyy-MM-dd} {to:yyyy-MM-dd}");
    }

    [Fact]
    public async Task A_reminder_for_tomorrow_rings_when_I_wake_up()
    {
        var h = await _b.Say("Remind me tomorrow at 9 to call the bank");
        Assert.Equal(new(2026, 12, 25, 9, 0, 0), _b.Cal.Added[^1].Start);
        Assert.Equal("I'll remind you today at 09:00.", h.Text);
        Assert.Equal("Saturday 26 December, 15:00 to 16:00. Your phone rings an hour before", (await _b.Say("Dentist the day after tomorrow at 3")).Card("event").Sub);
        // From four in the morning it's a new day.
        _b.Now = new(2026, 12, 25, 4, 0, 0);
        await _b.Say("Remind me tomorrow at 9 to call mum");
        Assert.Equal(new(2026, 12, 26, 9, 0, 0), _b.Cal.Added[^1].Start);
    }

    [Fact]
    public async Task The_choices_are_the_right_days()
    {
        _b.Ai.Steps["put the dentist in there"] = [new("event") { Title = "Dentist" }];
        Assert.Equal(["Today", "Saturday 26 December", "Sunday 27 December", "Monday 28 December"], (await _b.Say("put the dentist in there")).Choices);
        await _b.Say("never mind");
        Assert.Equal(["In an hour", "This evening at 19:00", "Today at 09:00"], (await _b.Say("Remind me to call mum")).Choices);
        await _b.Say("Today at 09:00");
        Assert.Equal(new(2026, 12, 25, 9, 0, 0), _b.Cal.Added[^1].Start);
    }

    [Fact]
    public async Task Emptying_my_head_after_midnight()
    {
        _b.Cal.Put("Lecture", new(2026, 12, 25, 10, 15, 0));
        var h = await _b.Say("Empty my head: call the bank tomorrow, buy milk");
        Assert.Equal("Today, 09:00", h.Card("sorted").Items!.Cast<Card>().First().Sub);
        Assert.Equal(["That's all", "Remind me today at 09:00"], h.Choices);
        Assert.Equal("Good, it's all saved. 2 things today, first Call the bank at 09:00. Sleep well.", (await _b.Say("That's all")).Text);
    }

    [Fact]
    public void A_thought_for_later_comes_back_after_I_have_slept()
    {
        long id;
        using (var s = _b.Store()) id = s.AddThought("Laundry", "Laundry", false, _b.Now).Id;
        _b.Jarvis.Touch(id, "later");
        using var after = _b.Store();
        Assert.Equal(new(2026, 12, 25, 8, 0, 0), after.FindThought(id)!.ShowFrom);
    }
}

public class MorningTests : IDisposable
{
    readonly Bench _b = new() { Now = new(2026, 12, 25, 8, 0, 0) };
    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task Says_good_morning_once_with_how_the_day_looks()
    {
        _b.Cal.Put("Dentist", new(2026, 12, 25, 14, 0, 0));
        _b.Cal.Put("Gym", new(2026, 12, 25, 18, 0, 0));
        using (var s = _b.Store()) s.SetFound(s.AddThought("Headphones", "Headphones", true, _b.Now.AddHours(-9)).Id, "Three good ones.", []);
        Assert.Equal(("Good morning", "2 things today, first Dentist at 14:00. Headphones is ready to look at."), await _b.Jarvis.MorningAsync());
        Assert.Null(await _b.Jarvis.MorningAsync());
        _b.Now = _b.Now.AddDays(1);
        Assert.Equal(("Good morning", "Nothing in your calendar today. Headphones is ready to look at."), await _b.Jarvis.MorningAsync());
    }

    [Fact]
    public async Task Is_quiet_when_there_is_nothing_and_at_other_times()
    {
        Assert.Null(await _b.Jarvis.MorningAsync());
        _b.Now = _b.Now.AddDays(1);
        _b.Cal.Put("Dentist", new(2026, 12, 26, 14, 0, 0));
        foreach (var hour in new[] { 0, 6, 11, 20 }) { _b.Now = new(2026, 12, 26, hour, 0, 0); Assert.Null(await _b.Jarvis.MorningAsync()); }
        _b.Now = new(2026, 12, 26, 9, 0, 0);
        _b.Cal.Down = true;
        Assert.Null(await _b.Jarvis.MorningAsync());
        _b.Cal.Down = false; // ten minutes later it answers again
        _b.Settings.MorningMessage = false;
        Assert.Null(await _b.Jarvis.MorningAsync());
        _b.Settings.MorningMessage = true;
        _b.Jarvis.Pause(true);
        Assert.Null(await _b.Jarvis.MorningAsync());
        _b.Jarvis.Pause(false);
        Assert.Equal("1 thing today: Dentist at 14:00.", (await _b.Jarvis.MorningAsync())!.Value.Text);
    }
}
