using System.Net.Sockets;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace JobSearch.Core.People;

/// <summary>Sends my emails. Behind an interface so the tests never send one.</summary>
public interface IMailSender
{
    /// <summary>Signs in without sending anything. Throws MailException, in plain words, if sending won't work.</summary>
    Task CheckAsync(CancellationToken ct = default);

    /// <summary>Sends one email. Returns null, or what went wrong with this one. Throws MailException if it never left and can be tried again.</summary>
    Task<string?> SendAsync(MimeMessage message, CancellationToken ct = default);
}

public static class MailSender
{
    /// <summary>My real account, with the same password as for reading, or a folder of files when settings say so.</summary>
    public static IMailSender For(Settings settings, Profile me)
    {
        if (settings.SendToFolder.Length > 0) return new FolderMailSender(settings.SendToFolder);
        var account = MailWatcher.Account(settings, me);
        if (string.IsNullOrWhiteSpace(account)) throw new MailException("Fill in your email under Your details first.");
        return new SmtpMailSender(settings, account, Keychain.Password(account));
    }

    public static string Cv(Profile me, Language language) => language == Language.Swedish ? me.CvSwedish : me.CvEnglish;

    public static string Greeting(Language language, string? firstName) =>
        $"{(language == Language.Swedish ? "Hej" : "Hello")}{(firstName is null ? "" : " " + firstName)},";

    public static string SignOff(Language language, Profile me) => string.Join("\n",
        new[] { language == Language.Swedish ? "Med vänliga hälsningar," : "Best regards,", me.Name, me.Phone, me.Portfolio }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>The whole email, as it goes out.</summary>
    /// <param name="from">My address.</param>
    public static MimeMessage Compose(Outreach o, string to, string? firstName, Profile me, string from)
    {
        var body = new BodyBuilder { TextBody = $"{Greeting(o.Language, firstName)}\n\n{o.Body.Trim()}\n\n{SignOff(o.Language, me)}\n" };
        if (o.Cv)
        {
            var cv = Cv(me, o.Language);
            if (!File.Exists(cv)) throw new MailException($"Can't find your {o.Language} CV. Check the path under Your details.");
            body.Attachments.Add(cv);
        }
        var message = new MimeMessage
        {
            Subject = o.Subject,
            Body = body.ToMessageBody(),
            // Without this the id has the name of my Mac in it.
            MessageId = MimeUtils.GenerateMessageId(from[(from.IndexOf('@') + 1)..]),
        };
        message.From.Add(new MailboxAddress(me.Name, from));
        message.To.Add(new MailboxAddress("", to));
        return message;
    }
}

/// <summary>Sends through my own mail account (iCloud: smtp.mail.me.com, port 587) and puts a copy in Sent.</summary>
public sealed class SmtpMailSender(Settings settings, string account, string password) : IMailSender
{
    public async Task CheckAsync(CancellationToken ct = default)
    {
        using var smtp = await ConnectAsync(ct);
        await smtp.DisconnectAsync(true, ct);
    }

    async Task<SmtpClient> ConnectAsync(CancellationToken ct)
    {
        var smtp = new SmtpClient { Timeout = 60_000 };
        try
        {
            await smtp.ConnectAsync(settings.SmtpHost, settings.SmtpPort, SecureSocketOptions.StartTls, ct);
            await smtp.AuthenticateAsync(account, password, ct);
            return smtp;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            smtp.Dispose();
            throw new MailException(e is AuthenticationException
                ? "iCloud said no to the mail password. Make a new app-specific password at account.apple.com and add it to the Keychain again."
                : $"Couldn't reach {settings.SmtpHost}. Check the internet connection.", e);
        }
    }

    public async Task<string?> SendAsync(MimeMessage message, CancellationToken ct = default)
    {
        using var smtp = await ConnectAsync(ct);
        try
        {
            await smtp.SendAsync(message, ct);
        }
        catch (SmtpCommandException e) when (e.ErrorCode == SmtpErrorCode.RecipientNotAccepted)
        {
            // Their answer can have the address in it, and that isn't saved.
            return $"The address wasn't accepted (error {(int)e.StatusCode}).";
        }
        catch (SmtpCommandException e) when (e.ErrorCode == SmtpErrorCode.MessageNotAccepted && (int)e.StatusCode >= 500)
        {
            // A no to this email, like from the spam filter. Asking again gives the same answer, and the others would wait behind it.
            return $"iCloud refused this email (error {(int)e.StatusCode}). Change the text a little and try again.";
        }
        catch (SmtpCommandException e)
        {
            throw new MailException($"iCloud didn't take the email (error {(int)e.StatusCode}).", e);
        }
        catch (Exception e) when (e is IOException or SocketException or SmtpProtocolException or TimeoutException)
        {
            return "The connection broke while it was being sent, so it may have gone. Look in Sent in Mail.";
        }
        // It has gone. Nothing after this may make it look like it hasn't, or it would go twice.
        try { await smtp.DisconnectAsync(true, CancellationToken.None); } catch (Exception) { }
        try { await CopyToSentAsync(message); } catch (Exception) { }
        return null;
    }

    async Task CopyToSentAsync(MimeMessage message)
    {
        using var imap = new ImapClient { Timeout = 60_000 };
        await imap.ConnectAsync(settings.MailHost, settings.MailPort, SecureSocketOptions.SslOnConnect);
        await imap.AuthenticateAsync(account, password);
        var sent = await imap.GetFolderAsync(settings.SentFolder);
        await sent.OpenAsync(FolderAccess.ReadWrite);
        // Some mail services put it there themselves.
        if ((await sent.SearchAsync(SearchQuery.HeaderContains("Message-Id", message.MessageId!))).Count == 0)
            await sent.AppendAsync(message, MessageFlags.Seen);
        await imap.DisconnectAsync(true);
    }
}

/// <summary>Counts emails that were refused one after another. Three in a row isn't about those emails, so the rest should wait.</summary>
public sealed class Refusals
{
    int _inARow;

    public bool TooMany => _inARow >= 3;

    /// <summary>What happened to an email. One without a message id never got as far as being sent, so it says nothing.</summary>
    public void Add(Outreach? o)
    {
        if (o?.MessageId is not null) _inARow = o.Status == OutreachStatus.Failed ? _inARow + 1 : 0;
    }
}

/// <summary>Saves the emails as files instead of sending them, for trying things out.</summary>
public sealed class FolderMailSender(string folder) : IMailSender
{
    public Task CheckAsync(CancellationToken ct = default) => Task.CompletedTask;

    public async Task<string?> SendAsync(MimeMessage message, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        await message.WriteToAsync(Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.eml"), ct);
        return null;
    }
}
