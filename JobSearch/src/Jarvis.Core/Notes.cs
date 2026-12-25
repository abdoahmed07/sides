using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>Something I told Jarvis to remember. It's a small Markdown file I can read, change and delete myself.</summary>
public sealed record Note(string File, DateOnly Date, List<string> About, string Text);

/// <summary>
/// The notes in ~/.jarvis/notes. The files are all there is: no copy in a database, so what I change
/// in one counts right away. A few hundred small files take a few milliseconds to read.
/// </summary>
public sealed partial class Notes(string dir)
{
    public Note Add(string text, IEnumerable<string> about, DateTime now)
    {
        var name = FileName(text);
        var file = $"{now:yyyy-MM-dd} {name}.md";
        for (var n = 2; System.IO.File.Exists(Path.Combine(dir, file)); n++) file = $"{now:yyyy-MM-dd} {name} {n}.md";
        var note = new Note(file, DateOnly.FromDateTime(now), [.. about.Select(Tag).Where(a => a.Length > 0).Distinct()], text.Trim());
        Write(note);
        return note;
    }

    /// <summary>The subject words come a little later: the AI on this Mac thinks of them.</summary>
    public void SetAbout(string file, IEnumerable<string> about)
    {
        if (Read(Path.Combine(dir, file)) is { } n) Write(n with { About = [.. about.Select(Tag).Where(a => a.Length > 0).Distinct()] });
    }

    void Write(Note n) => System.IO.File.WriteAllText(Path.Combine(dir, n.File),
        $"---\ndate: {n.Date:yyyy-MM-dd}\nabout: [{string.Join(", ", n.About)}]\n---\n\n{n.Text}\n");

    /// <summary>Takes a note away. It's kept in the trash folder next to the others, never deleted for good.</summary>
    public bool Remove(string file)
    {
        var from = Path.Combine(dir, Path.GetFileName(file));
        if (!System.IO.File.Exists(from)) return false;
        var trash = Path.Combine(dir, ".trash");
        Directory.CreateDirectory(trash);
        System.IO.File.Move(from, Path.Combine(trash, Path.GetFileName(file)), overwrite: true);
        return true;
    }

    public List<Note> All() => !Directory.Exists(dir) ? [] :
        [.. Directory.EnumerateFiles(dir, "*.md").Select(Read).OfType<Note>().OrderByDescending(n => n.Date)];

    static Note? Read(string path)
    {
        string s;
        try { s = System.IO.File.ReadAllText(path); }
        catch (IOException) { return null; }
        var date = DateOnly.FromDateTime(System.IO.File.GetLastWriteTime(path));
        List<string> about = [];
        // A note I wrote myself may have no top part at all.
        if (Front().Match(s) is { Success: true } f)
        {
            s = s[f.Length..];
            foreach (var line in f.Groups[1].Value.Split('\n'))
            {
                if (line.StartsWith("date:") && DateOnly.TryParse(line[5..].Trim(), CultureInfo.InvariantCulture, out var d)) date = d;
                if (line.StartsWith("about:")) about = [.. line[6..].Trim(' ', '[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            }
        }
        return s.Trim().Length == 0 ? null : new Note(Path.GetFileName(path), date, about, s.Trim());
    }

    /// <summary>
    /// The notes that fit the words best, best first. A word that's in few notes counts for more, and
    /// a subject word counts double. Words match when they start the same: "databas" finds "databaser".
    /// </summary>
    public List<Note> Find(string words, int most = 2, double atLeast = 0.6)
    {
        var asked = Words(words);
        var all = All();
        if (asked.Count == 0 || all.Count == 0) return [];
        var read = all.Select(n => (Note: n, Text: Words(n.Text), About: Words(string.Join(' ', n.About)))).ToList();
        var rare = asked.ToDictionary(w => w, w =>
        {
            var hits = read.Count(r => r.Text.Any(x => Same(w, x)) || r.About.Any(x => Same(w, x)));
            return hits == 0 ? 0 : Math.Log((all.Count + 1.0) / hits);
        });
        return [.. read
            .Select(r => (r.Note, Score: asked.Sum(w => rare[w] * (r.About.Any(x => Same(w, x)) ? 2 : r.Text.Any(x => Same(w, x)) ? 1 : 0))))
            .Where(r => r.Score >= atLeast)
            .OrderByDescending(r => r.Score).ThenByDescending(r => r.Note.Date)
            .Take(most).Select(r => r.Note)];
    }

    /// <summary>The words that mean something: no small ones, no days.</summary>
    public static HashSet<string> Words(string s) =>
        [.. Word().Matches(s.ToLowerInvariant()).Select(m => m.Value).Where(w => (w.Length > 2 || w is "ai" or "c#" or "c") && !Small.Contains(w))];

    /// <summary>The same word, or two forms of it.</summary>
    public static bool Same(string a, string b)
    {
        if (a == b) return true;
        var n = Math.Min(a.Length, b.Length);
        if (n < 4) return false;
        var same = 0;
        while (same < n && a[same] == b[same]) same++;
        return same >= Math.Max(4, n - 1) && Math.Abs(a.Length - b.Length) <= 5;
    }

    static readonly HashSet<string> Small = [.. ("the and for that this with from what when where which who how why are was were has have had not can could will would should about into than then them they you your our out get got all any some more most very just also only " +
        "och att det den detta som för med från vad när var vilken vem hur varför inte kan kunde ska skulle har hade är blir blev till mot mellan eller men sen sedan också bara mer mest mycket någon något några alla mig min mitt mina dig din " +
        "today tomorrow week day idag imorgon vecka dag monday tuesday wednesday thursday friday saturday sunday måndag tisdag onsdag torsdag fredag lördag söndag " +
        "meeting möte study plugga exam tenta know learn learnt learned lärde").Split(' ')];

    static string Tag(string s) => s.Trim().Replace(",", " ").Replace("[", "").Replace("]", "").Replace("\n", " ");

    static string FileName(string text)
    {
        var s = Regex.Replace(text.Split('\n')[0], @"[\\/:*?""<>|#^\[\]]", " ").Trim(' ', '.');
        s = Regex.Replace(s, @"\s+", " ");
        if (s.Length > 60) s = s[..(s.LastIndexOf(' ', 60) is var i and > 20 ? i : 60)].TrimEnd();
        return s.Length == 0 ? "Note" : s;
    }

    [GeneratedRegex(@"\A---\n(.*?)\n---\n", RegexOptions.Singleline)] private static partial Regex Front();
    [GeneratedRegex(@"c#|[\p{L}\p{N}]+")] private static partial Regex Word();
}
