using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Jarvis.Core;

/// <summary>Slides or notes I gave it. Done and Total count the pieces it has read. State is waiting, ready or problem.</summary>
public sealed record StudyFile(long Id, string Exam, string Name, string State, int Done, int Total, string? Problem, int Questions = 0);

/// <summary>A question made from my slides. Box says how well I know it: it comes back after 1, 3, 7 and 14 days.</summary>
public sealed record StudyQuestion(long Id, string Exam, string File, int Page, string Question, string Answer, int Box, DateTime Due);

/// <summary>What's needed for studying: the exams, the blocks with how they went, my slides and the questions from them.</summary>
public sealed partial class JarvisStore
{
    const string StudyTables = """
        CREATE TABLE IF NOT EXISTS study_exams (
            key   TEXT PRIMARY KEY,
            name  TEXT NOT NULL,
            start TEXT NOT NULL,
            end   TEXT NOT NULL,
            level INTEGER NOT NULL,
            parts TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS study_blocks (
            id      INTEGER PRIMARY KEY AUTOINCREMENT,
            exam    TEXT NOT NULL,
            start   TEXT NOT NULL,
            minutes INTEGER NOT NULL,
            kind    TEXT NOT NULL,
            part    TEXT,
            state   TEXT NOT NULL DEFAULT 'planned',
            began   TEXT
        );
        CREATE TABLE IF NOT EXISTS study_files (
            id      INTEGER PRIMARY KEY AUTOINCREMENT,
            exam    TEXT NOT NULL,
            name    TEXT NOT NULL,
            state   TEXT NOT NULL DEFAULT 'waiting',
            done    INTEGER NOT NULL DEFAULT 0,
            total   INTEGER NOT NULL DEFAULT 0,
            problem TEXT
        );
        CREATE TABLE IF NOT EXISTS study_questions (
            id       INTEGER PRIMARY KEY AUTOINCREMENT,
            file     INTEGER NOT NULL,
            page     INTEGER NOT NULL,
            question TEXT NOT NULL,
            answer   TEXT NOT NULL,
            box      INTEGER NOT NULL DEFAULT 0,
            due      TEXT NOT NULL,
            asked    TEXT
        );
        """;

    // ---- Exams ----

    public List<StudyExam> StudyExams()
    {
        using var c = Cmd("SELECT key, name, start, end, level, parts FROM study_exams ORDER BY start");
        using var r = c.ExecuteReader();
        var list = new List<StudyExam>();
        while (r.Read()) list.Add(new(r.GetString(0), r.GetString(1), D(r.GetString(2)), D(r.GetString(3)), r.GetInt32(4), JsonSerializer.Deserialize<List<string>>(r.GetString(5)) ?? []));
        return list;
    }

    public void SaveExam(StudyExam e) => Run("""
        INSERT INTO study_exams VALUES ($k, $n, $s, $e, $l, $p)
        ON CONFLICT (key) DO UPDATE SET name = $n, start = $s, end = $e, level = $l, parts = $p
        """, ("$k", e.Key), ("$n", e.Name), ("$s", S(e.Start)), ("$e", S(e.End)), ("$l", e.Level), ("$p", JsonSerializer.Serialize(e.Parts)));

    public void RemoveExam(string key) => Run("DELETE FROM study_exams WHERE key = $k", ("$k", key));

    // ---- Blocks ----

    public List<StudyBlock> StudyBlocks(string where = "1", params (string, object?)[] ps)
    {
        using var c = Cmd($"SELECT id, exam, start, minutes, kind, part, state, began FROM study_blocks WHERE {where} ORDER BY start", ps);
        using var r = c.ExecuteReader();
        var list = new List<StudyBlock>();
        while (r.Read()) list.Add(new(r.GetInt64(0), r.GetString(1), D(r.GetString(2)), r.GetInt32(3), r.GetString(4), Text(r, 5), r.GetString(6), Text(r, 7) is { } b ? D(b) : null));
        return list;
    }

    public StudyBlock? StudyBlock(long id) => StudyBlocks("id = $id", ("$id", id)).FirstOrDefault();

    public void AddBlocks(IEnumerable<StudyBlock> blocks)
    {
        foreach (var b in blocks)
            Run("INSERT INTO study_blocks (exam, start, minutes, kind, part) VALUES ($e, $s, $m, $k, $p)", ("$e", b.Exam), ("$s", S(b.Start)), ("$m", b.Minutes), ("$k", b.Kind), ("$p", b.Part));
    }

    public void SetBlock(long id, string state, DateTime? began) => Run("UPDATE study_blocks SET state = $s, began = $b WHERE id = $id", ("$s", state), ("$b", began is { } b ? S(b) : null), ("$id", id));

    /// <summary>Takes away the ones I haven't begun, so the day can be planned again.</summary>
    public void DropPlanned(DateTime day) => Run("DELETE FROM study_blocks WHERE state = 'planned' AND start >= $d AND start < $n", ("$d", S(day.Date)), ("$n", S(day.Date.AddDays(1))));

    /// <summary>Blocks from other days I never answered about. They don't count until I do.</summary>
    public void LeaveOpen(DateTime day) => Run("UPDATE study_blocks SET state = 'open' WHERE state IN ('planned', 'on') AND start < $d", ("$d", S(day.Date)));

    // ---- Slides and questions ----

    public List<StudyFile> StudyFiles()
    {
        using var c = Cmd("SELECT id, exam, name, state, done, total, problem, (SELECT COUNT(*) FROM study_questions WHERE file = study_files.id) FROM study_files ORDER BY id");
        using var r = c.ExecuteReader();
        var list = new List<StudyFile>();
        while (r.Read()) list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), Text(r, 6), r.GetInt32(7)));
        return list;
    }

    public long AddFile(string exam, string name) => Convert.ToInt64(Scalar("INSERT INTO study_files (exam, name) VALUES ($e, $n) RETURNING id", ("$e", exam), ("$n", name)));
    public void SetFile(long id, string state, int done, int total, string? problem = null) =>
        Run("UPDATE study_files SET state = $s, done = $d, total = $t, problem = $p WHERE id = $id", ("$s", state), ("$d", done), ("$t", total), ("$p", problem), ("$id", id));
    public void RemoveFile(long id)
    {
        Run("DELETE FROM study_questions WHERE file = $id", ("$id", id));
        Run("DELETE FROM study_files WHERE id = $id", ("$id", id));
    }

    public void AddQuestion(long file, int page, string question, string answer, DateTime now) =>
        Run("INSERT INTO study_questions (file, page, question, answer, due) VALUES ($f, $p, $q, $a, $d)", ("$f", file), ("$p", page), ("$q", question), ("$a", answer), ("$d", S(now)));

    /// <summary>The questions to ask now: those I know least first, a few from each file and not all from the first one.</summary>
    public List<StudyQuestion> DueQuestions(DateTime now, string? exam = null)
    {
        using var c = Cmd("""
            SELECT q.id, f.exam, f.name, q.page, q.question, q.answer, q.box, q.due FROM study_questions q JOIN study_files f ON f.id = q.file
            WHERE q.due <= $n AND ($e IS NULL OR f.exam = $e) ORDER BY q.box > 0 DESC, q.box, q.due, (q.id * 7919) % 1009
            """, ("$n", S(now)), ("$e", exam));
        using var r = c.ExecuteReader();
        var list = new List<StudyQuestion>();
        while (r.Read()) list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetString(5), r.GetInt32(6), D(r.GetString(7))));
        return list;
    }

    public int QuestionCount(string exam) => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM study_questions q JOIN study_files f ON f.id = q.file WHERE f.exam = $e", ("$e", exam)));
    public void SetQuestion(long id, int box, DateTime due, DateTime now) => Run("UPDATE study_questions SET box = $b, due = $d, asked = $n WHERE id = $id", ("$b", box), ("$d", S(due)), ("$n", S(now)), ("$id", id));
    public void RemoveQuestion(long id) => Run("DELETE FROM study_questions WHERE id = $id", ("$id", id));
}
