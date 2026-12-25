using System.Text;
using System.Text.Json;
using Agenda.Core;
using Jarvis.Core;
using JobSearch.Core.Letters;

namespace Jarvis.Tests;

/// <summary>A calendar in memory. The real one is never touched.</summary>
public sealed class FakeCalendar : ICalendar
{
    public List<EventItem> Events { get; } = [];
    public List<EventDraft> Added { get; } = [];
    public bool Down { get; set; }
    readonly Dictionary<long, EventItem> _taken = [];
    int _n;

    public EventItem Put(string title, DateTime start, double hours = 1, string? location = null, bool recurring = false, bool allDay = false)
    {
        var e = new EventItem($"uid-{++_n}", "home", $"https://cal/{_n}.ics", "\"1\"", title, start, allDay ? start.Date.AddDays(1) : start.AddHours(hours), allDay, location, null, recurring);
        Events.Add(e);
        return e;
    }

    void Check() { if (Down) throw new CalendarException("iCloud didn't answer."); }

    public Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default)
    {
        Check();
        Assert.True((to - from).TotalDays <= 120, "the calendar app refuses more than 120 days");
        return Task.FromResult(Events.Where(e => e.Start < to && e.End > from).OrderBy(e => e.Start).ToList());
    }

    public Task<EventItem> AddAsync(EventDraft d, CancellationToken ct = default)
    {
        Check();
        Assert.Null(d.Problem());
        Added.Add(d);
        var e = new EventItem($"uid-{++_n}", "home", $"https://cal/{_n}.ics", "\"1\"", d.Title, d.Start, d.End, d.AllDay, d.Location, d.Notes, d.Repeat is not null);
        Events.Add(e);
        return Task.FromResult(e);
    }

    public Task ChangeAsync(EventItem e, EventDraft d, CancellationToken ct = default)
    {
        Check();
        var i = Events.FindIndex(x => x.Href == e.Href);
        if (i < 0) throw new CalendarException("The event was deleted somewhere else.");
        Events[i] = Events[i] with { Title = d.Title, Start = d.Start, End = d.End, AllDay = d.AllDay, Location = d.Location, Notes = d.Notes };
        return Task.CompletedTask;
    }

    public Task<long> RemoveAsync(EventItem e, CancellationToken ct = default)
    {
        Check();
        var there = Events.Single(x => x.Href == e.Href);
        Events.Remove(there);
        _taken[_taken.Count + 1] = there;
        return Task.FromResult((long)_taken.Count);
    }

    public Task PutBackAsync(long id, CancellationToken ct = default) { Check(); Events.Add(_taken[id]); return Task.CompletedTask; }
    public Task DeleteAsync(EventItem e, CancellationToken ct = default) { Check(); Events.RemoveAll(x => x.Href == e.Href); return Task.CompletedTask; }
}

/// <summary>A Jobs app that only remembers what it was told.</summary>
public sealed class FakeJobs : IJobs
{
    public JobsNow Now { get; set; } = new(true, true, "08:30", null, false, 3, 2, [], new(0, null, 0));
    public List<string> Told { get; } = [];
    public bool Down { get; set; }

    public Task<JobsNow> NowAsync(CancellationToken ct = default) => Down ? throw new JobsException("Your Jobs app isn't running on the Mac.") : Task.FromResult(Now);
    public Task StartAsync(TimeOnly? time, CancellationToken ct = default) { Told.Add($"start {time:HH:mm}".Trim()); return Task.CompletedTask; }
    public Task StopAsync(CancellationToken ct = default) { Told.Add("stop"); return Task.CompletedTask; }
    public Task TimeAsync(TimeOnly time, CancellationToken ct = default) { Told.Add($"time {time:HH:mm}"); return Task.CompletedTask; }
}

/// <summary>Instead of the AI on this Mac: answers what the test says, and remembers what it was asked.</summary>
public sealed class FakeUnderstand : IUnderstand
{
    public Dictionary<string, List<Step>> Steps { get; } = [];
    public List<string> Asked { get; } = [];
    public List<string> Subjects { get; set; } = [];
    public bool Down { get; set; }

    public Task<List<Step>> ReadAsync(string message, IReadOnlyList<Said> before, string? asked, CancellationToken ct = default)
    {
        if (Down) throw new LetterException("The local AI isn't running.");
        Asked.Add(message);
        return Task.FromResult(Steps.GetValueOrDefault(message) ?? []);
    }

    public Task<string> AnswerAsync(string question, CancellationToken ct = default) => Down ? throw new LetterException("The local AI isn't running.") : Task.FromResult("An answer from the Mac.");
    public Task<List<string>> SubjectsAsync(string note, CancellationToken ct = default) => Down ? throw new LetterException("The local AI isn't running.") : Task.FromResult(Subjects);
}

/// <summary>Instead of Claude: gives the test's answers, and never touches the internet or my plan.</summary>
public sealed class FakeClaude : IClaude
{
    public List<ClaudeJob> Jobs { get; } = [];
    public string Questions { get; set; } = """{"questions":[]}""";
    public Func<ClaudeJob, Func<ClaudeStep, Task>, CancellationToken, Task<ClaudeAnswer>> Work { get; set; } = (_, _, _) => Task.FromResult(new ClaudeAnswer("Done."));
    public ClaudeProblem Problem { get; set; }

    public async Task<ClaudeAnswer> RunAsync(ClaudeJob job, Func<ClaudeStep, Task>? on = null, CancellationToken ct = default)
    {
        lock (Jobs) Jobs.Add(job);
        if (Problem != ClaudeProblem.None) return new("", Problem);
        if (job.Tools.Length == 0) return new(Questions);
        return await Work(job, on ?? (_ => Task.CompletedTask), ct);
    }
}

/// <summary>A whole Jarvis with pretend hands, in its own folder. It's Thursday evening, 24 December 2026.</summary>
public sealed class Bench : IDisposable
{
    public JarvisHome Home { get; } = new(Path.Combine(Path.GetTempPath(), $"jarvis-{Guid.NewGuid():N}"));
    public DateTime Now { get; set; } = new(2026, 12, 24, 19, 0, 0);
    public FakeCalendar Cal { get; } = new();
    public FakeJobs Jobs { get; } = new();
    public FakeUnderstand Ai { get; } = new();
    public FakeClaude Claude { get; } = new();
    public JarvisSettings Settings { get; } = new();
    public Worker Worker { get; }
    public Assistant Jarvis { get; }

    public Bench()
    {
        foreach (var d in new[] { Home.Dir, Home.Notes, Home.Sites, Home.Work, Home.Backups }) Directory.CreateDirectory(d);
        Worker = new(Home, () => Settings, Claude, () => Now);
        Jarvis = new(Home, () => Settings, Cal, Jobs, Ai, Worker, () => Now);
    }

    public JarvisStore Store() => new(Home.Database);

    /// <summary>Says something and gives back everything that came: the text, the cards and the problem.</summary>
    public async Task<Heard> Say(string message, bool quick = false)
    {
        var h = new Heard();
        await Jarvis.SayAsync(message, l => { h.Take(l); return Task.CompletedTask; }, quick);
        return h;
    }

    public JsonElement State() => JsonSerializer.SerializeToElement(Jarvis.State(), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Home.Dir, recursive: true); } catch (IOException) { }
    }
}

public sealed class Heard
{
    readonly StringBuilder _text = new();
    public List<Line> Lines { get; } = [];
    public List<Card> Cards { get; } = [];
    public string? Problem { get; private set; }
    public string Text => _text.ToString().Trim();
    public string[] Choices => Cards.LastOrDefault(c => c.Kind == "choices")?.Items?.Cast<string>().ToArray() ?? [];
    public IEnumerable<string> Doing => Lines.Select(l => l.Doing).OfType<string>();

    public void Take(Line l)
    {
        Lines.Add(l);
        if (l.Clear == true) _text.Clear();
        _text.Append(l.Text);
        if (l.Card is not null) Cards.Add(l.Card);
        Problem = l.Problem ?? Problem;
    }

    public Card Card(string kind) => Assert.Single(Cards, c => c.Kind == kind);
}

/// <summary>Stands in for the local model that writes questions.</summary>
public sealed class FakeMaker : IQuestionMaker
{
    public List<string> Read { get; } = [];
    public bool Down { get; set; }
    public Func<string, List<Asked>> Make { get; set; } = _ => [];
    public Task<List<Asked>> MakeAsync(string text, CancellationToken ct = default)
    {
        if (Down) throw new JobSearch.Core.Letters.LetterException("The local AI isn't running.");
        Read.Add(text);
        return Task.FromResult(Make(text));
    }
}
