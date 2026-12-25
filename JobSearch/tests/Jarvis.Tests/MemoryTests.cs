using System.Net;
using System.Text;
using Jarvis.Core;

namespace Jarvis.Tests;

public sealed class NotesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("jarvis-notes").FullName;
    static readonly DateTime Now = new(2026, 12, 24, 19, 0, 0);
    Notes N => new(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Finds_a_note_by_its_words_and_subjects()
    {
        N.Add("A hash index can't do ranges.", ["databases", "databaser", "index"], Now);
        N.Add("Sara är allergisk mot nötter.", [], Now);
        N.Add("The library closes at 18 on Fridays.", ["library"], Now);
        Assert.Equal("A hash index can't do ranges.", Assert.Single(N.Find("Databaser: föreläsning")).Text); // another form of the word
        Assert.Equal("Sara är allergisk mot nötter.", Assert.Single(N.Find("Lunch with Sara")).Text);
        Assert.Empty(N.Find("Dentist"));
        Assert.Empty(N.Find("Study for the exam on Friday")); // only words that say nothing
    }

    [Fact]
    public void Reads_a_note_I_wrote_or_changed_myself()
    {
        File.WriteAllText(Path.Combine(_dir, "mine.md"), "Volvo has the longest warranty.");
        File.WriteAllText(Path.Combine(_dir, "empty.md"), "---\ndate: 2026-01-02\n---\n\n");
        Assert.Equal("Volvo has the longest warranty.", Assert.Single(N.All()).Text);
    }

    [Fact]
    public void Strange_text_makes_a_safe_file_name()
    {
        var a = N.Add("../../etc/passwd: \"hi\"?\nsecond line", ["a, b", "[c]"], Now);
        var b = N.Add("../../etc/passwd: \"hi\"?\nsecond line", [], Now);
        Assert.Equal(2, Directory.GetFiles(_dir).Length); // both here, and none anywhere else
        Assert.NotEqual(a.File, b.File);
        Assert.False(N.Remove("../outside.md"));
        Assert.True(N.Remove(a.File));
        Assert.Single(N.All());
    }
}

public sealed class StoreTests : IDisposable
{
    readonly Bench _b = new();
    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task Thoughts_come_later_get_done_and_go_away()
    {
        await _b.Say("I should read clean code");
        await _b.Say("Idea: a night mode for HeroFight");
        var id = Id(0);
        var undo = _b.Jarvis.Touch(id, "later")!.Value;
        Assert.Equal(1, Count());
        await _b.Jarvis.UndoAsync(undo);
        Assert.Equal(2, Count());

        for (var i = 0; i < 2; i++) { _b.Jarvis.Touch(id, "later"); _b.Now = _b.Now.AddDays(1); }
        Assert.Contains("Still want it?", _b.State().GetProperty("thoughts").EnumerateArray().Select(t => t.GetProperty("sub").GetString()));
        await _b.Jarvis.UndoAsync(_b.Jarvis.Touch(id, "done")!.Value);
        Assert.Equal(2, Count());
        _b.Jarvis.Touch(id, "done");
        Assert.Equal(1, Count());

        _b.Now = _b.Now.AddDays(20); // nobody touched the other one for two weeks
        await _b.Jarvis.TickAsync();
        Assert.Equal(0, Count());

        int Count() => _b.State().GetProperty("thoughts").GetArrayLength();
        long Id(int i) => _b.State().GetProperty("thoughts")[i].GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Shows_three_and_says_how_many_more()
    {
        for (var i = 1; i <= 5; i++) await _b.Say($"Idea: number {i}");
        var s = _b.State();
        Assert.Equal((3, 2), (s.GetProperty("thoughts").GetArrayLength(), s.GetProperty("more").GetInt32()));
        Assert.StartsWith("You have 5 thoughts:", (await _b.Say("show my thoughts")).Text);
    }

    [Fact]
    public async Task A_copy_every_day_and_only_the_last_fourteen()
    {
        await _b.Say("Today I learnt that a hash index can't do ranges");
        await _b.Jarvis.Background;
        Directory.CreateDirectory(Path.Combine(_b.Home.Backups, "mine")); // a folder that isn't Jarvis'
        for (var i = 0; i < 16; i++) { await _b.Jarvis.TickAsync(); await _b.Jarvis.TickAsync(); _b.Now = _b.Now.AddDays(1); }
        var dirs = Directory.GetDirectories(_b.Home.Backups).Select(d => Path.GetFileName(d)!).Order().ToList();
        Assert.Equal(15, dirs.Count);
        Assert.Equal(("2026-12-26", "mine"), (dirs[0], dirs[^1]));
        Assert.Single(Directory.GetFiles(Path.Combine(_b.Home.Backups, "2026-12-26", "notes")));
        using var copy = new JarvisStore(Path.Combine(_b.Home.Backups, "2026-12-26", "jarvis.db"));
        Assert.NotNull(copy.FindDeed(1));
    }
}

public class EarTests
{
    sealed class Whisper(params string[] answers) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = new StringContent(answers[Math.Min(Asked.Count, answers.Length) - 1], Encoding.UTF8, "application/json") };
        }
    }

    static readonly byte[] Sound = new byte[44 + 32_000 * 3];

    [Fact]
    public async Task Swedish_that_sounded_Norwegian_is_heard_again()
    {
        var w = new Whisper("""{"text":" Påminn meg i morgen","language":"norwegian"}""", """{"text":" Påminn mig imorgon","language":"swedish"}""");
        Assert.Equal("Påminn mig imorgon", await new Ear(new(w), "http://mac").HearAsync(Sound));
        Assert.Equal(2, w.Asked.Count);
        Assert.Contains("\r\n\r\nsv\r\n", w.Asked[1]);
    }

    [Fact]
    public async Task English_that_sounded_Polish_is_heard_again()
    {
        var w = new Whisper("""{"text":" Kość dziembalna.","language":"polish"}""", """{"text":" Push gym by an hour.","language":"english"}""");
        Assert.Equal("Push gym by an hour.", await new Ear(new(w), "http://mac").HearAsync(Sound));
        Assert.Contains("\r\n\r\nen\r\n", w.Asked[1]);
    }

    [Fact]
    public async Task Listens_properly_when_it_was_not_sure()
    {
        var w = new Whisper("""{"text":" Jimad 6.","language":"english","segments":[{"avg_logprob":-0.61}]}""", """{"text":" Gym at 6.","language":"english","segments":[{"avg_logprob":-0.31}]}""");
        Assert.Equal("Gym at 6.", await new Ear(new(w), "http://mac").HearAsync(Sound));
        Assert.Equal(2, w.Asked.Count);
        Assert.Contains("\r\n\r\n768\r\n", w.Asked[0]);
        Assert.Contains("\r\n\r\n1500\r\n", w.Asked[1]);

        w = new Whisper("""{"text":" Buy milk.","language":"english","segments":[{"avg_logprob":-0.12}]}""");
        Assert.Equal("Buy milk.", await new Ear(new(w), "http://mac").HearAsync(Sound));
        Assert.Single(w.Asked); // that was quick

        w = new Whisper("""{"text":" Well, I was thinking.","language":"english","segments":[{"avg_logprob":-0.7}]}""");
        Assert.Equal("Well, I was thinking.", await new Ear(new(w), "http://mac").HearAsync(new byte[44 + 32_000 * 40]));
        Assert.Single(w.Asked); // it has listened properly already
    }

    [Fact]
    public async Task Nothing_is_asked_about_half_a_second()
    {
        var w = new Whisper("{}");
        Assert.Equal("", await new Ear(new(w), "http://mac").HearAsync(new byte[2000]));
        Assert.Empty(w.Asked);
    }

    [Theory]
    [InlineData(" Remind me tomorrow. ", "Remind me tomorrow.")]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData("Thank you for watching!", "")]
    [InlineData("Undertexter från Amara.org-gemenskapen", "")]
    [InlineData("Tack.", "Tack.")]
    [InlineData("(music) Call home", "Call home")]
    public void Drops_what_nobody_said(string heard, string expected) => Assert.Equal(expected, Ear.Clean(heard));
}
