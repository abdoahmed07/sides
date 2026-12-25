using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Jarvis.Core;

public sealed record Source(string Title, string Url);

/// <summary>
/// A thought I said, with what was found about it. Look means the internet would help.
/// A website it built is kept the same way, with Url set.
/// </summary>
public sealed record Thought(long Id, string Title, string Text, DateTime Created, DateTime ShowFrom, int Later, bool Look,
    string State, string? Found, List<Source> Sources, string? Url, string? Problem, int Tries, bool Seen)
{
    public bool Ready => Found is not null;
}

/// <summary>Something Jarvis did, and what's needed to undo it.</summary>
public sealed record Deed(long Id, DateTime At, string Title, string Sub, string Kind, string Data, bool Undone, bool Quiet);

/// <summary>Jarvis' own small database: the thoughts, and the list of what it did.</summary>
public sealed partial class JarvisStore : IDisposable
{
    readonly SqliteConnection _db;

    public JarvisStore(string path)
    {
        _db = new SqliteConnection($"Data Source={path}");
        _db.Open();
        Run("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS thoughts (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                title     TEXT NOT NULL,
                text      TEXT NOT NULL,
                created   TEXT NOT NULL,
                show_from TEXT NOT NULL,
                later     INTEGER NOT NULL DEFAULT 0,
                look      INTEGER NOT NULL DEFAULT 0,
                state     TEXT NOT NULL DEFAULT 'open',
                found     TEXT,
                sources   TEXT,
                url       TEXT,
                problem   TEXT,
                tries     INTEGER NOT NULL DEFAULT 0,
                tried     TEXT,
                seen      INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS did (
                id     INTEGER PRIMARY KEY AUTOINCREMENT,
                at     TEXT NOT NULL,
                title  TEXT NOT NULL,
                sub    TEXT NOT NULL,
                kind   TEXT NOT NULL,
                data   TEXT NOT NULL,
                undone INTEGER NOT NULL DEFAULT 0,
                quiet  INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
        Run(StudyTables);
    }

    // ---- Thoughts ----

    public Thought AddThought(string title, string text, bool look, DateTime now, string? url = null)
    {
        var id = Convert.ToInt64(Scalar("INSERT INTO thoughts (title, text, created, show_from, look, url) VALUES ($t, $x, $n, $n, $l, $u) RETURNING id",
            ("$t", title), ("$x", text), ("$n", S(now)), ("$l", look ? 1 : 0), ("$u", url)));
        return FindThought(id)!;
    }

    /// <summary>An open one with the same name, so saying something twice doesn't make two of it.</summary>
    public Thought? SameThought(string title) =>
        ReadThoughts("state = 'open'").FirstOrDefault(t => t.Title.Equals(title, StringComparison.OrdinalIgnoreCase));

    public Thought? FindThought(long id) => ReadThoughts("id = $id", ("$id", id)).FirstOrDefault();

    /// <summary>All the open ones that have come back by now: ready ones first, then the newest.</summary>
    public List<Thought> OpenThoughts(DateTime now) =>
        [.. ReadThoughts("state = 'open' AND show_from <= $n", ("$n", S(now))).OrderByDescending(t => t.Ready && !t.Seen).ThenByDescending(t => t.Created)];

    /// <summary>The ones still waiting to be looked up, that haven't been tried lately.</summary>
    public List<Thought> Waiting(DateTime triedBefore) =>
        ReadThoughts("state = 'open' AND look = 1 AND found IS NULL AND tries < 3 AND created < $t AND (tried IS NULL OR tried < $t)", ("$t", S(triedBefore)));

    /// <summary>The last website that was built or changed.</summary>
    public Thought? LastSite(DateTime since) => ReadThoughts("url IS NOT NULL AND tried >= $s AND tried = (SELECT MAX(tried) FROM thoughts WHERE url IS NOT NULL AND state != 'gone')", ("$s", S(since))).FirstOrDefault();

    public List<Thought> SearchThoughts(string words) =>
        [.. ReadThoughts("state != 'gone'").Where(t => Notes.Words(words).Any(w => Notes.Words(t.Title + " " + t.Text).Any(x => Notes.Same(w, x)))).Take(5)];

    public void SetState(long id, string state) => Run("UPDATE thoughts SET state = $s WHERE id = $id", ("$s", state), ("$id", id));
    public void SetLater(long id, DateTime from, int later) => Run("UPDATE thoughts SET show_from = $f, later = $l WHERE id = $id", ("$f", S(from)), ("$l", later), ("$id", id));
    public void SetLook(long id, bool look) => Run("UPDATE thoughts SET look = $l, tries = 0, problem = NULL WHERE id = $id", ("$l", look ? 1 : 0), ("$id", id));
    public void SetTried(long id, DateTime now) => Run("UPDATE thoughts SET tried = $n WHERE id = $id", ("$n", S(now)), ("$id", id));
    public void SetSeen(long id) => Run("UPDATE thoughts SET seen = 1 WHERE id = $id", ("$id", id));
    public void SetText(long id, string text) => Run("UPDATE thoughts SET text = $t WHERE id = $id", ("$t", text), ("$id", id));

    public void SetFound(long id, string found, List<Source> sources, string? url = null) =>
        Run("UPDATE thoughts SET found = $f, sources = $s, url = $u, problem = NULL, seen = 0 WHERE id = $id", ("$f", found), ("$s", JsonSerializer.Serialize(sources)), ("$u", url), ("$id", id));

    /// <summary>It didn't work. A try only counts when trying again won't help by itself.</summary>
    public void SetProblem(long id, string problem, bool counts) =>
        Run("UPDATE thoughts SET problem = $p, tries = tries + $n WHERE id = $id", ("$p", problem), ("$n", counts ? 1 : 0), ("$id", id));

    /// <summary>Puts away thoughts I haven't touched for two weeks, and answers I've read for three days. They can still be found.</summary>
    public int PutAwayOld(DateTime now) => Run("UPDATE thoughts SET state = 'away' WHERE state = 'open' AND (show_from < $w OR (seen = 1 AND show_from < $r))",
        ("$w", S(now.AddDays(-14))), ("$r", S(now.AddDays(-3))));

    List<Thought> ReadThoughts(string where, params (string, object?)[] ps)
    {
        using var c = Cmd($"SELECT id, title, text, created, show_from, later, look, state, found, sources, url, problem, tries, seen FROM thoughts WHERE {where} ORDER BY id DESC", ps);
        using var r = c.ExecuteReader();
        var list = new List<Thought>();
        while (r.Read())
            list.Add(new Thought(r.GetInt64(0), r.GetString(1), r.GetString(2), D(r.GetString(3)), D(r.GetString(4)), r.GetInt32(5), r.GetInt32(6) == 1, r.GetString(7),
                Text(r, 8), r.IsDBNull(9) ? [] : JsonSerializer.Deserialize<List<Source>>(r.GetString(9)) ?? [], Text(r, 10), Text(r, 11), r.GetInt32(12), r.GetInt32(13) == 1));
        return list;
    }

    // ---- What it did ----

    /// <summary>Quiet ones can be undone but aren't listed: that's when I tapped something myself.</summary>
    public long Log(string title, string sub, string kind, object data, DateTime now, bool quiet = false) => Convert.ToInt64(Scalar(
        "INSERT INTO did (at, title, sub, kind, data, quiet) VALUES ($a, $t, $s, $k, $d, $q) RETURNING id",
        ("$a", S(now)), ("$t", title), ("$s", sub), ("$k", kind), ("$d", JsonSerializer.Serialize(data)), ("$q", quiet ? 1 : 0)));

    public Deed? FindDeed(long id) => ReadDeeds("id = $id", 1, ("$id", id)).FirstOrDefault();
    public List<Deed> DeedsSince(DateTime since, int most) => ReadDeeds("quiet = 0 AND at >= $s", most, ("$s", S(since)));
    /// <summary>The last thing that can still be undone, if it isn't long ago.</summary>
    public Deed? LastDeed(DateTime since) => ReadDeeds("undone = 0 AND kind != 'none' AND at >= $s", 1, ("$s", S(since))).FirstOrDefault();
    public void SetUndone(long id) => Run("UPDATE did SET undone = 1 WHERE id = $id", ("$id", id));

    List<Deed> ReadDeeds(string where, int most, params (string, object?)[] ps)
    {
        using var c = Cmd($"SELECT id, at, title, sub, kind, data, undone, quiet FROM did WHERE {where} ORDER BY id DESC LIMIT {most}", ps);
        using var r = c.ExecuteReader();
        var list = new List<Deed>();
        while (r.Read())
            list.Add(new Deed(r.GetInt64(0), D(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6) == 1, r.GetInt32(7) == 1));
        return list;
    }

    // ---- Small things ----

    public string? this[string key]
    {
        get => Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) as string;
        set
        {
            if (value is null) Run("DELETE FROM meta WHERE key = $k", ("$k", key));
            else Run("INSERT INTO meta VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$k", key), ("$v", value));
        }
    }

    public bool Paused { get => this["paused"] == "1"; set => this["paused"] = value ? "1" : null; }

    public int LooksToday(DateTime now) => int.TryParse(this[$"looks {now:yyyy-MM-dd}"], out var n) ? n : 0;
    public void CountLook(DateTime now) => this[$"looks {now:yyyy-MM-dd}"] = (LooksToday(now) + 1).ToString();

    /// <summary>A whole copy of the database in another file, also while it's in use.</summary>
    public void CopyTo(string path) => Run("VACUUM INTO $p", ("$p", path));

    static string S(DateTime d) => d.ToString("s", CultureInfo.InvariantCulture);
    static DateTime D(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture);
    static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    SqliteCommand Cmd(string sql, params (string, object?)[] ps)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    int Run(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); return c.ExecuteNonQuery(); }
    object? Scalar(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); var v = c.ExecuteScalar(); return v is DBNull ? null : v; }

    public void Dispose() => _db.Dispose();
}
