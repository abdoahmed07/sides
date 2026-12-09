using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Inbox.Core;

/// <summary>An email in a list: everything but the body.</summary>
public sealed record MailRow(
    long Id, string Folder, FolderKind Kind, string? FromName, string FromAddress, string Subject, DateTime Received,
    bool IsBulk, bool HasAttachments, bool? Important, string? JudgedBy, string? Category, string? Summary,
    bool? Mark, bool? SenderRule, bool Done, string? Snippet = null)
{
    /// <summary>Important after my own marks: this email first, then the sender, then the sorting.</summary>
    public bool IsImportant => Mark ?? SenderRule ?? Important ?? false;
}

/// <summary>One email with its text.</summary>
public sealed record MailFull(MailRow Row, string MessageId, List<string> To, string Body, List<string> Attachments,
    string? ReplyTo = null, string? Draft = null)
{
    /// <summary>Where a reply goes: the Reply-To address if there is one.</summary>
    public string ReplyAddress => string.IsNullOrWhiteSpace(ReplyTo) ? Row.FromAddress : ReplyTo;
}

public sealed record MailCounts(int All, int Important, int Unsorted, int Searchable);

/// <summary>
/// Every email that was read, in one SQLite file on this Mac, with a full-text
/// index for search. Nothing here is ever sent anywhere.
/// </summary>
public sealed class InboxStore : IDisposable
{
    readonly SqliteConnection _db;

    public InboxStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Run("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS mails (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                folder       TEXT NOT NULL,
                uidvalidity  INTEGER NOT NULL,
                uid          INTEGER NOT NULL,
                kind         TEXT NOT NULL,
                message_id   TEXT NOT NULL,
                from_name    TEXT,
                from_address TEXT NOT NULL,
                to_list      TEXT NOT NULL,
                subject      TEXT NOT NULL,
                received     TEXT NOT NULL,
                is_bulk      INTEGER NOT NULL,
                body         TEXT NOT NULL,
                attachments  TEXT NOT NULL,
                important    INTEGER,
                judged_by    TEXT,
                category     TEXT,
                summary      TEXT,
                mark         INTEGER,
                UNIQUE (folder, uidvalidity, uid)
            );
            CREATE INDEX IF NOT EXISTS mails_received ON mails (kind, received);
            CREATE VIRTUAL TABLE IF NOT EXISTS mails_fts USING fts5 (
                subject, people, body, attachments, tokenize = 'unicode61 remove_diacritics 2', prefix = '2 3');
            CREATE TABLE IF NOT EXISTS senders (address TEXT PRIMARY KEY, important INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS written_to (address TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS folders (name TEXT PRIMARY KEY, uidvalidity INTEGER NOT NULL, last_uid INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);

        // Columns added after the first version.
        foreach (var (name, type) in new[] { ("done", "INTEGER NOT NULL DEFAULT 0"), ("draft", "TEXT"), ("reply_to", "TEXT"), ("done_at", "TEXT") })
            if (Convert.ToInt64(Scalar($"SELECT COUNT(*) FROM pragma_table_info('mails') WHERE name = '{name}'")) == 0)
                Run($"ALTER TABLE mails ADD COLUMN {name} {type}");
    }

    public static InboxStore OpenFile(string path) => new($"Data Source={path}");

    // ---- Folders ----

    /// <summary>The highest uid read in a folder, or 0. A new uidvalidity means the server renumbered it, so it starts over.</summary>
    public uint LastUid(string folder, uint uidValidity)
    {
        using var cmd = Cmd("SELECT uidvalidity, last_uid FROM folders WHERE name = $n", ("$n", folder));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return 0;
        if ((uint)r.GetInt64(0) == uidValidity) return (uint)r.GetInt64(1);
        r.Close();
        Forget(folder);
        return 0;
    }

    public void SetLastUid(string folder, uint uidValidity, uint lastUid) =>
        Run("INSERT INTO folders VALUES ($n, $v, $u) ON CONFLICT (name) DO UPDATE SET uidvalidity = $v, last_uid = $u",
            ("$n", folder), ("$v", (long)uidValidity), ("$u", (long)lastUid));

    /// <summary>Removes a folder's emails, when the server renumbered it.</summary>
    public void Forget(string folder)
    {
        Run("DELETE FROM mails_fts WHERE rowid IN (SELECT id FROM mails WHERE folder = $f)", ("$f", folder));
        Run("DELETE FROM mails WHERE folder = $f", ("$f", folder));
        Run("DELETE FROM folders WHERE name = $f", ("$f", folder));
    }

    /// <summary>Uids already saved, so a check that stopped halfway doesn't download them again.</summary>
    public HashSet<uint> SavedUids(string folder, uint uidValidity)
    {
        using var cmd = Cmd("SELECT uid FROM mails WHERE folder = $f AND uidvalidity = $v", ("$f", folder), ("$v", (long)uidValidity));
        using var r = cmd.ExecuteReader();
        var set = new HashSet<uint>();
        while (r.Read()) set.Add((uint)r.GetInt64(0));
        return set;
    }

    // ---- Adding and sorting ----

    public long Add(Email e, FolderKind kind)
    {
        using var tx = _db.BeginTransaction();
        var id = Convert.ToInt64(Scalar("""
            INSERT INTO mails (folder, uidvalidity, uid, kind, message_id, from_name, from_address, to_list, subject,
                               received, is_bulk, body, attachments, reply_to)
            VALUES ($f, $v, $u, $k, $m, $fn, $fa, $to, $s, $r, $b, $body, $a, $rt)
            ON CONFLICT DO NOTHING
            RETURNING id
            """,
            ("$f", e.Folder), ("$v", (long)e.UidValidity), ("$u", (long)e.Uid), ("$k", kind.ToString()), ("$m", e.MessageId),
            ("$fn", e.FromName), ("$fa", e.FromAddress.ToLowerInvariant()), ("$to", string.Join(",", e.To).ToLowerInvariant()),
            ("$s", e.Subject), ("$r", Date(e.Received)), ("$b", e.IsBulk ? 1 : 0), ("$body", e.Body),
            ("$a", string.Join("\n", e.Attachments)), ("$rt", e.ReplyTo?.ToLowerInvariant())) ?? 0L);
        if (id > 0)
        {
            Run("INSERT INTO mails_fts (rowid, subject, people, body, attachments) VALUES ($id, $s, $p, $b, $a)",
                ("$id", id), ("$s", e.Subject), ("$p", $"{e.FromName} {e.FromAddress} {string.Join(" ", e.To)}"),
                ("$b", e.Body), ("$a", string.Join(" ", e.Attachments)));
            if (kind == FolderKind.Sent)
                foreach (var to in e.To)
                    Run("INSERT OR IGNORE INTO written_to VALUES ($a)", ("$a", to.ToLowerInvariant()));
        }
        tx.Commit();
        return id;
    }

    /// <summary>True if I've ever sent an email to this address.</summary>
    public bool WroteTo(string address) =>
        Scalar("SELECT 1 FROM written_to WHERE address = $a", ("$a", address.ToLowerInvariant())) is not null;

    /// <summary>Inbox emails not sorted yet, newest first.</summary>
    public List<MailFull> Unsorted(int limit = 50) =>
        Rows($"{Select} WHERE m.kind = 'Inbox' AND m.important IS NULL ORDER BY m.received DESC, m.id DESC LIMIT $l", full: true, ("$l", limit))
            .Cast<MailFull>().ToList();

    public void SetSorted(long id, bool important, string judgedBy, string? category, string? summary) =>
        Run("UPDATE mails SET important = $i, judged_by = $j, category = $c, summary = $s WHERE id = $id",
            ("$i", important ? 1 : 0), ("$j", judgedBy), ("$c", category), ("$s", summary), ("$id", id));

    // ---- My marks ----

    /// <summary>Done emails leave the important list but stay in Everything and in search.</summary>
    public bool SetDone(long id, bool done, DateTime? now = null) =>
        Run("UPDATE mails SET done = $d, done_at = $at WHERE id = $id",
            ("$d", done ? 1 : 0), ("$at", done ? (now ?? DateTime.Now).ToString("s") : null), ("$id", id)) > 0;

    /// <summary>Marks the email with this Message-ID done or not, when it was ticked off in the job site. False if it isn't here.</summary>
    public bool SetDoneByMessageId(string messageId, bool done, DateTime? now = null) =>
        Run("UPDATE mails SET done = $d, done_at = $at WHERE message_id = $m AND done != $d",
            ("$d", done ? 1 : 0), ("$at", done ? (now ?? DateTime.Now).ToString("s") : null), ("$m", messageId)) > 0;

    /// <summary>Whether the email with this Message-ID is done here, or null if it isn't here.</summary>
    public bool? DoneOf(string messageId) =>
        Scalar("SELECT done FROM mails WHERE message_id = $m LIMIT 1", ("$m", messageId)) is long d ? d == 1 : null;

    /// <summary>Emails I marked done since this time, newest first: who, what, and when.</summary>
    public List<(long Id, string From, string Subject, string? Summary, DateTime DoneAt)> DoneSince(DateTime since)
    {
        using var c = Cmd("""
            SELECT id, COALESCE(NULLIF(from_name, ''), from_address), subject, summary, done_at FROM mails
            WHERE done = 1 AND done_at >= $s ORDER BY done_at DESC
            """, ("$s", since.ToString("s")));
        using var r = c.ExecuteReader();
        var list = new List<(long, string, string, string?, DateTime)>();
        while (r.Read())
            list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                DateTime.Parse(r.GetString(4), System.Globalization.CultureInfo.InvariantCulture)));
        return list;
    }

    /// <summary>My reply draft for an email. Empty text removes it.</summary>
    public bool SaveDraft(long id, string? text) =>
        Run("UPDATE mails SET draft = $t WHERE id = $id", ("$t", string.IsNullOrWhiteSpace(text) ? null : text), ("$id", id)) > 0;

    /// <summary>Marks one email important or not, or clears my mark (null).</summary>
    public bool SetMark(long id, bool? important) =>
        Run("UPDATE mails SET mark = $m WHERE id = $id", ("$m", important is null ? null : important.Value ? 1 : 0), ("$id", id)) > 0;

    /// <summary>All email from this address is important (true), never important (false), or up to the sorting (null).</summary>
    public void SetSender(string address, bool? important)
    {
        address = address.ToLowerInvariant();
        if (important is null) Run("DELETE FROM senders WHERE address = $a", ("$a", address));
        else Run("INSERT INTO senders VALUES ($a, $i) ON CONFLICT (address) DO UPDATE SET important = $i",
            ("$a", address), ("$i", important.Value ? 1 : 0));
    }

    public bool? Sender(string address) => Scalar("SELECT important FROM senders WHERE address = $a", ("$a", address.ToLowerInvariant())) switch
    {
        long v => v == 1,
        _ => null,
    };

    // ---- Reading ----

    const string Select = """
        SELECT m.id, m.folder, m.kind, m.from_name, m.from_address, m.subject, m.received, m.is_bulk,
               m.attachments <> '', m.important, m.judged_by, m.category, m.summary, m.mark, s.important, m.done,
               m.message_id, m.to_list, m.body, m.attachments, m.reply_to, m.draft
        FROM mails m LEFT JOIN senders s ON s.address = m.from_address
        """;

    const string Effective = "COALESCE(m.mark, s.important, m.important, 0)";

    /// <summary>Inbox emails, newest first. Only the important ones if asked.</summary>
    public List<MailRow> List(bool onlyImportant, string? category = null, int limit = 50, int offset = 0) =>
        Rows($"""
            {Select} WHERE m.kind = 'Inbox' {(onlyImportant ? $"AND {Effective} = 1 AND m.done = 0" : "")}
            {(category is null ? "" : "AND m.category = $c")}
            ORDER BY m.received DESC, m.id DESC LIMIT $l OFFSET $o
            """, full: false, ("$l", limit), ("$o", offset), ("$c", category)).Cast<MailRow>().ToList();

    /// <summary>
    /// Searches every folder, sent mail too. Words match the start of words
    /// ("inter" finds "interview"), "quoted words" match together, and case
    /// and accents don't matter.
    /// </summary>
    public List<MailRow> Search(string query, bool onlyImportant = false, bool newestFirst = false, int limit = 50, int offset = 0)
    {
        var match = MatchQuery(query);
        if (match is null) return [];
        return Rows($"""
            SELECT m.id, m.folder, m.kind, m.from_name, m.from_address, m.subject, m.received, m.is_bulk,
                   m.attachments <> '', m.important, m.judged_by, m.category, m.summary, m.mark, s.important, m.done,
                   snippet(mails_fts, 2, char(1), char(2), '…', 14)
            FROM mails_fts f JOIN mails m ON m.id = f.rowid LEFT JOIN senders s ON s.address = m.from_address
            WHERE mails_fts MATCH $q {(onlyImportant ? $"AND m.kind = 'Inbox' AND {Effective} = 1" : "")}
            ORDER BY {(newestFirst ? "m.received DESC" : "bm25(mails_fts, 6.0, 3.0, 1.0, 2.0), m.received DESC")}
            LIMIT $l OFFSET $o
            """, full: false, snippet: true, ("$q", match), ("$l", limit), ("$o", offset)).Cast<MailRow>().ToList();
    }

    /// <summary>Turns what I typed into an FTS5 query, or null if there's nothing to search for.</summary>
    public static string? MatchQuery(string query)
    {
        var parts = new List<string>();
        foreach (Match m in Regex.Matches(query ?? "", "\"([^\"]+)\"|(\\S+)"))
        {
            if (m.Groups[1].Success)
            {
                var words = Words(m.Groups[1].Value);
                if (words.Length > 0) parts.Add("\"" + string.Join(" ", words) + "\"");
            }
            else
            {
                foreach (var w in Words(m.Groups[2].Value)) parts.Add("\"" + w + "\"*");
            }
        }
        return parts.Count == 0 ? null : string.Join(" ", parts);

        // Only letters and digits reach FTS5, so nothing I type can break the query.
        static string[] Words(string s) => Regex.Split(s, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();
    }

    public MailFull? Find(long id) =>
        Rows($"{Select} WHERE m.id = $id", full: true, ("$id", id)).Cast<MailFull>().FirstOrDefault();

    public List<string> Categories() =>
        Strings("SELECT category FROM mails WHERE kind = 'Inbox' AND category IS NOT NULL GROUP BY category ORDER BY COUNT(*) DESC");

    public MailCounts Counts() => new(
        Int("SELECT COUNT(*) FROM mails WHERE kind = 'Inbox'"),
        Int($"SELECT COUNT(*) FROM mails m LEFT JOIN senders s ON s.address = m.from_address WHERE m.kind = 'Inbox' AND {Effective} = 1 AND m.done = 0"),
        Int("SELECT COUNT(*) FROM mails WHERE kind = 'Inbox' AND important IS NULL"),
        Int("SELECT COUNT(*) FROM mails"));

    public DateTime? LastCheck
    {
        get => Scalar("SELECT value FROM meta WHERE key = 'last_check'") is string s
            ? DateTime.Parse(s, CultureInfo.InvariantCulture) : null;
        set => Run("INSERT INTO meta VALUES ('last_check', $v) ON CONFLICT (key) DO UPDATE SET value = $v",
            ("$v", value?.ToString("o", CultureInfo.InvariantCulture)));
    }

    // ---- Helpers ----

    IEnumerable<object> Rows(string sql, bool full, params (string, object?)[] ps) => Rows(sql, full, false, ps);

    IEnumerable<object> Rows(string sql, bool full, bool snippet, params (string, object?)[] ps)
    {
        using var cmd = Cmd(sql, ps);
        using var r = cmd.ExecuteReader();
        var list = new List<object>();
        while (r.Read())
        {
            var row = new MailRow(
                r.GetInt64(0), r.GetString(1), Enum.Parse<FolderKind>(r.GetString(2)), Str(r, 3), r.GetString(4), r.GetString(5),
                DateTime.Parse(r.GetString(6), CultureInfo.InvariantCulture), r.GetInt64(7) == 1, r.GetInt64(8) == 1,
                Bool(r, 9), Str(r, 10), Str(r, 11), Str(r, 12), Bool(r, 13), Bool(r, 14), r.GetInt64(15) == 1,
                snippet ? Str(r, 16) : null);
            list.Add(full
                ? new MailFull(row, r.GetString(16), Split(r.GetString(17), ','), r.GetString(18), Split(r.GetString(19), '\n'),
                    Str(r, 20), Str(r, 21))
                : row);
        }
        return list;

        static List<string> Split(string s, char c) => s.Split(c, StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    static bool? Bool(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i) == 1;
    static string Date(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    SqliteCommand Cmd(string sql, params (string, object?)[] ps)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    int Run(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); return c.ExecuteNonQuery(); }
    object? Scalar(string sql, params (string, object?)[] ps) { using var c = Cmd(sql, ps); var v = c.ExecuteScalar(); return v is DBNull ? null : v; }
    int Int(string sql) => Convert.ToInt32(Scalar(sql));

    List<string> Strings(string sql)
    {
        using var c = Cmd(sql);
        using var r = c.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public void Dispose() => _db.Dispose();
}
