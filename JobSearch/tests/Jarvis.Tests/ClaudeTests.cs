using Jarvis.Core;

namespace Jarvis.Tests;

/// <summary>Look-ups, websites and answers, with a pretend Claude.</summary>
public sealed class JobTests : IDisposable
{
    readonly Bench _b = new();
    public void Dispose() => _b.Dispose();

    const string Found = "Take the Kia, it's the cheapest one.\n\n| Car | A month |\n|---|---|\n| Kia | 2,395 kr |\n\nSOURCES:\n- Kia Sverige | https://www.kia.com/se/privatleasing\n- Evil | javascript:alert(1)\n";

    static Task<ClaudeAnswer> Say(string text) => Task.FromResult(new ClaudeAnswer(text));

    // ---- Look-ups ----

    [Fact]
    public async Task A_look_up_asks_first_and_then_shows_what_it_does()
    {
        _b.Claude.Questions = """Sure! {"questions":[{"q":"What can it cost a month?","choices":["Under 2,500 kr","Under 4,000 kr"]},{"q":"Electric?","choices":["Yes","No"]}]}""";
        _b.Claude.Work = async (_, on, _) =>
        {
            await on(new(Text: "Let me search for that."));
            await on(new(Search: "privatleasing 2026"));
            await on(new(Page: "https://www.kia.com/se/privatleasing"));
            foreach (var piece in Found.Chunk(7)) await on(new(Text: new string(piece)));
            return new(Found);
        };
        var h = await _b.Say("look up options for cars to lease and give me the best ones");
        Assert.Equal("What can it cost a month?", h.Text);
        Assert.Equal(["Under 2,500 kr", "Under 4,000 kr", "Just look it up"], h.Choices);
        h = await _b.Say("around 3000 kr"); // my own words are fine
        Assert.Equal("Electric?", h.Text);
        h = await _b.Say("Yes");

        Assert.Equal(["Searching for privatleasing 2026", "Reading kia.com"], h.Doing);
        Assert.StartsWith("Take the Kia", h.Text); // what it said before the search is gone
        Assert.DoesNotContain("SOURCES", string.Concat(h.Lines.Select(l => l.Text)));
        Assert.Equal([new Source("Kia Sverige", "https://www.kia.com/se/privatleasing")], h.Card("sources").Items!.Cast<Source>()); // only real web addresses
        var job = _b.Claude.Jobs[^1];
        Assert.Contains("- What can it cost a month? around 3000 kr\n- Electric? Yes", job.Prompt);
        Assert.Equal(["WebSearch", "WebFetch"], job.Tools); // what reads web pages gets no hands

        var t = _b.State().GetProperty("thoughts")[0];
        Assert.Equal(("Options for cars to lease", "Take the Kia, it's the cheapest one.", false), (t.GetProperty("title").GetString(), t.GetProperty("sub").GetString(), t.GetProperty("ready").GetBoolean())); // I've seen it
    }

    [Fact]
    public async Task Just_look_it_up_skips_the_questions()
    {
        _b.Claude.Questions = """{"questions":[{"q":"What can it cost?","choices":["A","B"]},{"q":"When?","choices":["A","B"]}]}""";
        _b.Claude.Work = (_, _, _) => Say(Found);
        await _b.Say("look up cars to lease");
        Assert.StartsWith("Take the Kia", (await _b.Say("Just look it up")).Text);
    }

    [Fact]
    public async Task A_new_command_wins_over_the_question()
    {
        _b.Claude.Questions = """{"questions":[{"q":"What can it cost?","choices":["A","B"]}]}""";
        await _b.Say("look up cars to lease");
        Assert.StartsWith("I'll remind you", (await _b.Say("remind me tomorrow at 5 to call home")).Text);
        Assert.Equal("Cars to lease", _b.State().GetProperty("thoughts")[0].GetProperty("title").GetString()); // the look-up is still there for later
    }

    [Fact]
    public async Task A_thought_is_looked_up_by_itself()
    {
        _b.Claude.Work = (_, _, _) => Say(Found);
        var h = await _b.Say("I want to look at leasing a car");
        Assert.Contains("I'm looking it up now", h.Text);
        await _b.Worker.IdleAsync();
        var t = _b.State().GetProperty("thoughts")[0];
        Assert.True(t.GetProperty("ready").GetBoolean());
        Assert.StartsWith("Take the Kia", t.GetProperty("found").GetString());
        Assert.Contains("Leasing a car (ready to look at)", (await _b.Say("show my thoughts")).Text);
        _b.Jarvis.Touch(t.GetProperty("id").GetInt64(), "seen");
        Assert.False(_b.State().GetProperty("thoughts")[0].GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task Saying_it_twice_keeps_one_of_it()
    {
        _b.Claude.Work = (_, _, _) => Say(Found);
        await _b.Say("I want to look at leasing a car");
        await _b.Worker.IdleAsync();
        Assert.StartsWith("You have that one already, and it's ready", (await _b.Say("I want to look at leasing a car")).Text);
        await _b.Say("look up cars to lease");
        await _b.Say("look up cars to lease");
        await _b.Say("Idea: a quiet mode for the app");
        Assert.StartsWith("You have that one already.", (await _b.Say("Idea: a quiet mode for the app")).Text);
        Assert.Equal(3, _b.State().GetProperty("thoughts").GetArrayLength());
        Assert.Equal(0, _b.State().GetProperty("more").GetInt32());
    }

    [Fact]
    public async Task Ten_a_day_and_then_it_asks()
    {
        _b.Settings.LooksPerDay = 1;
        _b.Claude.Work = (_, _, _) => Say(Found);
        await _b.Say("I want to look at leasing a car");
        await _b.Worker.IdleAsync();
        Assert.Contains("I'll do this one tomorrow", (await _b.Say("I want to look at a new screen")).Text);
        var h = await _b.Say("look up trains to Stockholm");
        Assert.Equal(["Do it anyway", "Tomorrow"], h.Choices);
        Assert.StartsWith("Take the Kia", (await _b.Say("Do it anyway")).Text);

        // The day after, it does the one that was waiting.
        var before = _b.Claude.Jobs.Count;
        _b.Now = _b.Now.AddDays(1);
        await _b.Jarvis.TickAsync();
        Assert.Contains("new screen", _b.Claude.Jobs.Skip(before).Single().Prompt);
    }

    [Theory]
    [InlineData(ClaudeProblem.SignedOut, "claude auth login")]
    [InlineData(ClaudeProblem.LimitReached, "used up for now")]
    [InlineData(ClaudeProblem.Missing, "isn't installed")]
    public async Task When_Claude_cant_it_says_why_and_keeps_it(ClaudeProblem problem, string says)
    {
        _b.Claude.Problem = problem;
        var h = await _b.Say("look up cars to lease");
        Assert.Contains(says, h.Problem);
        Assert.EndsWith("It's saved under Thoughts, and I'll do it as soon as I can.", h.Problem);
        Assert.Equal(problem == ClaudeProblem.SignedOut, _b.State().GetProperty("signedOut").GetBoolean());

        // An hour later it works again, and it isn't forgotten.
        _b.Claude.Problem = ClaudeProblem.None;
        _b.Claude.Work = (_, _, _) => Say(Found);
        _b.Now = _b.Now.AddMinutes(61);
        await _b.Jarvis.TickAsync();
        Assert.True(_b.State().GetProperty("thoughts")[0].GetProperty("ready").GetBoolean());
        Assert.False(_b.State().GetProperty("signedOut").GetBoolean());
    }

    [Fact]
    public async Task It_gives_up_after_three_tries()
    {
        _b.Claude.Work = (_, _, _) => Task.FromResult(new ClaudeAnswer("", ClaudeProblem.TooSlow));
        await _b.Say("I want to look at leasing a car");
        await _b.Worker.IdleAsync();
        for (var i = 0; i < 5; i++) { _b.Now = _b.Now.AddMinutes(61); await _b.Jarvis.TickAsync(); }
        Assert.Equal(3, _b.Claude.Jobs.Count);
    }

    [Fact]
    public async Task Stop_stops_and_a_closed_page_doesnt()
    {
        var started = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        _b.Claude.Work = async (_, on, ct) =>
        {
            await on(new(Search: "cars"));
            started.TrySetResult();
            try { await go.Task.WaitAsync(ct); } catch (OperationCanceledException) { return new("", ClaudeProblem.Stopped); }
            return new(Found);
        };
        var saying = _b.Say("look up cars to lease");
        await started.Task;
        Assert.True(_b.State().GetProperty("thoughts")[0].GetProperty("looking").GetBoolean());
        _b.Jarvis.Stop();
        Assert.Equal("Stopped. It's saved under Thoughts.", (await saying).Problem);

        // Closing the page leaves it running.
        started = new();
        using var page = new CancellationTokenSource();
        var watching = _b.Jarvis.SayAsync("look up trains to Stockholm", _ => Task.CompletedTask, ct: page.Token);
        await started.Task;
        page.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watching);
        go.SetResult();
        await _b.Worker.IdleAsync();
        Assert.True(_b.State().GetProperty("thoughts")[0].GetProperty("ready").GetBoolean());
    }

    // ---- Questions ----

    [Fact]
    public async Task A_question_goes_to_Claude_and_isnt_kept()
    {
        _b.Claude.Work = (_, _, _) => Say("A hash index finds one value fast.");
        Assert.Equal("A hash index finds one value fast.", (await _b.Say("what is a hash index?")).Text);
        Assert.Equal(0, _b.State().GetProperty("thoughts").GetArrayLength());
        await _b.Say("why is that?");
        Assert.Contains("You said: A hash index finds one value fast.", _b.Claude.Jobs[^1].Prompt); // it knows what "that" is
    }

    [Fact]
    public async Task My_calendar_and_notes_never_go_to_Claude()
    {
        _b.Cal.Put("Doctor about my knee", new(2026, 12, 25, 10, 0, 0));
        _b.Claude.Work = (_, _, _) => Say("It depends.");
        Assert.Contains("Doctor about my knee", (await _b.Say("what do I have tomorrow?")).Cards.SelectMany(c => c.Items!).Select(i => i.ToString()).Aggregate("", (a, b) => a + b));
        await _b.Say("Today I learnt that my cousin moved to Oslo");
        await _b.Say("what is a hash index?");
        await _b.Say("I want to look at leasing a car");
        await _b.Worker.IdleAsync();
        Assert.Equal(2, _b.Claude.Jobs.Count);
        Assert.All(_b.Claude.Jobs, j => { Assert.DoesNotContain("knee", j.Prompt + j.System); Assert.DoesNotContain("Oslo", j.Prompt + j.System); });
    }

    [Fact]
    public async Task Without_Claude_the_Mac_answers()
    {
        _b.Claude.Problem = ClaudeProblem.SignedOut;
        var h = await _b.Say("what is a hash index?");
        Assert.StartsWith("An answer from the Mac.\n\nThis is from the AI on your Mac", h.Text);
        _b.Ai.Down = true;
        Assert.StartsWith("I couldn't answer that", (await _b.Say("what is a hash index?")).Problem);
    }

    // ---- Websites ----

    Task<ClaudeAnswer> Write(ClaudeJob job, string html)
    {
        File.WriteAllText(Path.Combine(job.Folder, "index.html"), html);
        return Say("Done, a page for a barbershop. The prices are made up.");
    }

    [Fact]
    public async Task A_website_is_built_changed_and_put_back()
    {
        _b.Claude.Work = (job, _, _) => Write(job, "<h1>One</h1>");
        var site = (await _b.Say("create a website for a barbershop")).Card("site");
        Assert.Equal(("sites/barbershop/", "Only on your Mac. It isn't online"), (site.Url, site.Sub));
        var page = Path.Combine(_b.Home.Sites, "barbershop", "index.html");
        var job = _b.Claude.Jobs[^1];
        Assert.Equal(["Read", "Write", "Edit"], job.Tools);
        Assert.All(job.Allowed, a => Assert.Contains($"(/{Path.Combine(_b.Home.Sites, "barbershop")}/**)", a)); // its own folder and nothing else

        _b.Claude.Work = (j, _, _) => Write(j, "<h1>Two</h1>");
        site = (await _b.Say("make the header darker")).Card("site");
        Assert.Equal("<h1>Two</h1>", File.ReadAllText(page));
        await _b.Jarvis.UndoAsync(site.Undo!.Value);
        Assert.Equal("<h1>One</h1>", File.ReadAllText(page));

        // A change that goes wrong leaves it as it was.
        _b.Claude.Work = async (j, _, _) => { await Write(j, "<h1>Half</h1>"); return new("", ClaudeProblem.TooSlow); };
        Assert.EndsWith("The website is as it was.", (await _b.Say("change the background to green")).Problem);
        Assert.Equal("<h1>One</h1>", File.ReadAllText(page));

        // And something that has nothing to do with it isn't a change.
        await _b.Say("dentist on 7 January at 2");
        Assert.Single(_b.Cal.Added);
    }

    [Fact]
    public async Task A_website_that_didnt_work_says_so()
    {
        _b.Claude.Work = (_, _, _) => Say("All done!"); // but there's no page
        var h = await _b.Say("create a website for a barbershop");
        Assert.EndsWith("Ask me again when you want me to try once more.", h.Problem);
        Assert.Empty(Directory.GetDirectories(_b.Home.Sites));
        _b.Now = _b.Now.AddHours(2);
        await _b.Jarvis.TickAsync(); // a website isn't built again by itself
        Assert.Single(_b.Claude.Jobs, j => j.Tools.Length > 0);
    }

    [Fact]
    public async Task From_the_phone_button_nothing_waits()
    {
        _b.Claude.Work = (_, _, _) => Say(Found);
        var h = await _b.Say("look up cars to lease", quick: true);
        Assert.Contains("it'll be under Thoughts when it's ready", h.Text);
        await _b.Worker.IdleAsync();
        Assert.True(_b.State().GetProperty("thoughts")[0].GetProperty("ready").GetBoolean());
    }
}

public class PromptTests
{
    [Fact]
    public void Reads_the_questions_whatever_is_around_them()
    {
        var q = Prompts.ReadQuestions("```json\n{\"questions\":[{\"q\":\"How big?\",\"choices\":[\"Small\",\"Big\",\"Big\",7]},{\"q\":\"\",\"choices\":[\"A\",\"B\"]},{\"q\":\"Only one?\",\"choices\":[\"A\"]},5]}\n```");
        Assert.Equal(("How big?", 2), (Assert.Single(q).Ask, q[0].Choices.Count));
        Assert.Empty(Prompts.ReadQuestions("I have no questions."));
        Assert.Empty(Prompts.ReadQuestions("{ broken"));
        Assert.Empty(Prompts.ReadQuestions("{\"questions\":\"none\"}"));
    }

    [Theory]
    [InlineData("Text.\n\nSOURCES:\n- A | https://a.se/x\n* [B](https://b.se/)\n3. https://c.se/page.\nno address", "A=https://a.se/x B=https://b.se/ c.se=https://c.se/page")]
    [InlineData("Text.\n\n**KÄLLOR:**\n- A | https://a.se/x", "A=https://a.se/x")]
    [InlineData("Text.\n\n## Sources\n- A | https://a.se/x", "A=https://a.se/x")]
    [InlineData("Text.", "")]
    public void Splits_the_pages_from_the_text(string answer, string expected)
    {
        var (text, sources) = Prompts.Split(answer);
        Assert.Equal("Text.", text);
        Assert.Equal(expected, string.Join(' ', sources.Select(s => $"{s.Title}={s.Url}")));
    }

    [Fact]
    public void The_list_of_pages_never_flashes_by()
    {
        const string answer = "One line.\n\nSOURCES:\n- A | https://a.se";
        var most = Enumerable.Range(0, answer.Length + 1).Max(n => Prompts.Shown(answer[..n]));
        Assert.Equal("One line.", answer[..most].Trim());
    }
}

/// <summary>The real runner, with a small script in place of the claude command.</summary>
public sealed class ClaudeCommandTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("jarvis-claude").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    ClaudeCommand Script(string body)
    {
        var path = Path.Combine(_dir, "claude");
        File.WriteAllText(path, "#!/bin/sh\n" + body);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new(path);
    }

    ClaudeJob Job(int seconds = 20) => new("Be short.", "Hej på dig", _dir, "haiku", ["WebSearch", "WebFetch"], ["WebSearch"], 3, TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task Passes_on_what_it_does_and_gives_the_answer()
    {
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "not-for-you");
        var claude = Script("""
            read said
            echo '{"type":"system","subtype":"init"}'
            echo '{"type":"assistant","message":{"content":[{"type":"tool_use","name":"WebSearch","input":{"query":"cars"}}]}}'
            echo '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"Hi"}}}'
            echo 'not json'
            printf '%s\n' "$@" > args.txt
            echo "$said key=$ANTHROPIC_API_KEY home=$HOME" > seen.txt
            echo '{"type":"result","subtype":"success","is_error":false,"result":"Hi there "}'
            """);
        var steps = new List<ClaudeStep>();
        var a = await claude.RunAsync(Job(), s => { steps.Add(s); return Task.CompletedTask; });
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        Assert.Equal((true, "Hi there"), (a.Ok, a.Text));
        Assert.Equal([new(Search: "cars"), new(Text: "Hi")], steps);
        // My words go in by themselves, never on the command line. And a key can't slip in, so it's always my own plan.
        Assert.StartsWith("Hej på dig key= home=/", File.ReadAllText(Path.Combine(_dir, "seen.txt")));
        var args = File.ReadAllLines(Path.Combine(_dir, "args.txt"));
        Assert.DoesNotContain("Hej på dig", args);
        Assert.Equal(["WebSearch,WebFetch"], args.SkipWhile(x => x != "--tools").Skip(1).Take(1));
        foreach (var must in new[] { "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "dontAsk" }) Assert.Contains(must, args);
    }

    [Theory]
    [InlineData("Not logged in · Please run /login", ClaudeProblem.SignedOut)]
    [InlineData("Login expired · Please run /login", ClaudeProblem.SignedOut)]
    [InlineData("Failed to authenticate: OAuth session expired and could not be refreshed", ClaudeProblem.SignedOut)]
    [InlineData("You've hit your weekly limit · resets Saturday", ClaudeProblem.LimitReached)]
    [InlineData("Something else", ClaudeProblem.Other)]
    public async Task Knows_what_went_wrong(string says, ClaudeProblem problem)
    {
        var claude = Script($$"""echo '{"type":"result","subtype":"success","is_error":true,"result":"{{says.Replace("'", "'\\''")}}"}'""");
        Assert.Equal(problem, (await claude.RunAsync(Job())).Problem);
    }

    [Fact]
    public async Task Stops_with_everything_it_started()
    {
        var claude = Script("sleep 60 &\necho $! > child.txt\nwait\n");
        using var stop = new CancellationTokenSource(500);
        var began = DateTime.UtcNow;
        Assert.Equal(ClaudeProblem.Stopped, (await claude.RunAsync(Job(), null, stop.Token)).Problem);
        Assert.Equal(ClaudeProblem.TooSlow, (await claude.RunAsync(Job(1))).Problem);
        Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(10));
        var child = int.Parse(File.ReadAllText(Path.Combine(_dir, "child.txt")));
        await Task.Delay(200);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(child));
    }

    [Fact]
    public async Task Without_the_command_it_says_so() =>
        Assert.Equal(ClaudeProblem.Missing, (await new ClaudeCommand(Path.Combine(_dir, "nothing")).RunAsync(Job())).Problem);
}
