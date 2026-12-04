using JobSearch.Core.Mail;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace Inbox.Core;

public enum FolderKind { Inbox, Sent, Other }

public sealed record MailFolderInfo(string Name, uint UidValidity, FolderKind Kind);

/// <summary>One email as it comes from the server.</summary>
public sealed record Email(
    string Folder, uint UidValidity, uint Uid, string MessageId, string? FromName, string FromAddress,
    List<string> To, string Subject, DateTime Received, bool IsBulk, string Body, List<string> Attachments,
    string? ReplyTo = null);

/// <summary>Reads a mailbox. Behind an interface so the tests don't need a real one.</summary>
public interface IInboxSource : IAsyncDisposable
{
    Task<List<MailFolderInfo>> FoldersAsync(CancellationToken ct = default);

    /// <summary>Uids in a folder above afterUid, and received on or after since (if given). Newest first.</summary>
    Task<List<uint>> UidsAsync(string folder, uint afterUid, DateTime? since, CancellationToken ct = default);

    /// <summary>The emails with these uids, with their text.</summary>
    Task<List<Email>> FetchAsync(string folder, IReadOnlyList<uint> uids, CancellationToken ct = default);
}

/// <summary>
/// Reads mail over IMAP. It only opens folders read-only, so it can't move, delete
/// or mark anything as read. It downloads the text of each email, not the attachments.
/// </summary>
public sealed class ImapInboxSource(string host, int port, string user, string password, IReadOnlyCollection<string> skip)
    : IInboxSource, IAsyncDisposable
{
    readonly ImapClient _imap = new() { Timeout = 60_000 };
    static readonly string[] SkipNames = ["junk", "spam", "deleted messages", "trash", "drafts", "bin", "papperskorg", "skräppost", "utkast"];

    async Task<ImapClient> Connected(CancellationToken ct)
    {
        if (_imap.IsAuthenticated) return _imap;
        try
        {
            await _imap.ConnectAsync(host, port, SecureSocketOptions.SslOnConnect, ct);
            await _imap.AuthenticateAsync(user, password, ct);
            return _imap;
        }
        catch (AuthenticationException e)
        {
            throw new MailException("The mail server said no to the password. Make a new app-specific password and add it to the Keychain again.", e);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or ImapProtocolException or TimeoutException)
        {
            throw new MailException($"Couldn't reach {host}. Check the internet connection.", e);
        }
    }

    async Task<IMailFolder> Open(string name, CancellationToken ct)
    {
        var imap = await Connected(ct);
        var folder = await imap.GetFolderAsync(name, ct);
        if (!folder.IsOpen) await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        return folder;
    }

    public async Task<List<MailFolderInfo>> FoldersAsync(CancellationToken ct = default)
    {
        var imap = await Connected(ct);
        var list = new List<MailFolderInfo>();
        foreach (var f in await imap.GetFoldersAsync(imap.PersonalNamespaces[0], cancellationToken: ct))
        {
            var a = f.Attributes;
            if (a.HasFlag(FolderAttributes.NoSelect) || a.HasFlag(FolderAttributes.Junk) || a.HasFlag(FolderAttributes.Trash)
                || a.HasFlag(FolderAttributes.Drafts) || a.HasFlag(FolderAttributes.All)) continue;
            if (SkipNames.Contains(f.Name.ToLowerInvariant()) || skip.Contains(f.FullName, StringComparer.OrdinalIgnoreCase)) continue;
            try { await f.OpenAsync(FolderAccess.ReadOnly, ct); }
            catch (ImapCommandException) { continue; }
            var kind = a.HasFlag(FolderAttributes.Inbox) || f.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? FolderKind.Inbox
                : a.HasFlag(FolderAttributes.Sent) || f.Name is "Sent Messages" or "Sent" or "Skickat" ? FolderKind.Sent
                : FolderKind.Other;
            list.Add(new MailFolderInfo(f.FullName, f.UidValidity, kind));
        }
        return list;
    }

    public async Task<List<uint>> UidsAsync(string name, uint afterUid, DateTime? since, CancellationToken ct = default)
    {
        var folder = await Open(name, ct);
        SearchQuery q = SearchQuery.All;
        if (afterUid > 0) q = q.And(SearchQuery.Uids(new UniqueIdRange(new UniqueId(afterUid + 1), UniqueId.MaxValue)));
        if (since is { } d) q = q.And(SearchQuery.DeliveredAfter(d.Date.AddDays(-1)));
        var uids = await folder.SearchAsync(q, ct);
        // A range like 101:* always includes the newest email, even when it's older than 101.
        return uids.Select(u => u.Id).Where(u => u > afterUid).OrderDescending().ToList();
    }

    public async Task<List<Email>> FetchAsync(string name, IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        var folder = await Open(name, ct);
        var request = new FetchRequest(MessageSummaryItems.Envelope | MessageSummaryItems.UniqueId
            | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure)
        {
            Headers = new HeaderSet(["List-Unsubscribe", "Precedence"]),
        };
        var list = new List<Email>();
        foreach (var m in await folder.FetchAsync(uids.Select(u => new UniqueId(u)).ToList(), request, ct))
        {
            var env = m.Envelope!;
            var from = env.From.Mailboxes.FirstOrDefault() ?? env.Sender.Mailboxes.FirstOrDefault();
            var precedence = m.Headers?["Precedence"] ?? "";
            list.Add(new Email(
                name, folder.UidValidity, m.UniqueId.Id,
                env.MessageId ?? $"{name}/{folder.UidValidity}/{m.UniqueId.Id}",
                string.IsNullOrWhiteSpace(from?.Name) ? null : from.Name,
                from?.Address ?? "",
                env.To.Mailboxes.Concat(env.Cc.Mailboxes).Select(x => x.Address).ToList(),
                env.Subject ?? "",
                (m.InternalDate ?? env.Date ?? DateTimeOffset.Now).LocalDateTime,
                m.Headers?["List-Unsubscribe"] is not null || precedence is "bulk" or "list",
                await Text(folder, m, ct),
                m.Attachments.Select(a => a.FileName).OfType<string>().Where(n => n.Trim().Length > 0).Distinct().ToList(),
                env.ReplyTo.Mailboxes.FirstOrDefault()?.Address));
        }
        return list;
    }

    /// <summary>Only the text or HTML part, so big attachments aren't downloaded.</summary>
    static async Task<string> Text(IMailFolder folder, IMessageSummary m, CancellationToken ct)
    {
        try
        {
            if (m.TextBody is { } t && await folder.GetBodyPartAsync(m.UniqueId, t, ct) is TextPart text)
                return MailText.Plain(text.Text, null);
            if (m.HtmlBody is { } h && await folder.GetBodyPartAsync(m.UniqueId, h, ct) is TextPart html)
                return MailText.Plain(null, html.Text);
        }
        catch (Exception e) when (e is ParseException or FormatException or MessageNotFoundException) { }
        return "";
    }

    public async ValueTask DisposeAsync()
    {
        if (_imap.IsConnected)
        {
            try { await _imap.DisconnectAsync(true); } catch { /* closing anyway */ }
        }
        _imap.Dispose();
    }
}
