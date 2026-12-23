using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace JobSearch.Core.Mail;

/// <summary>Reads mail over IMAP (iCloud: imap.mail.me.com, port 993). Only reads, never moves, deletes or sends.</summary>
public sealed class ImapMailSource(string host, int port, string user, string password, IReadOnlyList<string> folders)
    : IMailSource, IAsyncDisposable
{
    readonly ImapClient _imap = new() { Timeout = 60_000 };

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
            throw new MailException("iCloud said no to the mail password. Make a new app-specific password at account.apple.com and add it to the Keychain again.", e);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or ImapProtocolException or TimeoutException)
        {
            throw new MailException($"Couldn't reach {host}. Check the internet connection.", e);
        }
    }

    public async Task<List<MailHeader>> ListAsync(DateTime since, CancellationToken ct = default)
    {
        var imap = await Connected(ct);
        var list = new List<MailHeader>();
        foreach (var name in folders)
        {
            IMailFolder folder;
            try { folder = await imap.GetFolderAsync(name, ct); }
            catch (FolderNotFoundException) { continue; }
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);

            var uids = await folder.SearchAsync(SearchQuery.DeliveredAfter(since.Date.AddDays(-1)), ct);
            if (uids.Count == 0) continue;
            var request = new FetchRequest(MessageSummaryItems.Envelope | MessageSummaryItems.UniqueId | MessageSummaryItems.InternalDate)
            {
                Headers = new HeaderSet(["List-Unsubscribe", "Precedence", "Auto-Submitted"]),
            };
            foreach (var m in await folder.FetchAsync(uids, request, ct))
            {
                var from = m.Envelope.From.Mailboxes.FirstOrDefault();
                if (from is null) continue;
                var precedence = m.Headers?["Precedence"] ?? "";
                list.Add(new MailHeader(
                    name, m.UniqueId.Id,
                    m.Envelope.MessageId ?? $"{name}/{folder.UidValidity}/{m.UniqueId.Id}",
                    string.IsNullOrWhiteSpace(from.Name) ? null : from.Name,
                    from.Address,
                    m.Envelope.ReplyTo.Mailboxes.FirstOrDefault()?.Address,
                    m.Envelope.Subject ?? "",
                    (m.InternalDate ?? m.Envelope.Date ?? DateTimeOffset.Now).LocalDateTime,
                    m.Headers?["List-Unsubscribe"] is not null || precedence is "bulk" or "list",
                    m.Envelope.InReplyTo, m.Headers?["Auto-Submitted"]?.StartsWith("auto", StringComparison.OrdinalIgnoreCase) ?? false));
            }
        }
        return list;
    }

    public async Task<string> BodyAsync(MailHeader mail, CancellationToken ct = default)
    {
        var message = await MessageAsync(mail, ct);
        return MailText.Plain(message.TextBody, message.HtmlBody);
    }

    public async Task<string> WithLinksAsync(MailHeader mail, CancellationToken ct = default)
    {
        var message = await MessageAsync(mail, ct);
        return MailText.WithLinks(message.TextBody, message.HtmlBody);
    }

    async Task<MimeMessage> MessageAsync(MailHeader mail, CancellationToken ct)
    {
        var imap = await Connected(ct);
        var folder = await imap.GetFolderAsync(mail.Folder, ct);
        if (!folder.IsOpen) await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        return await folder.GetMessageAsync(new UniqueId(mail.Uid), ct);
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

public static class MailText
{
    /// <summary>The plain text of an email: the text part, or the HTML with the tags taken out. At most 8000 characters.</summary>
    public static string Plain(string? text, string? html)
    {
        var t = !string.IsNullOrWhiteSpace(text) ? text : StripHtml(html ?? "");
        t = Regex.Replace(t.Replace("\r", ""), @"[ \t ]+", " ");
        t = Regex.Replace(t, @"\n\s*\n\s*(\n\s*)+", "\n\n").Trim();
        return t.Length > 8000 ? t[..8000] : t;
    }

    /// <summary>The whole text with every link. In HTML the address goes after the text it's on.</summary>
    public static string WithLinks(string? text, string? html)
    {
        if (!string.IsNullOrWhiteSpace(text)) return text.Replace("\r", "");
        var shown = Regex.Replace(html ?? "", @"<a\b[^>]*?href\s*=\s*[""'](https?://[^""']+)[""'][^>]*>([\s\S]*?)</a>", "$2 $1\n", RegexOptions.IgnoreCase);
        return Regex.Replace(StripHtml(shown), @"[ \t\u00a0]+", " ").Replace("\r", "").Trim();
    }

    static string StripHtml(string html)
    {
        var t = Regex.Replace(html, @"<(script|style|head)[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"<br\s*/?>|</p>|</div>|</tr>|</h\d>|</li>", "\n", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(t);
    }
}
