using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core;

public enum ClaudeProblem { None, SignedOut, LimitReached, Missing, TooSlow, Stopped, Other }

/// <summary>What Claude is doing right now: a search, a page it opens, a file it writes, or a piece of the answer.</summary>
public sealed record ClaudeStep(string? Text = null, string? Search = null, string? Page = null, string? File = null);

public sealed record ClaudeAnswer(string Text, ClaudeProblem Problem = ClaudeProblem.None, string? Detail = null)
{
    public bool Ok => Problem == ClaudeProblem.None;
}

/// <summary>One job for Claude. Tools is everything it can use, so a job that reads web pages can't touch anything of mine.</summary>
public sealed record ClaudeJob(string System, string Prompt, string Folder, string Model, string[] Tools, string[] Allowed, int Turns, TimeSpan Limit, string Effort = "medium");

public interface IClaude
{
    Task<ClaudeAnswer> RunAsync(ClaudeJob job, Func<ClaudeStep, Task>? on = null, CancellationToken ct = default);
}

/// <summary>
/// Runs the claude command on this Mac, signed in with my own plan. It starts with an empty
/// environment, none of my settings, plugins or notes, and only the tools the job names.
/// </summary>
public sealed class ClaudeCommand(string? path = null) : IClaude
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The usual places, because a program that starts with the Mac doesn't get my PATH.</summary>
    public static string? Find(string? path) =>
        !string.IsNullOrWhiteSpace(path) ? (File.Exists(path) ? path : null)
        : new[] { $"{Home}/.local/bin/claude", "/opt/homebrew/bin/claude", "/usr/local/bin/claude", $"{Home}/.claude/local/claude" }.FirstOrDefault(File.Exists);

    public static List<string> Arguments(ClaudeJob job) =>
    [
        "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
        "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--permission-mode", "dontAsk",
        "--tools", string.Join(',', job.Tools), "--allowedTools", string.Join(',', job.Allowed),
        "--model", job.Model, "--effort", job.Effort, "--max-turns", job.Turns.ToString(), "--system-prompt", job.System,
    ];

    public async Task<ClaudeAnswer> RunAsync(ClaudeJob job, Func<ClaudeStep, Task>? on = null, CancellationToken ct = default)
    {
        if (Find(path) is not { } claude) return new("", ClaudeProblem.Missing);
        var start = new ProcessStartInfo(claude, Arguments(job))
        {
            WorkingDirectory = job.Folder, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // Only what it needs to start and find my sign-in. No API key can slip in, so it always uses my plan.
        start.Environment.Clear();
        start.Environment["HOME"] = Home;
        start.Environment["USER"] = Environment.UserName;
        start.Environment["PATH"] = $"{Home}/.local/bin:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin";
        start.Environment["LANG"] = "en_US.UTF-8";
        start.Environment["TMPDIR"] = Path.GetTempPath();
        start.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(job.Limit);
        using var p = new Process { StartInfo = start };
        try { p.Start(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return new("", ClaudeProblem.Missing, e.Message); }
        // Stop means stop: also whatever it started itself.
        await using var stop = limit.Token.Register(() => { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        try
        {
            var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await p.StandardInput.WriteAsync(job.Prompt);
                p.StandardInput.Close();
            }
            catch (IOException) { } // it gave up before reading, and says why below
            ClaudeAnswer? answer = null;
            while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
            {
                var (step, end) = ReadLine(line);
                if (step is not null && on is not null && !limit.IsCancellationRequested) await on(step);
                answer = end ?? answer;
            }
            await p.WaitForExitAsync(CancellationToken.None);
            if (ct.IsCancellationRequested) return new("", ClaudeProblem.Stopped);
            if (limit.IsCancellationRequested) return new("", ClaudeProblem.TooSlow);
            return answer ?? Problem(await errors) ?? new("", ClaudeProblem.Other, Cut(await errors));
        }
        finally
        {
            if (!p.HasExited) try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
    }

    /// <summary>One line of what the command writes: something it does, or the end.</summary>
    public static (ClaudeStep? Step, ClaudeAnswer? End) ReadLine(string line)
    {
        if (!line.StartsWith('{')) return default;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            switch (Str(e, "type"))
            {
                case "stream_event" when e.TryGetProperty("event", out var ev) && ev.TryGetProperty("delta", out var d) && Str(d, "type") == "text_delta":
                    return (new(Text: Str(d, "text")), null);
                case "assistant" when e.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array:
                    foreach (var b in blocks.EnumerateArray())
                        if (Str(b, "type") == "tool_use" && b.TryGetProperty("input", out var i) && i.ValueKind == JsonValueKind.Object)
                            return (new(Search: Str(i, "query"), Page: Str(i, "url"), File: Str(i, "file_path")), null);
                    return default;
                case "result":
                    var text = Str(e, "result") ?? "";
                    var bad = e.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True;
                    if (!bad && Str(e, "subtype") is null or "success") return (null, new(text.Trim()));
                    return (null, Problem(text) ?? new("", ClaudeProblem.Other, Cut($"{Str(e, "subtype")} {text}")));
            }
        }
        catch (JsonException) { }
        return default;
    }

    static ClaudeAnswer? Problem(string text) =>
        text.Contains("/login", StringComparison.OrdinalIgnoreCase) || text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || text.Contains("authenticat", StringComparison.OrdinalIgnoreCase) || text.Contains("OAuth", StringComparison.OrdinalIgnoreCase) ? new("", ClaudeProblem.SignedOut)
        : text.Contains("limit", StringComparison.OrdinalIgnoreCase) && (text.Contains("hit your", StringComparison.OrdinalIgnoreCase) || text.Contains("reached", StringComparison.OrdinalIgnoreCase)) ? new("", ClaudeProblem.LimitReached, Cut(text))
        : null;

    static string Cut(string s) => (s = s.Trim()).Length > 300 ? s[..300] : s;

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
