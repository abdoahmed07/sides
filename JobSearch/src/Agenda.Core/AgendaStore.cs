using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Agenda.Core;

/// <summary>An event this app added, so I can see what came from the phone and undo it.</summary>
public sealed record Added(long Id, string Uid, string CalendarId, string Href, string Title, DateTime Start, bool AllDay,
    string Source, DateTime AddedAt, bool Undone);

/// <summary>An event I ticked off as done. It's gone from the calendar; Ics keeps it so Undo can put it back.</summary>
public sealed record DoneEvent(long Id, string CalendarId, string Href, string Title, DateTime Start, bool AllDay, DateTime DoneAt,
    [property: System.Text.Json.Serialization.JsonIgnore] string Ics);

/// <summary>
/// A small SQLite file next to the settings. The events themselves live in iCloud.
/// This only remembers which phone emails were handled, what was added, and my last calendar.
/// </summary>
public sealed class AgendaStore : IDisposable
{
    readonly SqliteConnection _db;

    public AgendaStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Run("""
            CREATE TABLE IF NOT EXISTS handled_mail (message_id TEXT PRIMARY KEY, handled TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS added (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                uid         TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                href        TEXT NOT NULL,
                title       TEXT NOT NULL,
                start       TEXT NOT NULL,
                all_day     INTEGER NOT NULL,
                source      TEXT NOT NULL,
                added_at    TEXT NOT NULL,
                undone      INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS done (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                calendar_id TEXT NOT NULL,
                href        TEXT NOT NULL,
                title       TEXT NOT NULL,
                start       TEXT NOT NULL,
                all_day     INTEGER NOT NULL,
                ics         TEXT NOT NULL,
                done_at     TEXT NOT NULL,
                undone      INTEGER NOT NULL DEFAULT 0,
                removed     INTEGER NOT NULL DEFAULT 0
            );
            """);
        // Files from before "removed" was added.
        if (Scalar("SELECT 1 FROM pragma_table_info('done') WHERE name = 'removed'") is null)
            Run("ALTER TABLE done ADD COLUMN removed INTEGER NOT NULL DEFAULT 0");
    }

    public static AgendaStore OpenFile(string path) => new($"Data Source={path}");

    public bool Handled(string messageId) => Scalar("SELECT 1 FROM handled_mail WHERE message_id = $m", ("$m", messageId)) is not null;

    public void SetHandled(string messageId, DateTime now) =>
        Run("INSERT OR IGNORE INTO handled_mail VALUES ($m, $t)", ("$m", messageId), ("$t", now.ToString("s")));

    public long Log(EventItem e, string source, DateTime now) => Convert.ToInt64(Scalar("""
        INSERT INTO added (uid, calendar_id, href, title, start, all_day, source, added_at)
        VALUES ($u, $c, $h, $t, $s, $a, $src, $now) RETURNING id
        """, ("$u", e.Uid), ("$c", e.CalendarId), ("$h", e.Href), ("$t", e.Title), ("$s", e.Start.ToString("s")),
        ("$a", e.AllDay ? 1 : 0), ("$src", source), ("$now", now.ToString("s")))!);

    public void SetUndone(long id) => Run("UPDATE added SET undone = 1 WHERE id = $id", ("$id", id));

    public Added? Find(long id) => Recent(1000).FirstOrDefault(a => a.Id == id);

    /// <summary>What this app added lately, newest first.</summary>
    public List<Added> Recent(int limit = 20)
    {
        using var c = Cmd("SELECT id, uid, calendar_id, href, title, start, all_day, source, added_at, undone FROM added ORDER BY id DESC LIMIT $l", ("$l", limit));
        using var r = c.ExecuteReader();
        var list = new List<Added>();
        while (r.Read())
            list.Add(new Added(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                DateTime.Parse(r.GetString(5), CultureInfo.InvariantCulture), r.GetInt64(6) == 1, r.GetString(7),
                DateTime.Parse(r.GetString(8), CultureInfo.InvariantCulture), r.GetInt64(9) == 1));
        return list;
    }

    /// <summary>
    /// Remembers an event I ticked off, with its .ics so Undo can put it back.
    /// Removed is for one I took out because it isn't happening: that's not something I did.
    /// </summary>
    public long LogDone(EventItem e, string ics, DateTime now, bool removed = false) => Convert.ToInt64(Scalar("""
        INSERT INTO done (calendar_id, href, title, start, all_day, ics, done_at, removed)
        VALUES ($c, $h, $t, $s, $a, $ics, $now, $r) RETURNING id
        """, ("$c", e.CalendarId), ("$h", e.Href), ("$t", e.Title), ("$s", e.Start.ToString("s")),
        ("$a", e.AllDay ? 1 : 0), ("$ics", ics), ("$now", now.ToString("s")), ("$r", removed ? 1 : 0))!);

    /// <summary>What I ticked off since this time and didn't undo, newest first.</summary>
    public List<DoneEvent> DoneSince(DateTime since) => ReadDone("removed = 0 AND done_at >= $s", ("$s", since.ToString("s")));

    public DoneEvent? FindDone(long id) => ReadDone("id = $id", ("$id", id)).FirstOrDefault();

    List<DoneEvent> ReadDone(string where, (string, object?) p)
    {
        using var c = Cmd($"SELECT id, calendar_id, href, title, start, all_day, done_at, ics FROM done WHERE undone = 0 AND {where} ORDER BY id DESC", p);
        using var r = c.ExecuteReader();
        var list = new List<DoneEvent>();
        while (r.Read())
            list.Add(new DoneEvent(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                DateTime.Parse(r.GetString(4), CultureInfo.InvariantCulture), r.GetInt64(5) == 1,
                DateTime.Parse(r.GetString(6), CultureInfo.InvariantCulture), r.GetString(7)));
        return list;
    }

    public void SetDoneUndone(long id) => Run("UPDATE done SET undone = 1 WHERE id = $id", ("$id", id));

    public string? LastCalendar
    {
        get => Scalar("SELECT value FROM meta WHERE key = 'last_calendar'") as string;
        set => Run("INSERT INTO meta VALUES ('last_calendar', $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$v", value ?? ""));
    }

    public DateTime? LastMailCheck
    {
        get => Scalar("SELECT value FROM meta WHERE key = 'last_mail'") is string s ? DateTime.Parse(s, CultureInfo.InvariantCulture) : null;
        set => Run("INSERT INTO meta VALUES ('last_mail', $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$v", value?.ToString("s") ?? ""));
    }

    SqliteCommand Cmd(string sql, params (string, object?)[] ps)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    void Run(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); c.ExecuteNonQuery(); }
    object? Scalar(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); var v = c.ExecuteScalar(); return v is DBNull ? null : v; }

    public void Dispose() => _db.Dispose();
}
