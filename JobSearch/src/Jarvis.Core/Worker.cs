using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Jarvis.Core;

/// <summary>A look-up, a website or an answer that Claude is working on. Thought is where the result is kept, 0 for an answer.</summary>
public sealed class Job(long thought, string title)
{
    public long Thought { get; } = thought;
    public string Title { get; } = title;
    public CancellationTokenSource Stop { get; } = new();
    /// <summary>What to show if someone is watching. Nobody has to be.</summary>
    public Channel<Line> Lines { get; } = Channel.CreateUnbounded<Line>();
    public Task Done { get; set; } = Task.CompletedTask;
    public bool Ok { get; set; }
}

/// <summary>
/// The long jobs. They run by themselves, so I can close the page and find the result later.
/// Look-ups and websites go one at a time, a question doesn't have to wait for them.
/// </summary>
public sealed class Worker(JarvisHome home, Func<JarvisSettings> settings, IClaude claude, Func<DateTime> clock)
{
    readonly SemaphoreSlim _one = new(1, 1);
    readonly ConcurrentDictionary<long, Job> _jobs = [];

    JarvisStore Open() => new(home.Database);

    public bool Busy(long thought) => _jobs.ContainsKey(thought);
    public Job? Find(long thought) => _jobs.GetValueOrDefault(thought);

    public void Stop(long thought) => Find(thought)?.Stop.Cancel();
    public void StopAll() { foreach (var j in _jobs.Values) j.Stop.Cancel(); }

    /// <summary>For the tests: waits until nothing is running.</summary>
    public Task IdleAsync() => Task.WhenAll(_jobs.Values.Select(j => j.Done));

    /// <summary>Set after Claude said I'm not signed in, until it works again.</summary>
    public bool SignedOut { get { using var store = Open(); return store["signed out"] == "1"; } }

    public async Task<List<Prompts.Question>?> QuestionsAsync(string request, bool build, CancellationToken ct)
    {
        var a = await claude.RunAsync(Prompts.Questions(request, build, home.Work, settings()), null, ct);
        Note(a);
        return a.Problem is ClaudeProblem.SignedOut or ClaudeProblem.Missing or ClaudeProblem.LimitReached ? null : Prompts.ReadQuestions(a.Text);
    }

    /// <summary>Looks up a thought and keeps the result with it.</summary>
    public Job Look(Thought t) => Start(new Job(t.Id, t.Title), async (job, store) =>
    {
        store.CountLook(clock());
        store.SetTried(t.Id, clock());
        var a = await RunAsync(job, Prompts.Look(t.Text, home.Work, settings(), clock()));
        if (!a.Ok) { Failed(job, store, a); return; }
        var (text, sources) = Prompts.Split(a.Text);
        store.SetFound(t.Id, text, sources);
        store.Log($"Looked up {t.Title}", "It's under Thoughts", "none", new { }, clock());
        if (sources.Count > 0) Show(job, new() { Card = Card.Sources(sources) });
        job.Ok = true;
    });

    /// <summary>Builds a website in its own new folder.</summary>
    public Job Build(Thought t) => Start(new Job(t.Id, t.Title), async (job, store) =>
    {
        store.CountLook(clock());
        store.SetTried(t.Id, clock());
        var slug = Sites.NewSlug(home.Sites, t.Title);
        var folder = Path.Combine(home.Sites, slug);
        Directory.CreateDirectory(folder);
        var a = await RunAsync(job, Prompts.Build(t.Text, folder, settings()));
        if (a.Ok && !File.Exists(Path.Combine(folder, "index.html"))) a = new("", ClaudeProblem.Other, "There was no page in the folder afterwards.");
        if (!a.Ok)
        {
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            Failed(job, store, a, "It's saved under Thoughts. Ask me again when you want me to try once more.");
            return;
        }
        store.SetFound(t.Id, a.Text, [], $"sites/{slug}/");
        store.Log($"Built {t.Title}", "It's under Thoughts", "none", new { }, clock());
        Show(job, new() { Card = new("site") { Title = t.Title, Sub = "Only on your Mac. It isn't online", Url = $"sites/{slug}/" } });
        job.Ok = true;
    });

    /// <summary>Changes a website it built. The old one is kept, so it can be undone.</summary>
    public Job Change(Thought t, string slug, string request) => Start(new Job(t.Id, t.Title), async (job, store) =>
    {
        store.CountLook(clock());
        store.SetTried(t.Id, clock());
        var old = Sites.Keep(home.Sites, slug, clock());
        var a = await RunAsync(job, Prompts.Change(request, Path.Combine(home.Sites, slug), settings()));
        if (!a.Ok) { Sites.PutBack(home.Sites, slug, old); Failed(job, store, a, "The website is as it was."); return; }
        var undo = store.Log($"Changed {t.Title}", request, "site", new SiteChange(slug, old), clock());
        Show(job, new() { Card = new("site") { Title = t.Title, Sub = "Changed", Url = $"sites/{slug}/", Undo = undo } });
        job.Ok = true;
    });

    /// <summary>Answers a question right away. It isn't kept anywhere.</summary>
    public Job Answer(string question, IReadOnlyList<Said> before, Func<Task<string>> onThisMac)
    {
        var job = new Job(0, question);
        job.Done = Task.Run(async () =>
        {
            try
            {
                var a = await RunAsync(job, Prompts.Answer(question, before, home.Work, settings(), clock()));
                if (a.Ok)
                {
                    if (Prompts.Split(a.Text).Sources is { Count: > 0 } sources) Show(job, new() { Card = Card.Sources(sources) });
                    job.Ok = true;
                }
                else if (a.Problem is ClaudeProblem.Stopped) { }
                else
                {
                    // The AI on this Mac knows less and can't look anything up, but it's always there.
                    Show(job, new() { Doing = "Asking the AI on your Mac" });
                    var text = await onThisMac();
                    Show(job, new() { Clear = true });
                    Show(job, new() { Text = $"{text.Trim()}\n\nThis is from the AI on your Mac, which can't look things up. {Why(a)}" });
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Show(job, new() { Problem = "I couldn't answer that just now. Try again in a moment." }); }
            finally { job.Lines.Writer.TryComplete(); }
        });
        return job;
    }

    Job Start(Job job, Func<Job, JarvisStore, Task> work)
    {
        if (!_jobs.TryAdd(job.Thought, job)) return _jobs.GetValueOrDefault(job.Thought) ?? job;
        job.Done = Task.Run(async () =>
        {
            var mine = false;
            try
            {
                if (!await _one.WaitAsync(0))
                {
                    Show(job, new() { Doing = "Finishing something else first" });
                    await _one.WaitAsync(job.Stop.Token);
                }
                mine = true;
                using var store = Open();
                await work(job, store);
            }
            catch (OperationCanceledException) { using var store = Open(); Failed(job, store, new("", ClaudeProblem.Stopped)); }
            catch (Exception e) when (e is not OutOfMemoryException) { using var store = Open(); Failed(job, store, new("", ClaudeProblem.Other, e.Message)); }
            finally
            {
                if (mine) _one.Release();
                _jobs.TryRemove(job.Thought, out _);
                job.Lines.Writer.TryComplete();
            }
        });
        return job;
    }

    /// <summary>Runs Claude and shows what it does and writes while it's at it.</summary>
    async Task<ClaudeAnswer> RunAsync(Job job, ClaudeJob what)
    {
        var (text, shown) = ("", 0);
        var a = await claude.RunAsync(what, step =>
        {
            if (step.Text is { Length: > 0 } piece)
            {
                text += piece;
                var upTo = Prompts.Shown(text);
                if (upTo > shown) { Show(job, new() { Text = text[shown..upTo] }); shown = upTo; }
            }
            else
            {
                // What it wrote before a search was only thinking out loud.
                if (shown > 0) Show(job, new() { Clear = true });
                (text, shown) = ("", 0);
                if (step.Search is { } q) Show(job, new() { Doing = $"Searching for {q}" });
                else if (step.Page is { } url) Show(job, new() { Doing = $"Reading {Prompts.Host(url)}" });
                else if (step.File is { } file) Show(job, new() { Doing = $"Working on {Path.GetFileName(file)}" });
            }
            return Task.CompletedTask;
        }, job.Stop.Token);
        Note(a);
        if (a.Ok)
        {
            var end = Prompts.Split(a.Text).Text;
            if (end != text[..shown].Trim())
            {
                if (shown > 0) Show(job, new() { Clear = true });
                Show(job, new() { Text = end });
            }
        }
        else if (shown > 0) Show(job, new() { Clear = true });
        return a;
    }

    static void Show(Job job, Line line) => job.Lines.Writer.TryWrite(line);

    void Note(ClaudeAnswer a)
    {
        if (a.Ok || a.Problem == ClaudeProblem.SignedOut) { using var store = Open(); store["signed out"] = a.Ok ? null : "1"; }
    }

    static void Failed(Job job, JarvisStore store, ClaudeAnswer a, string? kept = null)
    {
        if (a.Problem == ClaudeProblem.Stopped)
        {
            store.SetLook(job.Thought, false);
            Show(job, new() { Problem = $"Stopped. {kept ?? "It's saved under Thoughts."}" });
            return;
        }
        // Being signed out or out of Claude for now isn't the thought's fault, so it doesn't count as a try.
        store.SetProblem(job.Thought, Why(a), counts: a.Problem is ClaudeProblem.TooSlow or ClaudeProblem.Other);
        Show(job, new() { Problem = $"{Why(a)} {kept ?? (a.Problem is ClaudeProblem.TooSlow or ClaudeProblem.Other ? "It's saved under Thoughts, and I'll try again in an hour." : "It's saved under Thoughts, and I'll do it as soon as I can.")}" });
    }

    /// <summary>What went wrong, and what I can do about it.</summary>
    public static string Why(ClaudeAnswer a) => a.Problem switch
    {
        ClaudeProblem.SignedOut => "I'm not signed in to Claude on your Mac yet. Open Terminal, type claude auth login and press Enter.",
        ClaudeProblem.Missing => "Claude isn't installed on your Mac, so I can't look things up.",
        ClaudeProblem.LimitReached => "Your Claude plan is used up for now.",
        ClaudeProblem.TooSlow => "It took too long, so I stopped.",
        _ => "Something went wrong on the way.",
    };
}

/// <summary>What's needed to undo a change to a website.</summary>
public sealed record SiteChange(string Slug, string Old);

/// <summary>The websites it built: one folder each, with the old versions in .old.</summary>
public static class Sites
{
    public static string NewSlug(string dir, string title)
    {
        var plain = new string([.. title.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        var words = plain.Split('-', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not ("website" or "webpage" or "hemsida" or "for" or "a" or "an" or "the" or "en" or "ett" or "till")).Take(5);
        var slug = string.Join('-', words);
        if (slug.Length == 0) slug = "site";
        var name = slug;
        for (var n = 2; Directory.Exists(Path.Combine(dir, name)); n++) name = $"{slug}-{n}";
        return name;
    }

    /// <summary>Copies the site as it is now, and says where.</summary>
    public static string Keep(string dir, string slug, DateTime now)
    {
        var name = Path.Combine(".old", $"{slug} {now:yyyy-MM-dd HHmmss}");
        var old = name;
        for (var n = 2; Directory.Exists(Path.Combine(dir, old)); n++) old = $"{name} {n}";
        Copy(Path.Combine(dir, slug), Path.Combine(dir, old));
        return old;
    }

    public static void PutBack(string dir, string slug, string old)
    {
        var (site, from) = (Path.Combine(dir, slug), Path.Combine(dir, old));
        if (!Directory.Exists(from)) throw new InvalidOperationException("The old version isn't there anymore.");
        if (Directory.Exists(site)) Directory.Delete(site, recursive: true);
        Copy(from, site);
    }

    public static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(from)) Copy(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
