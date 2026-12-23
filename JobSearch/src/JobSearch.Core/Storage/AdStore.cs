using System.Globalization;
using System.Text.RegularExpressions;
using JobSearch.Core.Scoring;
using Microsoft.Data.Sqlite;

namespace JobSearch.Core.Storage;

/// <summary>
/// What I've decided about an ad, or what happened to it. None means I haven't marked it.
/// Saved is from before the Saved tab was removed; such ads show with the new ones.
/// </summary>
public enum Mark { None, Saved, Applied, NotInterested, Rejected }

/// <summary>An ad as it's saved: no ad text, no contact details.</summary>
public sealed record SavedAd(
    string Id, string Headline, string? Employer, string? Municipality, string? Region,
    DateTime? Deadline, string Link, string? ApplyLink, string? WorkingHours,
    int Points, string Reasons, DateTime FirstSeen, Mark Mark = Mark.None, DateTime? MarkedAt = null);

/// <summary>
/// Remembers which ads I've seen, with their points, in a SQLite file.
/// Only what the list needs is saved. The ad text is not.
/// </summary>
public sealed class AdStore : IDisposable
{
    readonly SqliteConnection _db;

    public AdStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Run("""
            CREATE TABLE IF NOT EXISTS ads (
                id            TEXT PRIMARY KEY,
                headline      TEXT NOT NULL,
                employer      TEXT,
                municipality  TEXT,
                region        TEXT,
                deadline      TEXT,
                link          TEXT NOT NULL,
                apply_link    TEXT,
                working_hours TEXT,
                points        INTEGER NOT NULL,
                reasons       TEXT NOT NULL,
                first_seen    TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS ad_texts (
                ad_id TEXT PRIMARY KEY,
                text  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS letters (
                ad_id   TEXT PRIMARY KEY,
                text    TEXT NOT NULL,
                changed TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS why_answers (
                ad_id   TEXT PRIMARY KEY,
                text    TEXT NOT NULL,
                changed TEXT NOT NULL
            );
            """);

        // Files made before marks existed get the new columns.
        var columns = new List<string>();
        using (var info = _db.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(ads)";
            using var r = info.ExecuteReader();
            while (r.Read()) columns.Add(r.GetString(1));
        }
        if (!columns.Contains("mark")) Run("ALTER TABLE ads ADD COLUMN mark TEXT");
        if (!columns.Contains("marked_at")) Run("ALTER TABLE ads ADD COLUMN marked_at TEXT");
    }

    const string Columns = """
        id, headline, employer, municipality, region, deadline, link, apply_link,
        working_hours, points, reasons, first_seen, mark, marked_at
        """;

    public static AdStore OpenFile(string path) => new($"Data Source={path}");

    /// <summary>Saves the ads I haven't seen before and returns only those.</summary>
    public List<ScoredAd> AddNew(IEnumerable<ScoredAd> ads, DateTime now)
    {
        var added = new List<ScoredAd>();
        using var tx = _db.BeginTransaction();
        foreach (var s in ads)
        {
            var a = s.Ad;
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO ads
                (id, headline, employer, municipality, region, deadline, link, apply_link, working_hours, points, reasons, first_seen)
                VALUES ($id, $h, $e, $m, $r, $d, $l, $al, $wh, $p, $rs, $fs)
                """;
            cmd.Parameters.AddWithValue("$id", a.Id);
            cmd.Parameters.AddWithValue("$h", a.Headline);
            cmd.Parameters.AddWithValue("$e", (object?)a.Employer ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$m", (object?)a.Municipality ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$r", (object?)a.Region ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$d", (object?)a.Deadline?.ToString("s") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$l", a.Link);
            cmd.Parameters.AddWithValue("$al", (object?)a.ApplyLink ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$wh", (object?)a.WorkingHours ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$p", s.Points);
            cmd.Parameters.AddWithValue("$rs", string.Join(", ", s.Reasons));
            cmd.Parameters.AddWithValue("$fs", now.ToString("s"));
            if (cmd.ExecuteNonQuery() == 1) added.Add(s);
        }
        tx.Commit();
        return added;
    }

    /// <summary>Gives ads I already have new points, for when the settings change. Returns how many changed.</summary>
    public int UpdatePoints(IEnumerable<ScoredAd> ads)
    {
        int changed = 0;
        using var tx = _db.BeginTransaction();
        foreach (var s in ads)
        {
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE ads SET points = $p, reasons = $r WHERE id = $id AND (points != $p OR reasons != $r)";
            cmd.Parameters.AddWithValue("$p", s.Points);
            cmd.Parameters.AddWithValue("$r", string.Join(", ", s.Reasons));
            cmd.Parameters.AddWithValue("$id", s.Ad.Id);
            changed += cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return changed;
    }

    /// <summary>
    /// Open ads with enough points that I haven't applied to or turned down,
    /// best first. With <paramref name="seenAfter"/>, only ads first seen after it.
    /// Ads with no deadline leave the list after 45 days, since nothing says if they're still open.
    /// </summary>
    public List<SavedAd> Open(DateTime today, int minPoints, DateTime? seenAfter = null) => Query($"""
        SELECT {Columns} FROM ads
        WHERE points >= $min AND (deadline >= $today OR (deadline IS NULL AND first_seen >= $old))
          AND (mark IS NULL OR mark = 'Saved')
          AND ($after IS NULL OR first_seen > $after)
        ORDER BY points DESC, deadline IS NULL, deadline
        """, ("$min", minPoints), ("$today", today.Date.ToString("s")), ("$old", today.Date.AddDays(-45).ToString("s")),
        ("$after", (object?)seenAfter?.ToString("s") ?? DBNull.Value));

    /// <summary>Every ad from the last four months, open or not, to check new ones against.</summary>
    public List<SavedAd> Recent(DateTime today) =>
        Query($"SELECT {Columns} FROM ads WHERE first_seen >= $from", ("$from", today.Date.AddMonths(-4).ToString("s")));

    /// <summary>The region each municipality is in, from Platsbanken's ads.</summary>
    public Dictionary<string, string> Regions()
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT municipality, region FROM ads WHERE id GLOB '[0-9]*' AND municipality IS NOT NULL AND region IS NOT NULL";
        using var r = cmd.ExecuteReader();
        var regions = new Dictionary<string, string>();
        while (r.Read()) regions[r.GetString(0)] = r.GetString(1);
        return regions;
    }

    // A Teamtailor job page: the company's own address, maybe a language, and the job's number.
    static readonly Regex TeamtailorJob = new(@"^https?://([^/]+)/(?:[a-z]{2}(?:-[a-z]{2})?/)?jobs/\d{5,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Company career sites on Teamtailor, found from where saved ads say to apply.</summary>
    public List<string> CareerSites()
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT apply_link FROM ads WHERE apply_link LIKE '%/jobs/%'";
        using var r = cmd.ExecuteReader();
        var sites = new HashSet<string>();
        while (r.Read())
            if (TeamtailorJob.Match(r.GetString(0)) is { Success: true } m) sites.Add("teamtailor:" + m.Groups[1].Value.ToLowerInvariant());
        return sites.ToList();
    }

    /// <summary>
    /// For a site that lists every job it has open: closes the saved ads that are gone from it, and opens
    /// them again if they come back. Its ads have no deadline, so this is how I know.
    /// </summary>
    /// <param name="prefix">What the ids of its ads start with.</param>
    public void SetOpen(string prefix, IReadOnlySet<string> open, DateTime today)
    {
        using var tx = _db.BeginTransaction();
        foreach (var a in Query($"SELECT {Columns} FROM ads WHERE substr(id, 1, length($p)) = $p", ("$p", prefix)))
        {
            if (open.Contains(a.Id) == a.Deadline is null) continue;
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE ads SET deadline = $d WHERE id = $id";
            cmd.Parameters.AddWithValue("$d", a.Deadline is null ? today.Date.AddDays(-1).ToString("s") : DBNull.Value);
            cmd.Parameters.AddWithValue("$id", a.Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>An ad can get more time, or less, after I saved it.</summary>
    public void SetDeadline(string id, DateTime? deadline)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "UPDATE ads SET deadline = $d WHERE id = $id";
        cmd.Parameters.AddWithValue("$d", (object?)deadline?.ToString("s") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Ads with this mark, newest mark first.</summary>
    public List<SavedAd> Marked(Mark mark) => Query($"""
        SELECT {Columns} FROM ads WHERE mark = $mark
        ORDER BY marked_at DESC
        """, ("$mark", mark.ToString()));

    public SavedAd? Find(string id) => Query($"SELECT {Columns} FROM ads WHERE id = $id", ("$id", id)).SingleOrDefault();

    /// <summary>Marks an ad. Returns false if no saved ad has that id.</summary>
    public bool SetMark(string id, Mark mark, DateTime now)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "UPDATE ads SET mark = $mark, marked_at = $at WHERE id = $id";
        cmd.Parameters.AddWithValue("$mark", mark == Mark.None ? DBNull.Value : mark.ToString());
        cmd.Parameters.AddWithValue("$at", mark == Mark.None ? DBNull.Value : now.ToString("s"));
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() == 1;
    }

    List<SavedAd> Query(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        using var r = cmd.ExecuteReader();
        var list = new List<SavedAd>();
        while (r.Read())
        {
            list.Add(new SavedAd(
                r.GetString(0), r.GetString(1), Opt(r, 2), Opt(r, 3), Opt(r, 4),
                Opt(r, 5) is { } d ? Parse(d) : null,
                r.GetString(6), Opt(r, 7), Opt(r, 8), r.GetInt32(9), r.GetString(10),
                Parse(r.GetString(11)),
                Opt(r, 12) is { } m ? Enum.Parse<Mark>(m) : Mark.None,
                Opt(r, 13) is { } at ? Parse(at) : null));
        }
        return list;
    }

    static DateTime Parse(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>The cover letter I have for an ad, or null.</summary>
    public string? Letter(string adId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT text FROM letters WHERE ad_id = $id";
        cmd.Parameters.AddWithValue("$id", adId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>My short answer to "why this job?" for an ad, or null.</summary>
    public string? Why(string adId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT text FROM why_answers WHERE ad_id = $id";
        cmd.Parameters.AddWithValue("$id", adId);
        return cmd.ExecuteScalar() as string;
    }

    public void SaveWhy(string adId, string text, DateTime now)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO why_answers (ad_id, text, changed) VALUES ($id, $t, $c)
            ON CONFLICT(ad_id) DO UPDATE SET text = $t, changed = $c
            """;
        cmd.Parameters.AddWithValue("$id", adId);
        cmd.Parameters.AddWithValue("$t", text);
        cmd.Parameters.AddWithValue("$c", now.ToString("s"));
        cmd.ExecuteNonQuery();
    }

    public void SaveLetter(string adId, string text, DateTime now)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO letters (ad_id, text, changed) VALUES ($id, $t, $c)
            ON CONFLICT(ad_id) DO UPDATE SET text = $t, changed = $c
            """;
        cmd.Parameters.AddWithValue("$id", adId);
        cmd.Parameters.AddWithValue("$t", text);
        cmd.Parameters.AddWithValue("$c", now.ToString("s"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Keeps the text of ads from sites that can't give one ad again later, so the cover
    /// letter needs it from here. Platsbanken's and the companies' own ads are fetched again instead.
    /// </summary>
    public void SaveTexts(IEnumerable<Ad> ads)
    {
        using var tx = _db.BeginTransaction();
        foreach (var a in ads)
        {
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO ad_texts (ad_id, text) VALUES ($id, $t) ON CONFLICT(ad_id) DO UPDATE SET text = $t";
            cmd.Parameters.AddWithValue("$id", a.Id);
            cmd.Parameters.AddWithValue("$t", a.Text);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public string? Text(string adId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT text FROM ad_texts WHERE ad_id = $id";
        cmd.Parameters.AddWithValue("$id", adId);
        return cmd.ExecuteScalar() as string;
    }

    public int Count() => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM ads"));

    /// <summary>When the last fetch that worked started, or null before the first one.</summary>
    public DateTime? LastFetch { get => GetTime("last_fetch"); set => SetTime("last_fetch", value!.Value); }

    /// <summary>When remote jobs from abroad were last fetched without problems.</summary>
    public DateTime? LastRemoteFetch { get => GetTime("last_remote_fetch"); set => SetTime("last_remote_fetch", value!.Value); }

    /// <summary>When I last looked at the list of new ads.</summary>
    public DateTime? LastShown { get => GetTime("last_shown"); set => SetTime("last_shown", value!.Value); }

    DateTime? GetTime(string key)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() is string s ? Parse(s) : null;
    }

    void SetTime(string key, DateTime value)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value.ToString("s"));
        cmd.ExecuteNonQuery();
    }

    static string? Opt(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    void Run(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
