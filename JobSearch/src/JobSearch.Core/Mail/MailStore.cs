using System.Globalization;
using Microsoft.Data.Sqlite;

namespace JobSearch.Core.Mail;

/// <summary>A job email as it's saved on this Mac.</summary>
public sealed record StoredMail(
    long Id, string MessageId, string Folder, string? FromName, string FromAddress, string? ReplyTo,
    string Subject, DateTime Received, string Body, string? AdId, string? Why, MailKind Kind,
    string Summary, string? Draft, bool Done, DateTime Added, bool Sure = true)
{
    /// <summary>Where a reply goes.</summary>
    public string ReplyAddress => ReplyTo ?? FromAddress;

    /// <summary>Kinds I should act on soon.</summary>
    public bool Important => Kind is MailKind.Interview or MailKind.Test or MailKind.Offer or MailKind.Apply or MailKind.Question or MailKind.Contact;
}

/// <summary>
/// Job emails, in the same SQLite file as the ads. Emails that aren't about jobs
/// are never saved, only a fingerprint so they aren't checked twice.
/// </summary>
public sealed class MailStore : IDisposable
{
    readonly SqliteConnection _db;

    public MailStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Run("""
            CREATE TABLE IF NOT EXISTS mails (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                message_id   TEXT NOT NULL UNIQUE,
                folder       TEXT NOT NULL,
                from_name    TEXT,
                from_address TEXT NOT NULL,
                reply_to     TEXT,
                subject      TEXT NOT NULL,
                received     TEXT NOT NULL,
                body         TEXT NOT NULL,
                ad_id        TEXT,
                why          TEXT,
                kind         TEXT NOT NULL,
                summary      TEXT NOT NULL,
                draft        TEXT,
                done         INTEGER NOT NULL DEFAULT 0,
                added        TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS mail_skipped (fingerprint TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);

        // Files from before "sure" existed: everything there counts as sure.
        if (Convert.ToInt64(Scalar("SELECT COUNT(*) FROM pragma_table_info('mails') WHERE name = 'sure'")) == 0)
            Run("ALTER TABLE mails ADD COLUMN sure INTEGER NOT NULL DEFAULT 1");
    }

    public static MailStore OpenFile(string path) => new($"Data Source={path}");

    const string Columns = "id, message_id, folder, from_name, from_address, reply_to, subject, received, body, ad_id, why, kind, summary, draft, done, added, sure";

    /// <summary>True if this email is saved already, or was checked and isn't about a job.</summary>
    public bool Known(string messageId) =>
        Convert.ToInt64(Scalar("SELECT (SELECT COUNT(*) FROM mails WHERE message_id = $m) + (SELECT COUNT(*) FROM mail_skipped WHERE fingerprint = $f)",
            ("$m", messageId), ("$f", Fingerprint(messageId)))) > 0;

    /// <summary>Remembers that an email isn't about a job, without saving anything from it.</summary>
    public void Skip(string messageId) =>
        Exec("INSERT OR IGNORE INTO mail_skipped (fingerprint) VALUES ($f)", ("$f", Fingerprint(messageId)));

    internal static string Fingerprint(string messageId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(messageId)))[..32];

    public long Add(MailHeader h, string body, MailMatch? match, MailSort sort, DateTime now)
    {
        Exec($"""
            INSERT INTO mails (message_id, folder, from_name, from_address, reply_to, subject, received, body, ad_id, why, kind, summary, added, sure)
            VALUES ($mid, $f, $fn, $fa, $rt, $s, $r, $b, $ad, $why, $k, $sum, $now, $sure)
            """, ("$sure", match?.Sure is false ? 0 : 1),
            ("$mid", h.MessageId), ("$f", h.Folder), ("$fn", h.FromName), ("$fa", h.FromAddress), ("$rt", h.ReplyTo),
            ("$s", h.Subject), ("$r", h.Received.ToString("s")), ("$b", body), ("$ad", match?.Ad.Id), ("$why", match?.Why),
            ("$k", sort.Kind.ToString()), ("$sum", sort.Summary), ("$now", now.ToString("s")));
        return Convert.ToInt64(Scalar("SELECT last_insert_rowid()"));
    }

    /// <summary>Every saved job email, newest first.</summary>
    public List<StoredMail> All() => Query($"SELECT {Columns} FROM mails WHERE kind != 'NotJob' ORDER BY received DESC");

    public StoredMail? Find(long id) => Query($"SELECT {Columns} FROM mails WHERE id = $id", ("$id", id)).SingleOrDefault();

    /// <summary>The newest email for each job, for the job cards.</summary>
    public Dictionary<string, StoredMail> NewestByAd() => All()
        .Where(m => m.AdId is not null)
        .GroupBy(m => m.AdId!)
        .ToDictionary(g => g.Key, g => g.First());

    /// <summary>Links an email to a job, or unlinks it with null. I chose it, so it's sure.</summary>
    public bool Link(long id, string? adId, string? why) =>
        Exec("UPDATE mails SET ad_id = $ad, why = $why, sure = 1 WHERE id = $id", ("$ad", adId), ("$why", why), ("$id", id)) == 1;

    public bool SetKind(long id, MailKind kind) =>
        Exec("UPDATE mails SET kind = $k WHERE id = $id", ("$k", kind.ToString()), ("$id", id)) == 1;

    public bool SetDone(long id, bool done) =>
        Exec("UPDATE mails SET done = $d WHERE id = $id", ("$d", done ? 1 : 0), ("$id", id)) == 1;

    /// <summary>Marks the email with this Message-ID done or not, when it was ticked off in the inbox app. False if it isn't here.</summary>
    public bool SetDoneByMessageId(string messageId, bool done) =>
        Exec("UPDATE mails SET done = $d WHERE message_id = $m", ("$d", done ? 1 : 0), ("$m", messageId)) > 0;

    public bool SaveDraft(long id, string text) =>
        Exec("UPDATE mails SET draft = $t WHERE id = $id", ("$t", text), ("$id", id)) == 1;

    /// <summary>
    /// Deletes an email from the tool, never from the mailbox. Its fingerprint
    /// is kept so the next check doesn't read it in again.
    /// </summary>
    public bool Delete(long id)
    {
        if (Find(id) is not { } m) return false;
        Skip(m.MessageId);
        return Exec("DELETE FROM mails WHERE id = $id", ("$id", id)) == 1;
    }

    /// <summary>Emails I haven't dealt with yet.</summary>
    public int CountOpen() => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM mails WHERE done = 0 AND kind != 'NotJob'"));

    /// <summary>When the mail was last read without problems.</summary>
    public DateTime? LastCheck
    {
        get => Scalar("SELECT value FROM meta WHERE key = 'last_mail_check'") is string s ? DateTime.Parse(s, CultureInfo.InvariantCulture) : null;
        set => Exec("INSERT INTO meta (key, value) VALUES ('last_mail_check', $v) ON CONFLICT(key) DO UPDATE SET value = $v", ("$v", value!.Value.ToString("s")));
    }

    /// <summary>A one-time job has run (kept in the meta table).</summary>
    public bool Flag(string key) => Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) is not null;
    public void SetFlag(string key) => Exec("INSERT OR IGNORE INTO meta (key, value) VALUES ($k, '1')", ("$k", key));

    List<StoredMail> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<StoredMail>();
        string? Opt(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (r.Read())
            list.Add(new StoredMail(
                r.GetInt64(0), r.GetString(1), r.GetString(2), Opt(3), r.GetString(4), Opt(5), r.GetString(6),
                DateTime.Parse(r.GetString(7), CultureInfo.InvariantCulture), r.GetString(8), Opt(9), Opt(10),
                Enum.Parse<MailKind>(r.GetString(11)), r.GetString(12), Opt(13), r.GetInt64(14) == 1,
                DateTime.Parse(r.GetString(15), CultureInfo.InvariantCulture), r.GetInt64(16) == 1));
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
    void Run(string sql) => Exec(sql);

    public void Dispose() => _db.Dispose();
}
