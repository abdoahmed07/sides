using JobSearch.Core.Mail;
using JobSearch.Core.Storage;

namespace JobSearch.Core.People;

/// <summary>
/// Works out when each email goes: in working hours, a few minutes apart, and never many to
/// one company. A job that closes before people are back at work gets its email before that.
/// </summary>
public static class SendPlan
{
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(2);
    public const int PerDay = 50;
    public const int PerCompanyAWeek = 2;

    static readonly TimeSpan Opens = new(8, 30, 0), Closes = new(16, 30, 0);

    // From 23 December to 6 January most people are away.
    static bool Workday(DateTime d) =>
        d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && d is not ({ Month: 12, Day: >= 23 } or { Month: 1, Day: <= 6 });

    // Some people work between Christmas and Epiphany, but hardly anyone on these days.
    static bool Weekday(DateTime d) =>
        d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && d is not ({ Month: 12, Day: 24 or 25 or 26 or 31 } or { Month: 1, Day: 1 or 6 });

    /// <summary>This time if it's in working hours, or the start of the next working day.</summary>
    public static DateTime NextOpen(DateTime t)
    {
        if (t.TimeOfDay >= Closes) t = t.Date.AddDays(1);
        while (!Workday(t)) t = t.Date.AddDays(1);
        return t.TimeOfDay < Opens ? t.Date + Opens : t;
    }

    static DateTime NextWeekday(DateTime d)
    {
        do d = d.Date.AddDays(1);
        while (!Weekday(d));
        return d + Opens;
    }

    /// <summary>
    /// For a job that closes before people are back. An early email goes the next time some of them work, so there's
    /// time to answer. The others wait for the last time before it closes that some start work after days off, or
    /// they're far down in a full inbox. If nobody works before it closes, or only on its last day, an early one goes now.
    /// </summary>
    static DateTime BeforeItCloses(DateTime now, DateTime deadline, bool early)
    {
        if (early) return (!Weekday(now) || now.TimeOfDay >= Closes) && NextWeekday(now) is var next && next.Date < deadline.Date ? next : now;
        for (var d = deadline.Date; d > now.Date; d = d.AddDays(-1))
            if (Weekday(d) && !Weekday(d.AddDays(-1))) return d + Opens;
        return now;
    }

    /// <summary>The job closes before an email sent in working hours would be read.</summary>
    public static bool CantWait(DateTime? deadline, DateTime now) => deadline?.Date <= NextOpen(now).Date;

    /// <summary>The company, however the ad writes it: "Friday Väst AB" and "Friday Öst AB" are the same.</summary>
    public static string Company(string? employer)
    {
        var (full, _, tokens) = MailMatcher.Names(employer);
        return tokens.FirstOrDefault() ?? full;
    }

    /// <summary>A time for each job's email, the ones that close first and then in the order given.</summary>
    /// <param name="taken">Emails that already have a time, or went in the last week.</param>
    /// <param name="early">Jobs whose email needs an answer before they close, or is the application.</param>
    public static Dictionary<string, DateTime> Make(
        IEnumerable<SavedAd> jobs, IEnumerable<(string? Employer, DateTime At)> taken, DateTime now, IReadOnlySet<string>? early = null)
    {
        var start = now.AddMinutes(1); // time to press Stop
        var slots = taken.Select(t => (Company: Company(t.Employer), t.At)).ToList();
        var plan = new Dictionary<string, DateTime>();
        var soon = NextOpen(now).Date.AddDays(4); // the ones after that have time to wait for their turn
        foreach (var job in jobs.OrderBy(j => j.Deadline?.Date <= soon ? j.Deadline!.Value : DateTime.MaxValue))
        {
            var company = Company(job.Employer);
            var hurry = CantWait(job.Deadline, now);
            var at = hurry ? BeforeItCloses(start, job.Deadline!.Value, early?.Contains(job.Id) == true) : NextOpen(start);
            while (true)
            {
                var near = slots.Where(s => (s.At - at).Duration() < Gap).Select(s => s.At).ToList();
                if (near.Count > 0) { at = near.Max() + Gap; continue; }
                if (hurry)
                {
                    // Enough for that day, and this job is still open after the next weekday.
                    if (slots.Count(s => s.At.Date == at.Date) < PerDay || NextWeekday(at) is var next && next.Date >= job.Deadline!.Value.Date) break;
                    at = next;
                    continue;
                }
                if (NextOpen(at) != at) { at = NextOpen(at); continue; }
                if (slots.Count(s => s.At.Date == at.Date) >= PerDay) { at = NextOpen(at.Date.AddDays(1)); continue; }
                var same = slots.Where(s => s.Company == company && (s.At - at).Duration() < TimeSpan.FromDays(7)).Select(s => s.At).ToList();
                if (same.Count < PerCompanyAWeek) break;
                var later = NextOpen(same.Min().AddDays(7));
                if (later.Date > job.Deadline?.Date) break; // better close together than too late
                at = later;
            }
            slots.Add((company, at));
            plan[job.Id] = at;
        }
        return plan;
    }
}
