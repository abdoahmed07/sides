using System.Globalization;
using System.Text.RegularExpressions;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;
using Microsoft.Data.Sqlite;

namespace JobSearch.Core.People;

/// <summary>
/// Why I'm writing: about a job I applied to, to apply by email, to ask about a job that fits, to ask someone
/// behind another tech job if they can help me find one, or to send an open application.
/// They go in this order, so the open ones are last: they're the only ones that never close.
/// </summary>
public enum OutreachKind { FollowUp, Apply, Ask, Other, Open }

/// <summary>Ready waits for me to press Send. Queued has a time. Sending is only while it goes out.</summary>
public enum OutreachStatus { Ready, Queued, Sending, Sent, Failed, Skipped }

/// <summary>An email to one person about one job. The greeting and my name are added when it goes.</summary>
/// <param name="Person">The fingerprint of their address. The address itself is read from the ad when the email goes.</param>
/// <param name="Cv">Attach my CV.</param>
public sealed record Outreach(
    string AdId, OutreachKind Kind, Language Language, string Subject, string Body, string Person, bool Cv = true,
    OutreachStatus Status = OutreachStatus.Ready, DateTime? SendAt = null, DateTime? SentAt = null, string? MessageId = null, string? Problem = null)
{
    /// <summary>The email is an application, so I've applied when it has gone.</summary>
    public bool IsApplication => Kind is OutreachKind.Apply or OutreachKind.Open;
}

/// <summary>The emails on the People page, in the same SQLite file as the ads. No names, addresses or phone numbers.</summary>
public sealed class OutreachStore : IDisposable
{
    readonly SqliteConnection _db;

    public OutreachStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Exec("""
            CREATE TABLE IF NOT EXISTS outreach (
                ad_id      TEXT PRIMARY KEY,
                kind       TEXT NOT NULL,
                language   TEXT NOT NULL,
                subject    TEXT NOT NULL,
                body       TEXT NOT NULL,
                person     TEXT NOT NULL,
                cv         INTEGER NOT NULL,
                status     TEXT NOT NULL,
                send_at    TEXT,
                sent_at    TEXT,
                message_id TEXT,
                problem    TEXT,
                created    TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS outreach_person ON outreach(person) WHERE status != 'Skipped';
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
    }

    public static OutreachStore OpenFile(string path) => new($"Data Source={path}");

    const string Columns = "ad_id, kind, language, subject, body, person, cv, status, send_at, sent_at, message_id, problem";

    /// <summary>Saves a new email. False if the job has one already, or the person does: nobody gets two.</summary>
    public bool Add(Outreach o, DateTime now) => Exec("""
        INSERT OR IGNORE INTO outreach (ad_id, kind, language, subject, body, person, cv, status, problem, created)
        VALUES ($id, $k, $l, $s, $b, $p, $cv, $st, $pr, $now)
        """, ("$id", o.AdId), ("$k", o.Kind.ToString()), ("$l", o.Language.ToString()), ("$s", o.Subject), ("$b", o.Body),
        ("$p", o.Person), ("$cv", o.Cv ? 1 : 0), ("$st", o.Status.ToString()), ("$pr", o.Problem), ("$now", Text(now))) == 1;

    /// <summary>Every email, in the order they were written.</summary>
    public List<Outreach> All() => Query($"SELECT {Columns} FROM outreach ORDER BY created, rowid");

    public Outreach? Find(string adId) => Query($"SELECT {Columns} FROM outreach WHERE ad_id = $id", ("$id", adId)).SingleOrDefault();

    /// <summary>The next email whose time has come. None for a while after the last one, so they don't go in a burst.</summary>
    public Outreach? NextDue(DateTime now) => Query($"""
        SELECT {Columns} FROM outreach WHERE status = 'Queued' AND send_at <= $now
          AND NOT EXISTS (SELECT 1 FROM outreach WHERE sent_at > $pause)
        ORDER BY send_at LIMIT 1
        """, ("$now", Text(now)), ("$pause", Text(now - SendPlan.Gap))).SingleOrDefault();

    /// <summary>My changes, or a new text because I've applied since. Not after it's gone.</summary>
    public bool SetText(string adId, OutreachKind kind, string subject, string body) => Exec(
        "UPDATE outreach SET kind = $k, subject = $s, body = $b WHERE ad_id = $id AND status NOT IN ('Sending', 'Sent')",
        ("$k", kind.ToString()), ("$s", subject), ("$b", body), ("$id", adId)) == 1;

    /// <param name="problem">Why it didn't go the first time, when it gets another.</param>
    public bool Queue(string adId, DateTime at, string? problem = null) => Exec(
        "UPDATE outreach SET status = 'Queued', send_at = $at, problem = $p WHERE ad_id = $id AND status IN ('Ready', 'Queued', 'Failed')",
        ("$at", Text(at)), ("$p", problem), ("$id", adId)) == 1;

    /// <summary>Takes an email off the queue, skips it or gets it back. Never one that's gone, or one to someone who has another.</summary>
    public bool Set(string adId, OutreachStatus status, string? problem = null) => Exec(
        "UPDATE OR IGNORE outreach SET status = $st, send_at = NULL, problem = $p WHERE ad_id = $id AND status NOT IN ('Sending', 'Sent')",
        ("$st", status.ToString()), ("$p", problem), ("$id", adId)) == 1;

    /// <summary>Takes a queued email to send it. False if something else got there first, so it can't go twice.</summary>
    public bool Start(string adId) => Exec("UPDATE outreach SET status = 'Sending' WHERE ad_id = $id AND status = 'Queued'", ("$id", adId)) == 1;

    /// <summary>What happened to the email I started sending.</summary>
    public void Finish(string adId, OutreachStatus status, DateTime now, string? messageId = null, string? problem = null) => Exec(
        "UPDATE outreach SET status = $st, sent_at = $at, message_id = $m, problem = $p WHERE ad_id = $id AND status = 'Sending'",
        ("$st", status.ToString()), ("$at", status == OutreachStatus.Sent ? Text(now) : null), ("$m", messageId), ("$p", problem), ("$id", adId));

    /// <summary>The app stopped in the middle of sending these, so nobody knows if they went. They aren't sent again.</summary>
    public int CloseUnfinished() => Exec(
        "UPDATE outreach SET status = 'Failed', problem = 'The app stopped while sending this one, so it may have gone. Look in Sent in Mail.' WHERE status = 'Sending'");

    /// <summary>The email of mine that this one answers: it says so itself, or it comes from the same address.</summary>
    public Outreach? AnsweredBy(MailHeader h) => Query($"""
        SELECT {Columns} FROM outreach WHERE status = 'Sent' AND (message_id = $m OR person IN ($f, $r))
        ORDER BY message_id = $m DESC LIMIT 1
        """, ("$m", h.InReplyTo?.Trim('<', '>', ' ') ?? ""), ("$f", MailStore.Fingerprint(h.FromAddress.ToLowerInvariant())),
        ("$r", MailStore.Fingerprint((h.ReplyTo ?? "").ToLowerInvariant()))).SingleOrDefault();

    /// <summary>The mail server says that an email didn't arrive. Returns which one, by the address in the text.</summary>
    public Outreach? CameBack(string text)
    {
        foreach (Match m in Regex.Matches(text, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"))
        {
            var o = Query($"SELECT {Columns} FROM outreach WHERE status = 'Sent' AND person = $p", ("$p", MailStore.Fingerprint(m.Value.ToLowerInvariant()))).SingleOrDefault();
            if (o is null) continue;
            Exec("UPDATE outreach SET status = 'Failed', problem = $pr WHERE ad_id = $id",
                ("$pr", "The mail server says it didn't arrive. Its answer in your inbox says why."), ("$id", o.AdId));
            return o;
        }
        return null;
    }

    /// <summary>When I last looked for people behind new jobs.</summary>
    public DateTime? LastLook { get => Time(Meta("outreach_last_look")); set => SetMeta("outreach_last_look", Text(value!.Value)); }

    /// <summary>I've said that new emails may go without me pressing Send.</summary>
    public bool Auto { get => Meta("outreach_auto") == "1"; set => SetMeta("outreach_auto", value ? "1" : "0"); }

    string? Meta(string key) => Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) as string;
    void SetMeta(string key, string value) =>
        Exec("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v", ("$k", key), ("$v", value));

    static string Text(DateTime t) => t.ToString("s");
    static DateTime? Time(object? s) => s is string t ? DateTime.Parse(t, CultureInfo.InvariantCulture) : null;

    List<Outreach> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Outreach>();
        string? Opt(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (r.Read())
            list.Add(new Outreach(
                r.GetString(0), Enum.Parse<OutreachKind>(r.GetString(1)), Enum.Parse<Language>(r.GetString(2)), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetInt64(6) == 1, Enum.Parse<OutreachStatus>(r.GetString(7)), Time(Opt(8)), Time(Opt(9)), Opt(10), Opt(11)));
        return list;
    }

    SqliteCommand Command(string sql, (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    int Exec(string sql, params (string, object?)[] args) { using var c = Command(sql, args); return c.ExecuteNonQuery(); }
    object? Scalar(string sql, params (string, object?)[] args) { using var c = Command(sql, args); return c.ExecuteScalar(); }

    public void Dispose() => _db.Dispose();
}
