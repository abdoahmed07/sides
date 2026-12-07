using System.Text.RegularExpressions;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace Agenda.Core;

/// <summary>An email I sent myself to add something to the calendar.</summary>
public sealed record PhoneMail(string MessageId, string Subject, string Text, List<byte[]> Images, DateTime Received);

public interface IPhoneMailSource : IAsyncDisposable
{
    /// <summary>Emails from me to me since this time with one of the words in the subject.</summary>
    Task<List<PhoneMail>> NewAsync(DateTime since, IReadOnlyList<string> words, Func<string, bool> handled, CancellationToken ct = default);
}

/// <summary>Reads the inbox read-only. It downloads the pictures only from my own calendar emails.</summary>
public sealed class ImapPhoneMail(string host, int port, string user, string password) : IPhoneMailSource
{
    readonly ImapClient _imap = new() { Timeout = 60_000 };

    public async Task<List<PhoneMail>> NewAsync(DateTime since, IReadOnlyList<string> words, Func<string, bool> handled, CancellationToken ct = default)
    {
        try
        {
            if (!_imap.IsAuthenticated)
            {
                await _imap.ConnectAsync(host, port, SecureSocketOptions.SslOnConnect, ct);
                await _imap.AuthenticateAsync(user, password, ct);
            }
        }
        catch (AuthenticationException e) { throw new MailException("iCloud said no to the mail password.", e); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or ImapProtocolException) { throw new MailException($"Couldn't reach {host}.", e); }

        var inbox = _imap.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var query = SearchQuery.FromContains(user).And(SearchQuery.DeliveredAfter(since.Date.AddDays(-1)));
        var uids = await inbox.SearchAsync(query, ct);
        if (uids.Count == 0) return [];

        var list = new List<PhoneMail>();
        var request = new FetchRequest(MessageSummaryItems.Envelope | MessageSummaryItems.UniqueId | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure | MessageSummaryItems.Headers);
        foreach (var m in await inbox.FetchAsync(uids, request, ct))
        {
            var env = m.Envelope!;
            var id = env.MessageId ?? $"INBOX/{inbox.UidValidity}/{m.UniqueId.Id}";
            var subject = env.Subject ?? "";
            if (handled(id) || !PhoneDrop.IsForCalendar(subject, words)) continue;
            if (!env.From.Mailboxes.Any(x => x.Address.Equals(user, StringComparison.OrdinalIgnoreCase))) continue;
            if (PhoneDrop.FailedDmarc((m.Headers ?? new HeaderList()).Where(h => h.Field.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value))) continue;

            var text = "";
            if (m.TextBody is { } tb && await inbox.GetBodyPartAsync(m.UniqueId, tb, ct) is TextPart t) text = MailText.Plain(t.Text, null);
            else if (m.HtmlBody is { } hb && await inbox.GetBodyPartAsync(m.UniqueId, hb, ct) is TextPart h) text = MailText.Plain(null, h.Text);

            var images = new List<byte[]>();
            foreach (var part in m.BodyParts.Where(p => p.ContentType.MediaType == "image").Take(8))
            {
                if (await inbox.GetBodyPartAsync(m.UniqueId, part, ct) is not MimePart mp || mp.Content is null) continue;
                using var ms = new MemoryStream();
                await mp.Content.DecodeToAsync(ms, ct);
                images.Add(ms.ToArray());
            }
            list.Add(new PhoneMail(id, subject, text, images, (m.InternalDate ?? DateTimeOffset.Now).LocalDateTime));
        }
        return list;
    }

    public async ValueTask DisposeAsync()
    {
        if (_imap.IsConnected) { try { await _imap.DisconnectAsync(true); } catch { /* closing anyway */ } }
        _imap.Dispose();
    }
}

public sealed record DropResult(List<EventItem> Added, List<string> Notes);

/// <summary>Turns my calendar emails into events.</summary>
public static class PhoneDrop
{
    /// <summary>True if the subject has one of the words on its own: "cal", "Cal: dentist", but not "calls".</summary>
    public static bool IsForCalendar(string subject, IReadOnlyList<string> words) =>
        words.Any(w => Regex.IsMatch(subject, $@"(^|[^\p{{L}}]){Regex.Escape(w)}($|[^\p{{L}}])", RegexOptions.IgnoreCase));

    /// <summary>
    /// True if the mail server found the From line was faked. Anyone can write my address as the sender,
    /// but iCloud adds a check result they can't remove. Mail I send myself through iCloud never fails it.
    /// shortcut: a domain with no DMARC record gives "none" and is let through, check DKIM too if I move to one.
    /// </summary>
    public static bool FailedDmarc(IEnumerable<string> authResults) =>
        authResults.Any(r => Regex.IsMatch(r, @"\bdmarc\s*=\s*fail\b", RegexOptions.IgnoreCase));

    /// <summary>The text to read: the subject without the word, and the body without "Sent from my iPhone".</summary>
    public static string TextOf(PhoneMail m, IReadOnlyList<string> words)
    {
        var subject = m.Subject;
        foreach (var w in words) subject = Regex.Replace(subject, $@"(^|[^\p{{L}}]){Regex.Escape(w)}($|[^\p{{L}}])", " ", RegexOptions.IgnoreCase);
        var body = Regex.Replace(m.Text, @"(Skickat från min iPhone|Sent from my iPhone|Skickat från min iPad|Sent from my iPad)\s*$", "", RegexOptions.IgnoreCase);
        return (subject.Trim(' ', ':', '-') + "\n" + body).Trim();
    }

    public static async Task<DropResult> RunAsync(AgendaSettings settings, AgendaStore store, IPhoneMailSource mail, IEventReader reader,
        ICalendarSource calendar, DateTime now, CancellationToken ct = default)
    {
        var since = store.LastMailCheck?.AddDays(-1) ?? now.AddDays(-1);
        var added = new List<EventItem>();
        var notes = new List<string>();
        var calendarId = await DefaultCalendarAsync(settings, store, calendar, ct);

        foreach (var m in await mail.NewAsync(since, settings.MailWords, store.Handled, ct))
        {
            var pictures = new List<byte[]>();
            foreach (var p in m.Images) pictures.Add(await Pictures.PrepareAsync(p, ct));
            List<EventDraft> drafts;
            try { drafts = await reader.ReadEachAsync(TextOf(m, settings.MailWords), pictures, now, ct); }
            catch (LetterException e) { notes.Add(e.Message); break; } // the AI is down: try this email again next time

            if (drafts.Count == 0) notes.Add($"Found no date in \"{m.Subject}\". Add it on the calendar page instead.");
            var good = drafts.Where(d => d.Problem() is null).ToList();
            var fromThis = 0;
            try
            {
                foreach (var d in good)
                {
                    var e = await calendar.CreateAsync(calendarId, d, ct);
                    store.Log(e, "phone", now);
                    added.Add(e);
                    fromThis++;
                }
            }
            catch (CalendarException e)
            {
                // Nothing added yet: try this email again next time. Some added: don't add those twice.
                notes.Add(fromThis == 0 ? e.Message : $"Added {fromThis} of {good.Count} events from \"{m.Subject}\". Add the rest on the calendar page.");
                if (fromThis == 0) break;
            }
            store.SetHandled(m.MessageId, now);
        }
        if (notes.Count == 0 || added.Count > 0) store.LastMailCheck = now;
        return new DropResult(added, notes);
    }

    /// <summary>The calendar I used last, or the one in settings, or the first one.</summary>
    public static async Task<string> DefaultCalendarAsync(AgendaSettings settings, AgendaStore store, ICalendarSource calendar, CancellationToken ct = default)
    {
        var all = await calendar.CalendarsAsync(ct);
        if (all.Count == 0) throw new CalendarException("Your iCloud account has no calendars for events.");
        return all.FirstOrDefault(c => c.Id == store.LastCalendar)?.Id
            ?? all.FirstOrDefault(c => c.Name.Equals(settings.DefaultCalendar, StringComparison.OrdinalIgnoreCase))?.Id
            ?? all[0].Id;
    }
}
