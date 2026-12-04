using Inbox.Core;
using JobSearch.Core.Letters;

namespace Inbox.Tests;

/// <summary>A mailbox in memory. Folders hold emails by uid.</summary>
public sealed class FakeSource : IInboxSource
{
    public Dictionary<string, (FolderKind Kind, uint Validity, List<Email> Mails)> Folders { get; } = new()
    {
        ["INBOX"] = (FolderKind.Inbox, 1, []),
        ["Sent Messages"] = (FolderKind.Sent, 1, []),
        ["orders"] = (FolderKind.Other, 1, []),
    };

    public int Fetched { get; private set; }

    public Email Add(string folder, string from, string subject, DateTime received, string body = "Hello",
        bool bulk = false, List<string>? to = null, List<string>? attachments = null, string? fromName = null, string? replyTo = null)
    {
        var f = Folders[folder];
        var uid = (uint)(f.Mails.Count + 1);
        var e = new Email(folder, f.Validity, uid, $"m{folder}{uid}@test", fromName, from, to ?? ["me@test.se"],
            subject, received, bulk, body, attachments ?? [], replyTo);
        f.Mails.Add(e);
        return e;
    }

    public Task<List<MailFolderInfo>> FoldersAsync(CancellationToken ct = default) =>
        Task.FromResult(Folders.Select(f => new MailFolderInfo(f.Key, f.Value.Validity, f.Value.Kind)).ToList());

    public Task<List<uint>> UidsAsync(string folder, uint afterUid, DateTime? since, CancellationToken ct = default) =>
        Task.FromResult(Folders[folder].Mails
            .Where(m => m.Uid > afterUid && (since is null || m.Received >= since.Value.Date))
            .Select(m => m.Uid).OrderDescending().ToList());

    public Task<List<Email>> FetchAsync(string folder, IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        Fetched += uids.Count;
        return Task.FromResult(Folders[folder].Mails.Where(m => uids.Contains(m.Uid)).ToList());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Calls anything with "meeting" or "invoice" important, and remembers what it was asked.</summary>
public sealed class FakeAi : IMailAi
{
    public List<string> Asked { get; } = [];
    public bool Down { get; set; }

    public Task<Sorting> SortAsync(MailFull mail, bool wroteTo, CancellationToken ct = default)
    {
        if (Down) throw new LetterException("The local AI (Ollama) isn't running.");
        Asked.Add(mail.Row.Subject);
        var s = mail.Row.Subject.ToLowerInvariant();
        var important = s.Contains("meeting") || s.Contains("invoice");
        return Task.FromResult(new Sorting(important, important ? "work" : "ads", $"About {mail.Row.Subject}."));
    }
}

public static class Db
{
    public static InboxStore Memory() => new("Data Source=:memory:");
}
