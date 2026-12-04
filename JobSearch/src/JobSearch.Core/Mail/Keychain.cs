using System.Diagnostics;

namespace JobSearch.Core.Mail;

/// <summary>
/// Gets the mail password from the Mac's Keychain, so it's never in a file.
/// I add it once in Terminal with:
/// security add-generic-password -s jobsearch-mail -a me@icloud.com -w
/// </summary>
public static class Keychain
{
    public const string Service = "jobsearch-mail";

    public static string AddCommand(string account, string service = Service) => $"security add-generic-password -s {service} -a {account} -w";

    /// <summary>True if the Keychain has a mail password for this account. Doesn't read it.</summary>
    public static bool Has(string account, string service = Service)
    {
        if (!OperatingSystem.IsMacOS() || string.IsNullOrWhiteSpace(account)) return false;
        using var p = Process.Start(new ProcessStartInfo("/usr/bin/security", ["find-generic-password", "-s", service, "-a", account])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (p is null) return false;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    public static string Password(string account, string service = Service)
    {
        var psi = new ProcessStartInfo("/usr/bin/security", ["find-generic-password", "-s", service, "-a", account, "-w"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new MailException("Couldn't ask the Keychain for the mail password.");
        var password = p.StandardOutput.ReadToEnd().TrimEnd('\n');
        p.WaitForExit();
        if (p.ExitCode != 0 || password.Length == 0)
            throw new MailException($"No mail password in the Keychain yet. Make an app-specific password at account.apple.com, then run in Terminal: {AddCommand(account, service)}");
        return password;
    }
}
