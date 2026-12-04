namespace JobSearch.Core.Mail;

/// <summary>What the inbox list gives for one email: enough to tell if it's about a job, without the body.</summary>
public sealed record MailHeader(
    string Folder, uint Uid, string MessageId, string? FromName, string FromAddress,
    string? ReplyTo, string Subject, DateTime Received, bool IsBulk);

/// <summary>Reads my mail. Behind an interface so the tests don't need a real inbox.</summary>
public interface IMailSource
{
    /// <summary>Emails that arrived on or after this day, in every folder I watch.</summary>
    Task<List<MailHeader>> ListAsync(DateTime since, CancellationToken ct = default);

    /// <summary>The email's text, without the HTML.</summary>
    Task<string> BodyAsync(MailHeader mail, CancellationToken ct = default);
}

/// <summary>The mail couldn't be read. The message says why in plain words.</summary>
public sealed class MailException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What an email about a job is.</summary>
public enum MailKind { Interview, Test, Offer, Rejection, Received, Other, NotJob }
