using System.Text.RegularExpressions;
using JobSearch.Core.Letters;

namespace JobSearch.Core.Applying;

/// <summary>An application to send by email: who to, what it says, and what's attached.</summary>
public sealed record EmailDraft(string To, string Subject, string Body, Language Language);

/// <summary>
/// For ads that say "send your application to ...". Makes the email as a new
/// message in Mail with my CV and cover letter attached. I press send myself.
/// </summary>
public static class EmailApplication
{
    static readonly Regex Address = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);

    // Words that show an address in the text is where applications go. Not "mejla"
    // or "send": "questions? mejla Anna" is about questions, not applying.
    static readonly Regex ApplyWords = new(
        @"ansökan|ansök|\bcv\b|personligt brev|application|apply|resume|résumé",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The address to send the application to: the one the ad gives for applying,
    /// or one in the text with apply words close by. Null if the ad has none.
    /// </summary>
    public static string? FindEmail(Ad ad)
    {
        if (ad.ApplyEmail is { Length: > 0 } e && Address.IsMatch(e)) return Address.Match(e).Value;
        foreach (Match m in Address.Matches(ad.Text))
        {
            int start = Math.Max(0, m.Index - 120), end = Math.Min(ad.Text.Length, m.Index + m.Length + 40);
            if (ApplyWords.IsMatch(ad.Text[start..m.Index] + ad.Text[(m.Index + m.Length)..end])) return m.Value.TrimEnd('.');
        }
        return null;
    }

    /// <summary>A short email in the ad's language. The letter and CV go as attachments.</summary>
    public static EmailDraft Draft(Ad ad, Profile me, Language language, string to)
    {
        var reference = string.IsNullOrWhiteSpace(ad.ApplyReference) ? null : ad.ApplyReference.Trim();
        // Some ads give the job title as the reference. Saying it twice adds nothing.
        if (reference is not null && ad.Headline.Contains(reference, StringComparison.OrdinalIgnoreCase)) reference = null;
        var contact = string.Join("\n", new[] { me.Name, me.Phone, me.Portfolio }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (language == Language.Swedish)
        {
            var subject = $"Ansökan: {ad.Headline}{(reference is null ? "" : $" (ref. {reference})")}";
            var body = $"""
                Hej,

                Här kommer min ansökan till tjänsten som {ad.Headline}{(ad.Employer is null ? "" : $" hos {ad.Employer}")}{(reference is null ? "" : $", referens {reference}")}. Jag bifogar mitt CV och personliga brev.

                Jag ser fram emot att höra från er.

                Med vänliga hälsningar,
                {contact}
                """;
            return new EmailDraft(to, subject, body, language);
        }
        else
        {
            var subject = $"Application: {ad.Headline}{(reference is null ? "" : $" (ref. {reference})")}";
            var body = $"""
                Hello,

                Please find my application for the {ad.Headline} role{(ad.Employer is null ? "" : $" at {ad.Employer}")}{(reference is null ? "" : $", reference {reference}")}. My CV and cover letter are attached.

                I look forward to hearing from you.

                Best regards,
                {contact}
                """;
            return new EmailDraft(to, subject, body, language);
        }
    }

    // Makes a new email in Mail, shown and not sent. The values come in as
    // arguments, so quotes in a subject or message can't break the script.
    const string Script = """
        on run argv
        	set toAddr to item 1 of argv
        	set subj to item 2 of argv
        	set bodyText to item 3 of argv
        	tell application "Mail"
        		set m to make new outgoing message with properties {subject:subj, content:bodyText & return & return, visible:true}
        		tell m
        			make new to recipient at end of to recipients with properties {address:toAddr}
        			repeat with i from 4 to (count of argv)
        				make new attachment with properties {file name:(POSIX file (item i of argv))} at after the last paragraph
        			end repeat
        		end tell
        		activate
        	end tell
        end run
        """;

    /// <summary>
    /// Opens the email in Mail as a new message with the files attached. It is
    /// never sent from here. Returns null, or what went wrong in plain words.
    /// </summary>
    public static async Task<string?> OpenInMailAsync(EmailDraft d, IEnumerable<string> attachments)
    {
        if (!OperatingSystem.IsMacOS()) return "Making the email only works on a Mac.";
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/osascript")
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in new[] { "-", d.To, d.Subject, d.Body.Replace("\r", "") }.Concat(attachments)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi);
        if (p is null) return "Couldn't start AppleScript.";
        await p.StandardInput.WriteAsync(Script);
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(); return "Mail took too long to answer. Is it stuck on a question?"; }
        if (p.ExitCode == 0) return null;
        var e = await error;
        return e.Contains("-1743") || e.Contains("Not authorized")
            ? "Your Mac didn't let the job tool control Mail. Turn it on in System Settings, Privacy & Security, Automation, under jobs-web, then try again."
            : $"Mail couldn't make the email: {e.Trim()}";
    }

    /// <summary>True if this looks like one email address.</summary>
    public static bool IsAddress(string s) => Regex.IsMatch(s.Trim(), @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$");
}
