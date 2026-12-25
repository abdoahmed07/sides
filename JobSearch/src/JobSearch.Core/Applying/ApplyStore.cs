using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace JobSearch.Core.Applying;

/// <summary>
/// Waiting goes by itself when every question has my answer. Yours is for me to send: the form checks for programs or asks
/// for something only I can give. Unsure was sent, but no thank-you page showed up. NoForm isn't a form I know, or it's closed.
/// </summary>
public enum ApplyStatus { Waiting, Sending, Sent, Unsure, Failed, Yours, Skipped, NoForm }

public sealed record Said(string Question, string Answer);

/// <summary>Exactly what I sent.</summary>
public sealed record SentForm(string Letter, string Cv, List<Said> Answers);

/// <summary>An application through a company's own form.</summary>
public sealed record FormApplication(
    string AdId, string Url, ApplyStatus Status, FormShape? Form = null, DateTime? At = null, string? Problem = null, SentForm? Sent = null);

/// <summary>The forms, my answers and the settings of the daily run, in the same SQLite file as the ads.</summary>
public sealed class ApplyStore : IDisposable
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    readonly SqliteConnection _db;

    public ApplyStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Exec("""
            CREATE TABLE IF NOT EXISTS applications (
                ad_id   TEXT PRIMARY KEY,
                url     TEXT NOT NULL UNIQUE,
                status  TEXT NOT NULL,
                form    TEXT,
                at      TEXT,
                problem TEXT,
                sent    TEXT
            );
            CREATE TABLE IF NOT EXISTS form_answers (key TEXT PRIMARY KEY, question TEXT NOT NULL, answer TEXT NOT NULL, changed TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
    }

    public static ApplyStore OpenFile(string path) => new($"Data Source={path}");

    /// <summary>Saves what a form asks. False if another ad has the same form already.</summary>
    public bool Save(FormApplication a) => Exec("""
        INSERT INTO applications (ad_id, url, status, form, at, problem) VALUES ($id, $u, $s, $f, $at, $p)
        ON CONFLICT(ad_id) DO UPDATE SET status = $s, form = $f, problem = $p WHERE status NOT IN ('Sending', 'Sent', 'Unsure')
        ON CONFLICT(url) DO NOTHING
        """, ("$id", a.AdId), ("$u", a.Url), ("$s", a.Status.ToString()), ("$f", a.Form is null ? null : JsonSerializer.Serialize(a.Form, Json)),
        ("$at", Text(a.At)), ("$p", a.Problem)) == 1;

    public List<FormApplication> All() => Query("SELECT ad_id, url, status, form, at, problem, sent FROM applications ORDER BY at DESC, rowid");
    public FormApplication? Find(string adId) => Query("SELECT ad_id, url, status, form, at, problem, sent FROM applications WHERE ad_id = $id", ("$id", adId)).SingleOrDefault();

    /// <summary>Skips one, gets it back, or says what became of one I wasn't sure about. Never one that's being sent.</summary>
    public bool Set(string adId, ApplyStatus status, string? problem = null) => Exec(
        "UPDATE applications SET status = $s, problem = $p WHERE ad_id = $id AND status NOT IN ('Sending', 'Sent')",
        ("$s", status.ToString()), ("$p", problem), ("$id", adId)) == 1;

    /// <summary>Takes one to send it. False if something got there first, so it can't go twice.</summary>
    public bool Start(string adId, SentForm sent, DateTime now) => Exec(
        "UPDATE applications SET status = 'Sending', sent = $f, at = $at WHERE ad_id = $id AND status = 'Waiting'",
        ("$f", JsonSerializer.Serialize(sent, Json)), ("$at", Text(now)), ("$id", adId)) == 1;

    public void Finish(string adId, ApplyStatus status, string? problem = null) => Exec(
        "UPDATE applications SET status = $s, problem = $p WHERE ad_id = $id AND status = 'Sending'", ("$s", status.ToString()), ("$p", problem), ("$id", adId));

    /// <summary>The app stopped in the middle of sending these, so nobody knows if they went. They aren't sent again.</summary>
    public int CloseUnfinished() => Exec(
        "UPDATE applications SET status = 'Unsure', problem = 'The Mac stopped while this one was being sent.' WHERE status = 'Sending'");

    /// <summary>My answers, by the question's key.</summary>
    public Dictionary<string, string> Answers()
    {
        using var cmd = Command("SELECT key, answer FROM form_answers", []);
        using var r = cmd.ExecuteReader();
        var all = new Dictionary<string, string>();
        while (r.Read()) all[r.GetString(0)] = r.GetString(1);
        return all;
    }

    /// <summary>An empty answer takes it away, so I'm asked again.</summary>
    public void Answer(string key, string question, string answer, DateTime now) => _ = string.IsNullOrWhiteSpace(answer)
        ? Exec("DELETE FROM form_answers WHERE key = $k", ("$k", key))
        : Exec("INSERT INTO form_answers (key, question, answer, changed) VALUES ($k, $q, $a, $now) ON CONFLICT(key) DO UPDATE SET answer = $a, changed = $now",
            ("$k", key), ("$q", question), ("$a", answer.Trim()), ("$now", Text(now)));

    /// <summary>I've pressed Start. Off until then.</summary>
    public bool On { get => Meta("apply_on") == "1"; set => SetMeta("apply_on", value ? "1" : "0"); }

    /// <summary>I've pressed Start at least once, so I know what it sends.</summary>
    public bool Started => Meta("apply_on") is not null;

    /// <summary>The time of day it starts.</summary>
    public TimeSpan Time
    {
        get => TimeSpan.TryParseExact(Meta("apply_time"), @"hh\:mm", CultureInfo.InvariantCulture, out var t) ? t : new TimeSpan(8, 30, 0);
        set => SetMeta("apply_time", value.ToString(@"hh\:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>The last day it was done with.</summary>
    public DateTime? DoneOn { get => Date(Meta("apply_done")); set => SetMeta("apply_done", Text(value) ?? ""); }

    /// <summary>Why it stopped by itself, until I press Start again.</summary>
    public string? Problem { get => Meta("apply_problem") is { Length: > 0 } p ? p : null; set => SetMeta("apply_problem", value ?? ""); }

    string? Meta(string key) { using var c = Command("SELECT value FROM meta WHERE key = $k", [("$k", key)]); return c.ExecuteScalar() as string; }
    void SetMeta(string key, string value) =>
        Exec("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v", ("$k", key), ("$v", value));

    static string? Text(DateTime? t) => t?.ToString("s");
    static DateTime? Date(string? s) => s is { Length: > 0 } ? DateTime.Parse(s, CultureInfo.InvariantCulture) : null;

    List<FormApplication> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<FormApplication>();
        string? Opt(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (r.Read())
            list.Add(new FormApplication(r.GetString(0), r.GetString(1), Enum.Parse<ApplyStatus>(r.GetString(2)),
                Opt(3) is { } f ? JsonSerializer.Deserialize<FormShape>(f, Json) : null, Date(Opt(4)), Opt(5),
                Opt(6) is { } s ? JsonSerializer.Deserialize<SentForm>(s, Json) : null));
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

    public void Dispose() => _db.Dispose();
}
