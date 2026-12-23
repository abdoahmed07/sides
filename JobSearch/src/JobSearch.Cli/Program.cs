using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Mail;
using JobSearch.Core.People;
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

    jobs --morning       fetch quietly, write emails to the people behind
                         new jobs, and tell me with a Mac notification
                         (what the runs at 08, 12 and 17 use)

    jobs mail            read new mail: jobs from LinkedIn and Indeed alerts,
                         and the emails about my applications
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
    if (morning) return await Morning();
    if (!await Fetch())
    {
        exitCode = 1;
        Ui.Note("Showing what's saved from earlier instead.");
    }
}

// The new list is everything that fits and that I haven't looked at yet.
var unseen = store.Open(now, settings.MinPoints, seenAfter: store.LastShown);

var list = showAll || offline ? store.Open(now, settings.MinPoints) : unseen;
if (list.Count == 0)
    Ui.Note(showAll || offline ? "No saved ads fit right now." : "Nothing new that fits. Try --all to see older ones.");
foreach (var ad in list)
    Ui.Show(ad, now);
if (list.Count > 0)
    Ui.Note("\nMark one with: jobs applied ID, jobs no ID");

if (!offline) store.LastShown = now;
return exitCode;

async Task<bool> Fetch(bool everything = false)
{
    Ui.Note(everything || store.LastFetch is null ? "Fetching every open ad. This takes two minutes." : "Fetching new ads...");
    using var http = JobFinder.MakeHttp();
    var r = await JobFinder.FindAsync(settings, store, http, now, everything);
    if (!r.Ok) { Ui.Problem(r.Problem!); return false; }
    foreach (var s in r.Sources)
    {
        Ui.Note($"{s.Name}: {s.New} new, {s.Fits} with {settings.MinPoints} points or more.");
        if (s.Problem is not null) Ui.Problem(s.Problem);
    }
    if (r.Skipped > 0)
        Ui.Problem($"{r.Skipped} ads looked different than usual and were skipped.");
    return true;
}

// Tells me with a notification, but doesn't count the jobs as looked at: that happens when I open the list.
async Task<int> Morning()
{
    using var http = JobFinder.MakeHttp();
    var r = await JobFinder.FindAsync(settings, store, http, now);
    // The Mac is often awake before its network is, so give it ten minutes.
    for (int tries = 0; !r.Ok && tries < 10; tries++)
    {
        await Task.Delay(TimeSpan.FromMinutes(1));
        r = await JobFinder.FindAsync(settings, store, http, now);
    }
    Ui.Note($"{now:yyyy-MM-dd HH:mm} {r.NewFits} new ads that fit. {string.Join(", ", r.Sources.Select(s => $"{s.Name} {s.Fits} of {s.New}"))}");
    if (r.Problem is not null) Ui.Problem(r.Problem);
    if (r.NewFits > 0)
    {
        var best = store.Open(now, settings.MinPoints).Where(a => a.FirstSeen >= now.AddSeconds(-1)).MaxBy(a => a.Points);
        Notice.Show($"{r.NewFits} new {(r.NewFits == 1 ? "job fits" : "jobs fit")} you",
            $"{(best is null ? "" : $"Best: {best.Headline} ({best.Points} points). ")}Open localhost:5317 to see them.");
    }
    // Once a day is enough to say that nothing answers.
    else if (!r.Ok && !(store.LastFetch > now.AddDays(-1)))
        Notice.Show("Job search", r.Problem!);
    if (r.Ok) await WriteToPeople(http);
    return r.Ok ? 0 : 1;
}

// Emails to the people behind the new jobs. They wait on the People page, or go by themselves if I've said so there.
async Task WriteToPeople(HttpClient http)
{
    try
    {
        if (OutreachFacts.Load(JobHome.Dir) is not { } facts) return;
        using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
        using var mails = MailStore.OpenFile(JobHome.DatabasePath);
        var places = JobFinder.Places(settings, store);
        var written = await OutreachRun.WriteNewAsync(settings, store, mails, outreach, facts, (job, ct) => JobFinder.ReadAsync(http, places, job, ct), now);
        Ui.Note($"Wrote {written.Count} emails to people.");
        if (written.Count == 0) return;
        if (outreach.Auto) OutreachRun.Queue(store, outreach, written.ToHashSet(), DateTime.Now);
        Notice.Show($"{written.Count} new {(written.Count == 1 ? "email" : "emails")} to people {(outreach.Auto ? "on the way" : "ready")}",
            outreach.Auto ? "Open localhost:5317/#people to read or stop them." : "Open localhost:5317/#people and press Send.");
    }
    catch (Exception e) when (e is AdSourceException or InvalidDataException) { Ui.Problem(e.Message); }
}

async Task<int> Rescore()
{
    // The ad text isn't stored, so new points need the ads fetched again.
    if (!await Fetch(everything: true)) return 1;
    Console.WriteLine($"Done. {store.Open(now, settings.MinPoints).Count} open jobs fit.");
    return 0;
}

async Task<int> CheckMail(bool quiet)
{
    using var mails = MailStore.OpenFile(JobHome.DatabasePath);
    if (!quiet) Ui.Note(mails.LastCheck is null ? $"First check, reading the last {settings.MailDaysBack} days of mail. This can take a few minutes." : "Reading new mail...");
    using var outreach = OutreachStore.OpenFile(JobHome.DatabasePath);
    var r = await MailWatcher.CheckMyMailAsync(settings, Profile.Load(JobHome.Dir), store, mails, outreach, now);
    if (!r.Ok)
    {
        Ui.Problem(r.Problem!);
        // Tell me once, not every 30 minutes, when the password is missing or wrong.
        if (quiet && !File.Exists(Path.Combine(JobHome.Dir, "mail-problem")))
        {
            File.WriteAllText(Path.Combine(JobHome.Dir, "mail-problem"), r.Problem);
            Notice.Show("Job search can't read your mail", r.Problem!);
        }
        return 1;
    }
    File.Delete(Path.Combine(JobHome.Dir, "mail-problem"));

    if (quiet)
    {
        foreach (var m in r.New.Where(m => m.Important))
            Notice.Show($"{Ui.KindName(m.Kind)}: {m.FromName ?? m.FromAddress}", $"{m.Summary} Open localhost:5317.");
        if (r.Jobs > 0)
            Notice.Show($"{r.Jobs} new {(r.Jobs == 1 ? "job fits" : "jobs fit")} you", "From job emails. Open localhost:5317 to see them.");
        var rest = r.New.Count(m => !m.Important);
        if (rest > 0)
            Notice.Show("Job search", $"{rest} new {(rest == 1 ? "email" : "emails")} about your applications. Open localhost:5317.");
        Ui.Note($"{now:yyyy-MM-dd HH:mm} read {r.Looked}, kept {r.New.Count}, {r.Jobs} new jobs.");
        return 0;
    }

    Ui.Note($"Read {r.Looked} possible job emails, kept {r.New.Count}. {r.Jobs} new jobs that fit from job alerts.");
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
        if (JobSite.Name(a.Id, a.Link) is { } site) parts.Add(site);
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
        MailKind.Apply => "Please apply",
        MailKind.Question => "Question",
        MailKind.Contact => "Someone to contact",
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
}
