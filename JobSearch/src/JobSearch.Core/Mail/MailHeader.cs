namespace JobSearch.Core.Mail;

/// <summary>What the inbox list gives for one email: enough to tell if it's about a job, without the body.</summary>
/// <param name="InReplyTo">The Message-ID of the email it answers.</param>
/// <param name="IsAuto">Sent by a machine, like an out-of-office answer.</param>
public sealed record MailHeader(
    string Folder, uint Uid, string MessageId, string? FromName, string FromAddress,
    string? ReplyTo, string Subject, DateTime Received, bool IsBulk, string? InReplyTo = null, bool IsAuto = false);

/// <summary>Reads my mail. Behind an interface so the tests don't need a real inbox.</summary>
public interface IMailSource
{
    /// <summary>Emails that arrived on or after this day, in every folder I watch.</summary>
    Task<List<MailHeader>> ListAsync(DateTime since, CancellationToken ct = default);

    /// <summary>The email's text, without the HTML.</summary>
    Task<string> BodyAsync(MailHeader mail, CancellationToken ct = default);

    /// <summary>The whole email with its links written out, for job alerts.</summary>
    Task<string> WithLinksAsync(MailHeader mail, CancellationToken ct = default);
}

/// <summary>The mail couldn't be read. The message says why in plain words.</summary>
public sealed class MailException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What an email about a job is.</summary>
public enum MailKind { Interview, Test, Offer, Apply, Question, Contact, Rejection, Received, Other, NotJob }
