using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Mail;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

const string Help = """
    jobs                 fetch, then show the ads that fit and that I haven't looked at yet
    jobs --all           fetch, then show every open ad that fits
    jobs --offline       show what's saved, without fetching

    jobs applied ID...   I've applied, take it off the list
    jobs no ID...        not interested, never show it again
    jobs unmark ID...    undo either one
    jobs applied         what I've applied to, and where I was turned down
    jobs rescore         fetch every open ad again and give new points
                         (after changing settings.json)

    jobs --morning       fetch quietly and tell me with a Mac notification
                         (what the morning run uses)

    jobs mail            read new mail and keep the emails about my jobs
    jobs mail --quiet    the same, but only tell me with a notification
                         (what the run every 30 minutes uses)

    The website at http://localhost:5317 does all of this with buttons.
    Settings and saved ads live in ~/.jobsearch, or in JOBSEARCH_HOME.
    """;

if (JobHome.Prepare())
    Ui.Note($"Made {JobHome.SettingsPath}. Change it to fit you.");
var settingsPath = JobHome.SettingsPath;

Settings settings;
try { settings = Settings.Load(settingsPath); }
catch (InvalidDataException e) { Ui.Problem(e.Message); return 2; }

using var store = AdStore.OpenFile(JobHome.DatabasePath);
var now = DateTime.Now;

var command = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "";
var ids = args.Where(a => !a.StartsWith('-')).Skip(1).ToList();
var flags = args.Where(a => a.StartsWith('-')).ToHashSet();

switch (command)
{
    case "" when flags.Overlaps(["-h", "--help"]):
    case "help":
        Console.WriteLine(Help);
        return 0;
    case "applied" when ids.Count == 0: ShowApplied(); return 0;
    case "applied": return SetMark(Mark.Applied, "Marked as applied");
    case "no": return SetMark(Mark.NotInterested, "Won't show again");
    case "unmark": return SetMark(Mark.None, "Unmarked");
    case "rescore": return await Rescore();
    case "mail": return await CheckMail(quiet: flags.Contains("--quiet"));
    case "":
        break;
    default:
        Ui.Problem($"I don't know \"{command}\".");
        Console.WriteLine(Help);
        return 2;
}

bool showAll = flags.Contains("--all");
bool offline = flags.Contains("--offline");
bool morning = flags.Contains("--morning");

int exitCode = 0;
if (!offline)
{
    if (!await Fetch(quiet: morning))
    {
        exitCode = 1;
        if (morning)
        {
            Ui.Notify("Job search", "Couldn't reach Arbetsförmedlingen this morning. I'll try again tomorrow.");
            return exitCode;
        }
        Ui.Note("Showing what's saved from earlier instead.");
    }
}

// The new list is everything that fits and that I haven't looked at yet.
var unseen = store.Open(now, settings.MinPoints, seenAfter: store.LastShown);

if (morning)
{
    // Tell me, but don't count it as looked at: that happens when I run "jobs".
    if (unseen.Count > 0)
    {
        var best = unseen[0];
        Ui.Notify($"{unseen.Count} new {(unseen.Count == 1 ? "job fits" : "jobs fit")} you",
            $"Best: {best.Headline} ({best.Points} points). Open localhost:5317 to see them.");
    }
    Ui.Note($"{now:yyyy-MM-dd HH:mm} {unseen.Count} new ads that fit.");
    return exitCode;
}

var list = showAll || offline ? store.Open(now, settings.MinPoints) : unseen;
if (list.Count == 0)
    Ui.Note(showAll || offline ? "No saved ads fit right now." : "Nothing new that fits. Try --all to see older ones.");
foreach (var ad in list)
    Ui.Show(ad, now);
if (list.Count > 0)
    Ui.Note("\nMark one with: jobs applied ID, jobs no ID");

if (!offline) store.LastShown = now;
return exitCode;

async Task<bool> Fetch(bool quiet)
{
    if (!quiet) Ui.Note(store.LastFetch is null ? "First run, fetching every open ad. This takes a minute." : "Fetching new ads...");
    using var http = JobFinder.MakeHttp();
    var r = await JobFinder.FindAsync(settings, store, http, now);
    if (!r.Ok) { Ui.Problem(r.Problem!); return false; }
    if (!quiet)
        Ui.Note($"{r.NewAds} new {(r.NewAds == 1 ? "ad" : "ads")}, {r.NewFits} with {settings.MinPoints} points or more.");
    if (r.Skipped > 0)
        Ui.Problem($"{r.Skipped} ads looked different than usual and were skipped.");
    if (r.RemoteProblem is not null) Ui.Problem(r.RemoteProblem);
    else if (!quiet && settings.RemoteAbroad)
        Ui.Note($"Remote from abroad: {r.NewRemote} new, {r.RemoteNotForMe} left out because I can't apply (country, hours, contractor or work rights).");
    return true;
}

async Task<int> Rescore()
{
    // The ad text isn't stored, so new points need the ads fetched again.
    Ui.Note("Fetching every open ad again. This takes a minute.");
    using var http = JobFinder.MakeHttp();
    var r = await JobFinder.FindAsync(settings, store, http, now, everything: true);
    if (!r.Ok) { Ui.Problem(r.Problem!); return 1; }
    Console.WriteLine($"Done. {r.NewAds} ads were new.");
    return 0;
}

async Task<int> CheckMail(bool quiet)
{
    using var mails = MailStore.OpenFile(JobHome.DatabasePath);
    if (!quiet) Ui.Note(mails.LastCheck is null ? $"First check, reading the last {settings.MailDaysBack} days of mail. This can take a few minutes." : "Reading new mail...");
    var r = await MailWatcher.CheckMyMailAsync(settings, Profile.Load(JobHome.Dir), store, mails, now);
    if (!r.Ok)
    {
        Ui.Problem(r.Problem!);
        // Tell me once, not every 30 minutes, when the password is missing or wrong.
        if (quiet && !File.Exists(Path.Combine(JobHome.Dir, "mail-problem")))
        {
            File.WriteAllText(Path.Combine(JobHome.Dir, "mail-problem"), r.Problem);
            Ui.Notify("Job search can't read your mail", r.Problem!);
        }
        return 1;
    }
    File.Delete(Path.Combine(JobHome.Dir, "mail-problem"));

    if (quiet)
    {
        foreach (var m in r.New.Where(m => m.Important))
            Ui.Notify($"{Ui.KindName(m.Kind)}: {m.FromName ?? m.FromAddress}", $"{m.Summary} Open localhost:5317.");
        var rest = r.New.Count(m => !m.Important);
        if (rest > 0)
            Ui.Notify("Job search", $"{rest} new {(rest == 1 ? "email" : "emails")} about your applications. Open localhost:5317.");
        Ui.Note($"{now:yyyy-MM-dd HH:mm} read {r.Looked}, kept {r.New.Count}.");
        return 0;
    }

    Ui.Note($"Read {r.Looked} possible job emails, kept {r.New.Count}.");
    foreach (var m in r.New)
    {
        Console.WriteLine();
        Console.WriteLine($"{Ui.Bold(Ui.KindName(m.Kind))}  {m.Subject}");
        Console.WriteLine($"     {m.FromName ?? m.FromAddress} · {m.Received:d MMM HH:mm}{(m.AdId is null ? "" : " · " + m.Why)}");
        Console.WriteLine($"     {Ui.Faint(m.Summary)}");
    }
    return 0;
}

int SetMark(Mark mark, string done)
{
    if (ids.Count == 0)
    {
        Ui.Problem("Which ad? Give its id, the number after \"id\" in the list.");
        return 2;
    }
    int code = 0;
    foreach (var id in ids)
    {
        var ad = store.Find(id);
        if (ad is null || !store.SetMark(id, mark, now))
        {
            Ui.Problem($"No saved ad has id {id}.");
            code = 2;
            continue;
        }
        Console.WriteLine($"{done}: {ad.Headline}{(ad.Employer is null ? "" : " · " + ad.Employer)}");
    }
    return code;
}

void ShowApplied()
{
    var applied = store.Marked(Mark.Applied);
    var rejected = store.Marked(Mark.Rejected);
    if (applied.Count == 0 && rejected.Count == 0)
    {
        Ui.Note("No applications yet. Mark one with: jobs applied ID");
        return;
    }
    foreach (var (title, list) in new[] { ($"Applied ({applied.Count})", applied), ($"Rejected ({rejected.Count})", rejected) })
    {
        if (list.Count == 0) continue;
        Console.WriteLine(Ui.Bold(title));
        foreach (var ad in list)
            Console.WriteLine($"  {ad.MarkedAt:d MMM}  {ad.Headline}{(ad.Employer is null ? "" : " · " + ad.Employer)}  {Ui.Faint("id " + ad.Id)}");
        Console.WriteLine();
    }
}

static class Ui
{
    static readonly bool Color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
    static string Paint(string s, string code) => Color ? $"\e[{code}m{s}\e[0m" : s;
    public static string Bold(string s) => Paint(s, "1");
    public static string Faint(string s) => Paint(s, "2");

    public static void Note(string s) => Console.WriteLine(Faint(s));
    public static void Problem(string s) => Console.Error.WriteLine(Paint("! " + s, "33"));

    public static void Show(SavedAd a, DateTime now)
    {
        var parts = new List<string> { "id " + a.Id };
        if (a.Municipality is not null) parts.Add(a.Municipality);
        if (a.WorkingHours is not null) parts.Add(a.WorkingHours.ToLowerInvariant());
        parts.Add(a.Deadline is { } d ? DaysLeft((d.Date - now.Date).Days) : "no deadline");
        var by = a.Employer is null ? "" : $" · {a.Employer}";
        var mark = "";

        Console.WriteLine();
        Console.WriteLine($"{Paint($"{a.Points,3}", "1;32")}  {Bold(a.Headline)}{by}{mark}");
        Console.WriteLine($"     {string.Join(" · ", parts)}");
        Console.WriteLine($"     {Faint(a.Reasons)}");
        Console.WriteLine($"     {Paint(a.ApplyLink ?? a.Link, "36")}");
    }

    public static string KindName(MailKind kind) => kind switch
    {
        MailKind.Interview => "Interview",
        MailKind.Test => "Test",
        MailKind.Offer => "Offer",
        MailKind.Rejection => "Rejected",
        MailKind.Received => "Got it",
        _ => "Email",
    };

    static string DaysLeft(int days) => days switch
    {
        < 0 => "closed",
        0 => "last day today",
        1 => "1 day left",
        _ => $"{days} days left",
    };

    /// <summary>A macOS notification. The text goes in as arguments, so quotes in ad titles can't break it.</summary>
    public static void Notify(string title, string text)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var p = System.Diagnostics.Process.Start("osascript", [
                "-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run",
                title, text]);
            p?.WaitForExit(5000);
        }
        catch (System.ComponentModel.Win32Exception) { /* no osascript, skip the notification */ }
    }
}
