using JobSearch.Core.Letters;
using JobSearch.Core.Mail;

namespace Inbox.Core;

/// <summary>What a check is doing right now, for the website. Safe to read while a check runs.</summary>
public sealed class CheckStatus
{
    readonly Lock _lock = new();
    bool _running;
    string? _stage, _problem;
    int _done, _total;

    public void Set(string stage, int done = 0, int total = 0)
    {
        lock (_lock) { _running = true; _stage = stage; _done = done; _total = total; }
    }

    public void Step() { lock (_lock) _done++; }

    public void Finish(string? problem)
    {
        lock (_lock) { _running = false; _stage = null; _done = _total = 0; _problem = problem; }
    }

    public object Snapshot()
    {
        lock (_lock) return new { running = _running, stage = _stage, done = _done, total = _total, problem = _problem };
    }
}

public sealed record CheckResult(bool Ok, int Read, int Sorted, string? Problem);

/// <summary>
/// One check: reads new mail from every folder, then sorts the new inbox emails.
/// The first time it reads the last month of the inbox first and sorts it, so the
/// important list is ready soon, and only then reads the rest for search.
/// </summary>
public static class Checker
{
    public static async Task<CheckResult> RunAsync(
        InboxSettings settings, InboxStore store, IInboxSource source, IMailAi ai, DateTime now,
        CheckStatus? status = null, CancellationToken ct = default)
    {
        status ??= new CheckStatus();
        int read = 0, sorted = 0;
        string? problem = null;
        try
        {
            status.Set("Looking at your folders");
            var folders = (await source.FoldersAsync(ct))
                .OrderBy(f => f.Kind switch { FolderKind.Sent => 0, FolderKind.Inbox => 1, _ => 2 }).ToList();
            DateTime? searchSince = settings.SearchDaysBack > 0 ? now.AddDays(-settings.SearchDaysBack) : null;
            var sortSince = now.AddDays(-settings.SortDaysBack);

            // Sent mail and the recent inbox first, so sorting knows who I write to.
            foreach (var f in folders.Where(f => f.Kind != FolderKind.Other))
            {
                var first = store.LastUid(f.Name, f.UidValidity) == 0;
                var since = f.Kind == FolderKind.Inbox && first ? Later(searchSince, sortSince) : searchSince;
                read += await ReadFolder(store, source, f, since, keepPlace: !(f.Kind == FolderKind.Inbox && first), status, ct);
            }

            (sorted, problem) = await Sort(settings, store, ai, now, status, ct);

            // Then everything else, for search.
            foreach (var f in folders)
                read += await ReadFolder(store, source, f, searchSince, keepPlace: true, status, ct);

            // Older inbox emails read just now only get the rules.
            if (problem is null)
            {
                var (more, later) = await Sort(settings, store, ai, now, status, ct);
                sorted += more;
                problem = later;
            }

            if (problem is null) store.LastCheck = now;
            return new CheckResult(problem is null, read, sorted, problem);
        }
        catch (MailException e)
        {
            return new CheckResult(false, read, sorted, e.Message);
        }
    }

    static DateTime? Later(DateTime? a, DateTime b) => a is { } x && x > b ? x : b;

    /// <summary>Reads emails in a folder that aren't saved yet, newest first, 25 at a time.</summary>
    static async Task<int> ReadFolder(InboxStore store, IInboxSource source, MailFolderInfo f, DateTime? since,
        bool keepPlace, CheckStatus status, CancellationToken ct)
    {
        var last = store.LastUid(f.Name, f.UidValidity);
        var uids = await source.UidsAsync(f.Name, last, last > 0 ? null : since, ct);
        var saved = store.SavedUids(f.Name, f.UidValidity);
        var todo = uids.Where(u => !saved.Contains(u)).ToList();

        status.Set($"Reading {f.Name}", 0, todo.Count);
        foreach (var chunk in todo.Chunk(25))
        {
            foreach (var e in await source.FetchAsync(f.Name, chunk, ct))
            {
                store.Add(e, f.Kind);
                status.Step();
            }
        }
        if (keepPlace && uids.Count > 0) store.SetLastUid(f.Name, f.UidValidity, Math.Max(last, uids.Max()));
        return todo.Count;
    }

    /// <summary>Sorts the inbox emails that aren't sorted yet. Stops at the first AI problem and says why.</summary>
    static async Task<(int, string?)> Sort(InboxSettings settings, InboxStore store, IMailAi ai, DateTime now,
        CheckStatus status, CancellationToken ct)
    {
        var me = settings.MailUser.Trim().ToLowerInvariant();
        var sortSince = now.AddDays(-settings.SortDaysBack);
        status.Set("Sorting new email", 0, store.Counts().Unsorted);
        int sorted = 0;
        while (store.Unsorted() is { Count: > 0 } batch)
        {
            foreach (var mail in batch)
            {
                var r = mail.Row;
                var wroteTo = store.WroteTo(r.FromAddress);
                if (r.FromAddress == me || store.Sender(r.FromAddress) == false || r.Received < sortSince)
                {
                    // My own mail, a sender I said never matters, or too old for the AI: only the rules.
                    store.SetSorted(r.Id, wroteTo && r.FromAddress != me, "rules", null, null);
                }
                else
                {
                    try
                    {
                        var s = await ai.SortAsync(mail, wroteTo, ct);
                        store.SetSorted(r.Id, s.Important || wroteTo, "ai", s.Category, s.Summary);
                    }
                    catch (LetterException e)
                    {
                        return (sorted, e.Message);
                    }
                }
                sorted++;
                status.Step();
            }
        }
        return (sorted, null);
    }
}
