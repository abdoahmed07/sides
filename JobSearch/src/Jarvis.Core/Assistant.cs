using System.Text.Json;
using System.Text.RegularExpressions;
using Agenda.Core;
using JobSearch.Core.Letters;

namespace Jarvis.Core;

/// <summary>
/// Takes what I say and does it. The rules in Quick read most sentences right away, the AI on this
/// Mac the rest, and Claude looks things up and builds. Everything it does can be undone.
/// </summary>
public sealed partial class Assistant(JarvisHome home, Func<JarvisSettings> settings, ICalendar calendar, IJobs jobs, IUnderstand understand, Worker worker, Func<DateTime> clock)
{
    /// <summary>A question it asked. Answer says false when what I said wasn't an answer to it. With Anything, every answer is fine.</summary>
    sealed record Pending(string Asked, List<string> Choices, Func<string, Reply, CancellationToken, Task<bool>> Answer, DateTime At, bool Anything = false, Action? Drop = null, bool Head = false);

    readonly SemaphoreSlim _one = new(1, 1);
    readonly List<(DateTime At, Said Said)> _before = [];
    Pending? _pending;
    List<Step> _later = [];
    (EventItem Event, DateTime At)? _it;
    Job? _job, _following;

    readonly Notes _notes = new(home.Notes);
    JarvisStore Open() => new(home.Database);
    DateOnly Today => DateOnly.FromDateTime(clock());
    bool Late => clock().Hour < Days.NightEnds;
    /// <summary>The day or days I mean.</summary>
    (DateOnly From, DateOnly To)? On(string? words) => Days.Read(words, Today, Late);

    /// <summary>Things that finish by themselves after the answer. The tests wait for it.</summary>
    public Task Background { get; private set; } = Task.CompletedTask;

    // ---- One message ----

    /// <summary>Does what the message says and sends the answer piece by piece. Quick is for the phone button: no questions back and no waiting.</summary>
    public async Task SayAsync(string message, Func<Line, Task> send, bool quick = false, CancellationToken ct = default)
    {
        message = message.Trim();
        if (message.Length == 0) return;
        if (message.Length > 4000) message = message[..4000];
        var r = new Reply(send);
        Job? job;
        await _one.WaitAsync(ct);
        try
        {
            using (var store = Open())
                if (store.Paused) { await r.ProblemAsync("I'm paused. Press Start Jarvis again first."); return; }
            _job = null;
            await HandleAsync(message, r, quick, ct);
            job = _job;
            if (job is null) Remember(message, r.Said);
        }
        finally { _one.Release(); }
        if (job is not null) await FollowAsync(job, message, r, ct);
    }

    async Task HandleAsync(string message, Reply r, bool quick, CancellationToken ct)
    {
        message = Plain.Of(message);
        var waiting = _pending is { } was && clock() - was.At < TimeSpan.FromMinutes(15) ? was : null;
        _pending = null;
        if (waiting is { } p)
        {
            var tapped = p.Choices.FirstOrDefault(c => c.Equals(message, StringComparison.OrdinalIgnoreCase));
            // "No" can be the answer to a question about headphones or "which days do you want free?", but not to "which day?".
            if (tapped is null && !p.Head && (NeverMind().IsMatch(message) || (!p.Anything && OnlyNo().IsMatch(message) && !p.Choices.Any(c => c is "No" or "None"))))
            {
                _later = [];
                p.Drop?.Invoke();
                await r.SayAsync("OK, I'll leave it.");
                return;
            }
            // Something else than an answer. While I empty my head, everything belongs to it but a question for Jarvis.
            var fresh = tapped is null && (Head.After(message) is not null || (p.Head
                ? Quick.Read(message) is [{ Do: "undo" or "help" or "thoughts" or "notes" or "day" or "dates" or "now" or "study" or "jobs" }]
                : p.Anything && Quick.Read(message) is [{ Do: "remind" or "cancel" or "move" or "learnt" or "undo" or "help" or "thoughts" or "look" or "build" or "notes" or "day" or "dates" }]));
            if (!fresh && await p.Answer(tapped ?? message, r, ct))
            {
                if (_pending is null && _later.Count > 0) await RunAsync(_later, message, r, quick, ct);
                return;
            }
        }
        var rest = _later;
        _later = [];

        if (Head.After(message) is { } mind) { await EmptyAsync(mind, r, quick, ct); return; }
        // "Done" with a study block on the clock is about that one.
        var steps = StudyWords.Finished(message) is { } how && Studying() ? [new("study") { Which = how }] : Quick.Read(message)?.Select(TodayIfAhead).ToList();
        if (steps is null && !message.EndsWith('?') && LastSite() is not null && (SiteWords().IsMatch(message) || Recent() is [.., var last] && last.Jarvis.Contains("[site:"))) steps = [new("change") { Text = message }];
        if (steps is null && Head.Several(message)) { await SortAsync(message, new(), r, quick, ct, more: false); return; }
        if (steps is null)
        {
            await r.DoingAsync("Thinking");
            try
            {
                var reading = understand.ReadAsync(message, Recent(), waiting?.Asked, ct);
                if (await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(6), ct)) != reading) await r.DoingAsync("Waking up the AI on your Mac. It can take half a minute");
                steps = [.. (await reading).Select(s => s is { Do: "event" or "move", Date: null, In: null, Repeat: null } ? s with { Date = Quick.OnlyDay(message) } : s)];
            }
            catch (LetterException e)
            {
                var kept = message.EndsWith('?') ? "" : Keep(message);
                await r.ProblemAsync($"I didn't get that one, and the AI on your Mac isn't answering. {e.Message}{kept}");
                return;
            }
        }
        if (waiting is not null && steps is [{ Do: "reply" }])
        {
            (_pending, _later) = (waiting with { At = clock() }, rest);
            await r.SayAsync("I didn't get which one you mean. Tap one, or say it another way.");
            if (waiting.Choices.Count > 0) await r.ShowAsync(Card.Choices(waiting.Choices));
            return;
        }
        if (steps.Count == 0)
        {
            await r.SayAsync("I didn't get that. Say it another way, or ask what I can do.");
            return;
        }
        await RunAsync([.. steps.Select(s => s.Settle(message))], message, r, quick, ct);
    }

    /// <summary>"Gym at 6" is today, as long as it isn't 6 yet.</summary>
    Step TodayIfAhead(Step s) => s is { Do: "event", Date: null, In: null, Repeat: null } && TimeOnly.TryParseExact(s.Start, "HH:mm", out var at)
        && Today.ToDateTime(at).AddHours(s.Loose ? 12 : 0) > clock() ? s with { Date = "today" } : s;

    async Task RunAsync(List<Step> steps, string message, Reply r, bool quick, CancellationToken ct)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            r.Next();
            _later = steps[(i + 1)..];
            await DoAsync(steps[i], message, r, quick, ct);
            if (_pending is not null) return; // the rest comes after I've answered
        }
        _later = [];
    }

    async Task DoAsync(Step s, string message, Reply r, bool quick, CancellationToken ct)
    {
        try
        {
            switch (s.Do)
            {
                case "event": await EventAsync(s, r, ct); break;
                case "remind": await RemindAsync(s, r, ct); break;
                case "move": await MoveAsync(s, r, ct); break;
                case "cancel": await CancelAsync(s, r, ct); break;
                case "day": await DayAsync(s, r, ct); break;
                case "dates": await DatesAsync(s, r, quick, ct); break;
                case "learnt": await LearntAsync(s, message, r); break;
                case "notes": await NotesAsync(s, r); break;
                case "thought": await ThoughtAsync(s, message, r); break;
                case "thoughts": await ThoughtsAsync(r); break;
                case "look" or "build" when quick: await ThoughtAsync(s with { LookUp = s.Do == "look" }, message, r); break;
                case "look": await LookAsync(s, message, false, r, ct); break;
                case "build": await LookAsync(s, message, true, r, ct); break;
                case "change": await ChangeAsync(message, r); break;
                case "answer": AnswerAsync(s.Text ?? message, ct); break;
                case "jobs": await JobsAsync(s, r, ct); break;
                case "study": await StudyAsync(s, r, quick, ct); break;
                case "undo": await UndoLastAsync(r, ct); break;
                case "help": await HelpAsync(r); break;
                case "now": var now = clock(); await r.SayAsync($"It's {now:HH:mm}, {When.Day(now, now.AddDays(9))}, week {System.Globalization.ISOWeek.GetWeekOfYear(now)}."); break;
                case "reply": await r.SayAsync("I'm not waiting for an answer right now. What would you like?"); break;
                default: await r.SayAsync(s.Text ?? "I'm here."); break;
            }
        }
        catch (CalendarException e)
        {
            // What I wanted to add mustn't get lost because iCloud is down.
            await r.ProblemAsync(e.Message + (s.Do is "event" or "remind" ? Keep(message) : ""));
        }
        catch (JobsException e) { await r.ProblemAsync(e.Message); }
    }

    /// <summary>Saves what I said as a thought when it couldn't be done.</summary>
    string Keep(string message)
    {
        using var store = Open();
        store.AddThought(message.Length > 60 ? message[..60].TrimEnd() + "…" : message, message, false, clock());
        return " I saved what you said under Thoughts.";
    }

    async Task AskAsync(Reply r, string question, List<string> choices, Func<string, Reply, CancellationToken, Task<bool>> answer, bool confirm = false, bool anything = false, Action? drop = null)
    {
        _pending = new(question, choices, answer, clock(), anything, drop);
        await r.SayAsync(question);
        if (choices.Count > 0) await r.ShowAsync(Card.Choices(choices, confirm));
    }

    List<Said> Recent()
    {
        _before.RemoveAll(b => clock() - b.At > TimeSpan.FromMinutes(30));
        return [.. _before.TakeLast(4).Select(b => b.Said)];
    }

    void Remember(string me, string jarvis, bool web = false)
    {
        lock (_before)
        {
            _before.Add((clock(), new(me, jarvis, web)));
            if (_before.Count > 8) _before.RemoveAt(0);
        }
    }

    // ---- Appointments and reminders ----

    /// <summary>The first day something that repeats can happen, counting today if the time hasn't passed.</summary>
    DateOnly FirstDay(Step s, TimeOnly time)
    {
        var now = clock();
        var ahead = Today.ToDateTime(time) > now;
        if (s.Repeat == "weekly" && Days.Read(s.Date, Today.AddDays(-1)) is { } week) return week.From == Today && !ahead ? Today.AddDays(7) : week.From;
        if (On(s.Date) is { } day) return day.From;
        var d = ahead ? Today : Today.AddDays(1);
        while (s.Repeat == "weekdays" && d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
        return d;
    }

    static TimeOnly? Time(string? t) => t is null ? null : TimeOnly.ParseExact(t, "HH:mm");
    static DateTime Whole(DateTime d) => d.AddTicks(-(d.Ticks % TimeSpan.TicksPerMinute));

    async Task EventAsync(Step s, Reply r, CancellationToken ct)
    {
        var now = clock();
        var title = s.Title is { Length: > 0 } t ? t : "Appointment";
        var (day, time, until) = (On(s.Date), Time(s.Start), Time(s.End));
        DateTime start, end;
        var allDay = false;
        if (s.In is { } minutes) (start, end) = (Whole(now.AddMinutes(minutes)), Whole(now.AddMinutes(minutes + 60)));
        else if (day is null && s.Repeat is null)
        {
            await AskAsync(r, $"Which day is {title}?", DayChoices(time), async (text, r2, ct2) =>
            {
                if (Quick.When(text)?.Settle(text) is not { Date: not null } w) return false;
                await EventAsync(s with { Date = w.Date, Start = w.Start ?? s.Start, End = w.End ?? s.End }, r2, ct2);
                return true;
            });
            return;
        }
        else if (time is { } at)
        {
            start = (s.Repeat is null ? day!.Value.From : FirstDay(s, at)).ToDateTime(at);
            // "Today at 8", said in the evening, is tonight.
            if (s.Loose && start < now && start.AddHours(12) > now && start.Date == now.Date) start = start.AddHours(12);
            end = until is { } to ? start.Date.Add(to.ToTimeSpan()) : start.AddHours(1);
            if (end <= start) end = end.AddDays(1); // past midnight
        }
        else
        {
            allDay = true;
            var (from, last) = day ?? (FirstDay(s, new(23, 59)), FirstDay(s, new(23, 59)));
            (start, end) = (from.ToDateTime(default), last.AddDays(1).ToDateTime(default));
        }

        var there = await calendar.EventsAsync(start.Date, end.Date.AddDays(1), ct);
        if (there.FirstOrDefault(e => e.Start == start && e.AllDay == allDay && SameName(e.Title, title)) is { } twin)
        {
            _it = (twin, now);
            await r.SayAsync("That's in your calendar already.");
            await r.ShowAsync(Card.Agenda([Line(twin, now)]));
            return;
        }
        int? ring = allDay ? null : (start - now).TotalMinutes is var left && left > settings().RingMinutes ? settings().RingMinutes : left > 15 ? 10 : 0;
        var made = await calendar.AddAsync(new EventDraft(title, start, end, allDay, s.Place, null, false, ring, s.Repeat), ct);
        _it = (made, now);
        using var store = Open();
        var undo = store.Log($"Added {title}", When.Span(start, end, allDay, now), "event", made, now);
        await r.SayAsync(start < now && !allDay ? "Added, but that time has passed already." : "Added.");
        var clash = allDay ? [] : there.Where(e => !e.AllDay && e.Start < end && e.End > start).ToList();
        if (clash.Count > 0) await r.WarnAsync(Clash(clash));
        await RelatedAsync([title], r);
        await r.ShowAsync(new("event")
        {
            Title = title, Undo = undo,
            Sub = string.Join(". ", new[] { Every(s.Repeat, start, allDay) ?? When.Span(start, end, allDay, now), s.Place, Rings(ring) }.Where(x => x is not null)),
        });
    }

    static bool LastsAllDay(EventItem e) => e.AllDay || When.AllDay(e.Start, e.End);

    static string Clash(List<EventItem> with) => with.Any(e => !LastsAllDay(e))
        ? $"It's at the same time as {string.Join(" and ", with.Where(e => !LastsAllDay(e)).Take(2).Select(e => $"{e.Title} ({e.Start:HH:mm} to {e.End:HH:mm})"))}."
        : $"It's the same day as {with[0].Title}.";

    static string? Rings(int? minutes) => minutes switch { null => null, 0 => "Your phone rings then", 60 => "Your phone rings an hour before", var m => $"Your phone rings {m} minutes before" };

    static string? Every(string? repeat, DateTime start, bool allDay)
    {
        var at = allDay ? "" : $", {start:HH:mm}";
        var en = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        return repeat switch
        {
            "daily" => $"Every day{at}", "weekdays" => $"Monday to Friday{at}", "weekly" => $"Every {start.ToString("dddd", en)}{at}",
            "monthly" => $"Day {start.Day} every month{at}", "yearly" => $"Every year on {start.ToString("d MMMM", en)}{at}", _ => null,
        };
    }

    List<string> DayChoices(TimeOnly? time)
    {
        var now = clock();
        var days = new List<string>();
        if (time is null || Today.ToDateTime(time.Value) > now) days.Add("Today");
        for (var d = now.Date.AddDays(1); days.Count < 4; d = d.AddDays(1)) days.Add(When.Day(d, now));
        return days;
    }

    async Task RemindAsync(Step s, Reply r, CancellationToken ct)
    {
        var now = clock();
        if (s is { Before: { } before, Which: { } which })
        {
            await OnTheOneAsync(which, null, r, (e, r2, ct2) =>
            {
                // "The day before" is the evening before, not the same time.
                var at = before % (24 * 60) == 0 ? e.Start.Date.AddMinutes(-before) + (Time(s.Start) ?? new(18, 0)).ToTimeSpan() : e.Start.AddMinutes(-before);
                return RemindAsync(new("remind") { Title = s.Title ?? e.Title, Date = $"{at:yyyy-MM-dd}", Start = $"{at:HH:mm}", Exact = true }, r2, ct2);
            }, ct);
            return;
        }
        if (s.Title is null)
        {
            await AskAsync(r, "What should I remind you about?", [], async (text, r2, ct2) =>
            {
                await RemindAsync(s with { Title = char.ToUpper(text[0]) + text[1..].TrimEnd('.') }, r2, ct2);
                return true;
            }, anything: true);
            return;
        }
        var (day, time) = (On(s.Date), Time(s.Start));
        DateTime start;
        if (s.In is { } minutes) start = Whole(now.AddMinutes(minutes));
        else if (s.Repeat is not null) start = FirstDay(s, time ?? new(9, 0)).ToDateTime(time ?? new(9, 0));
        else if (day is null && time is null)
        {
            await AskWhenAsync(s.Place is null ? "When should I remind you?" : "I can't tell where you are yet, only what time it is. When should I remind you?");
            return;
        }
        else
        {
            var on = day?.From ?? Today;
            start = on.ToDateTime(time ?? new(9, 0));
            if (start <= now && on == Today)
            {
                if (s.Loose && start.AddHours(12) > now) start = start.AddHours(12); // "at 8", said in the evening
                else if (day is null) start = start.AddDays(1);
                else if (time is null) start = Whole(now.AddMinutes(60 - now.Minute)).AddHours(1); // "today": within the next two hours
                else { await AskWhenAsync($"{start:HH:mm} has passed today. When should I remind you?"); return; }
            }
        }

        var there = await calendar.EventsAsync(start.Date, start.Date.AddDays(1), ct);
        if (there.FirstOrDefault(e => e.Start == start && SameName(e.Title, s.Title)) is { } twin)
        {
            _it = (twin, now);
            await r.SayAsync($"You have that one already, {When.OnDay(start, now)} at {start:HH:mm}.");
            return;
        }
        var made = await calendar.AddAsync(new EventDraft(s.Title, start, start.AddMinutes(15), false, null, null, false, 0, s.Repeat), ct);
        _it = (made, now);
        using var store = Open();
        var when = Every(s.Repeat, start, false) ?? $"{When.Day(start, now)}, {start:HH:mm}";
        var undo = store.Log($"Reminder: {s.Title}", when, "event", made, now);
        await r.SayAsync(s.Repeat is null ? $"I'll remind you {When.OnDay(start, now)} at {start:HH:mm}." : "I'll keep reminding you.");
        await r.ShowAsync(new("reminder") { Title = s.Title, Sub = $"{when}. Your phone rings", Undo = undo });

        Task AskWhenAsync(string question) => AskAsync(r, question, [.. TimeChoices(now)], async (text, r2, ct2) =>
        {
            if (Quick.When(text)?.Settle(text) is not { } w) return false;
            await RemindAsync(s with { Date = w.Date, Start = w.Start, In = w.In, Repeat = w.Repeat, Loose = w.Loose, Place = null }, r2, ct2);
            return true;
        });
    }

    static IEnumerable<string> TimeChoices(DateTime now)
    {
        yield return "In an hour";
        if (now.Hour < 18) yield return "This evening at 19:00";
        yield return now.Hour < Days.NightEnds ? "Today at 09:00" : "Tomorrow at 09:00";
    }

    // ---- Changing what's there ----

    /// <summary>The events I might mean, soonest first. One that repeats counts once.</summary>
    async Task<List<EventItem>> FindEventsAsync(string which, string? date, CancellationToken ct)
    {
        var now = clock();
        if (It().IsMatch(which))
        {
            if (_it is { } it && now - it.At < TimeSpan.FromMinutes(30)) return [it.Event];
            return [];
        }
        var (from, to) = On(date) is { } d ? (d.From, d.To) : (Today, Today.AddDays(119));
        // "My exam" may only have a course code in the calendar.
        var exams = (await MyExamsAsync(which, KeyDates.Load(home.Dates), ct)).Where(e => DateOnly.FromDateTime(e.Start) >= from && DateOnly.FromDateTime(e.Start) <= to).ToList();
        if (exams.Count > 0) return exams;
        var all = await calendar.EventsAsync(from.ToDateTime(default), to.AddDays(1).ToDateTime(default), ct);
        return Named(which, all.Where(e => e.End > now).DistinctBy(e => e.Uid));
    }

    /// <summary>The ones whose name or place fits best.</summary>
    static List<EventItem> Named(string which, IEnumerable<EventItem> events)
    {
        var asked = which.ToLowerInvariant().Split([' ', ',', '.', '"'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && w is not ("the" or "med" or "with" or "och" or "and" or "min" or "mitt" or "jag" or "till" or "from" or "från" or "have" or "för" or "next" or "nästa" or "going")).ToList();
        if (asked.Count == 0) asked = [which.ToLowerInvariant()];
        var hits = events
            .Select(e => (Event: e, Score: asked.Count(w => $"{e.Title} {e.Location}".ToLowerInvariant().Split([' ', ',', '.', ':', '(', ')', '-'], StringSplitOptions.RemoveEmptyEntries).Any(x => AlmostSame(w, x)))))
            .Where(x => x.Score > 0).ToList();
        var best = hits.Count == 0 ? 0 : hits.Max(h => h.Score);
        return [.. hits.Where(h => h.Score == best).Select(h => h.Event).OrderBy(e => e.Start)];
    }

    /// <summary>"Tandläkaren" is "Tandläkare", and "gymmet" is "Gym".</summary>
    static bool AlmostSame(string a, string b)
    {
        if (Notes.Same(a, b) || Twins.Same(a, b)) return true;
        var (s, l) = a.Length <= b.Length ? (a, b) : (b, a);
        return s.Length >= 3 && l.StartsWith(s) && l.Length - s.Length <= 4;
    }

    /// <summary>
    /// What the microphone heard, with the names it can't tell apart put right: "Jim at 6" and "move Jim to 7" are about the gym, unless there's a Jim in my calendar.
    /// Only something called one word is changed, so "call Jim at 6" stays.
    /// </summary>
    public async Task<string> HeardAsync(string text, CancellationToken ct = default)
    {
        List<string>? mine = null;
        foreach (var (piece, _) in Head.Split(text))
        {
            if (Quick.Read(Plain.Of(piece)) is not [var s]) continue;
            var name = s.Do switch { "event" => s.Title, "move" or "cancel" or "day" or "remind" => s.Which, _ => null };
            if (name is not { Length: > 2 } || !name.All(char.IsLetter)) continue;
            mine ??= await MyWordsAsync(ct);
            if (Sounds.Like(name, mine) is { } word)
                text = text.Replace(piece, Regex.Replace(piece, $@"\b{name}\b", m => Plain.Like(m.Value, word), RegexOptions.IgnoreCase));
        }
        return text;
    }

    /// <summary>What things in my calendar are called, and then the usual words like gym and lunch.</summary>
    async Task<List<string>> MyWordsAsync(CancellationToken ct)
    {
        var words = new List<string>();
        try { words.AddRange((await calendar.EventsAsync(clock().AddDays(-45), clock().AddDays(70), ct)).SelectMany(e => e.Title.Split(' ')).Where(w => w.Length > 2 && w.All(char.IsLetter))); }
        catch (CalendarException) { } // the usual ones are still there
        return [.. words, .. Twins.Words];
    }

    static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Finds the one I mean, or asks which. Says null when it's settled here.</summary>
    async Task OnTheOneAsync(string which, string? date, Reply r, Func<EventItem, Reply, CancellationToken, Task> then, CancellationToken ct)
    {
        var now = clock();
        var found = await FindEventsAsync(which, date, ct);
        if (found.Count == 0)
        {
            await r.SayAsync(It().IsMatch(which) ? "Which one do you mean? Say its name too." : $"I can't find {which} in your calendar{(date is null ? "" : " then")}.");
            return;
        }
        await PickAsync(found, "Which one?", r, then, ct);
    }

    async Task PickAsync(List<EventItem> found, string question, Reply r, Func<EventItem, Reply, CancellationToken, Task> then, CancellationToken ct)
    {
        var now = clock();
        // The same event in two calendars would be two buttons that say the same.
        var labels = found.GroupBy(e => $"{e.Title}, {(LastsAllDay(e) ? When.Day(e.Start, now) : $"{When.Day(e.Start, now)} {e.Start:HH:mm}")}{(e.Recurring ? " (repeats)" : "")}").Take(4).ToDictionary(g => g.Key, g => g.First());
        if (labels.Count > 1)
        {
            await AskAsync(r, question, [.. labels.Keys], async (text, r2, ct2) =>
            {
                if (!labels.TryGetValue(text, out var one))
                {
                    var on = Quick.When(text) is { Date: not null } w ? On(w.Date) : null;
                    var fits = found.Where(e => on is { } d && DateOnly.FromDateTime(e.Start) == d.From).ToList();
                    if (fits.Count != 1 && text.Split(' ').Length <= 4) fits = Named(text, found); // "the gym" is as good as its button
                    if (fits.Count != 1) return false;
                    one = fits[0];
                }
                await OneAsync(one, r2, ct2);
                return true;
            });
            return;
        }
        await OneAsync(found[0], r, ct);

        async Task OneAsync(EventItem e, Reply r2, CancellationToken ct2)
        {
            if (e.Recurring) await r2.SayAsync($"{e.Title} repeats, so change it in the Calendar app. There you can pick one day or all of them.");
            else await then(e, r2, ct2);
        }
    }

    Task MoveAsync(Step s, Reply r, CancellationToken ct) => OnTheOneAsync(s.Which ?? s.Title ?? "it", null, r, (e, r2, ct2) => MoveOneAsync(e, s, r2, ct2), ct);

    async Task MoveOneAsync(EventItem e, Step s, Reply r, CancellationToken ct)
    {
        var now = clock();
        var (day, time, until) = (On(s.Date), Time(s.Start), Time(s.End));
        if (s.In is null && s.Shift is null && day is null && time is null)
        {
            await AskAsync(r, $"When should {e.Title} be instead?", DayChoices(e.AllDay ? null : TimeOnly.FromDateTime(e.Start)), async (text, r2, ct2) =>
            {
                if (Quick.When(text)?.Settle(text) is not { } w) return false;
                await MoveOneAsync(e, w, r2, ct2);
                return true;
            });
            return;
        }
        var start = s.In is { } minutes ? Whole(now.AddMinutes(minutes))
            : s.Shift is { } by ? e.Start.AddMinutes(by)
            : (day?.From.ToDateTime(default) ?? e.Start.Date) + (time?.ToTimeSpan() ?? e.Start.TimeOfDay);
        if (s.Loose && start < now && start.AddHours(12) > now) start = start.AddHours(12);
        var allDay = e.AllDay && time is null && s.In is null;
        if (start < now && !allDay)
        {
            await AskAsync(r, $"{When.Day(start, now)} at {start:HH:mm} has passed. Which day do you mean?", DayChoices(TimeOnly.FromDateTime(start)), async (text, r2, ct2) =>
            {
                if (Quick.When(text)?.Settle(text) is not { Date: not null } w) return false;
                await MoveOneAsync(e, s with { Date = w.Date, Start = w.Start ?? $"{start:HH:mm}", In = null, Shift = null }, r2, ct2);
                return true;
            });
            return;
        }
        var length = LastsAllDay(e) && !allDay && (time is not null || s.In is not null) ? TimeSpan.FromHours(1) : e.End - e.Start;
        var end = until is { } to ? start.Date.Add(to.ToTimeSpan()) : start + length;
        if (end <= start) end = end.AddDays(1);
        await calendar.ChangeAsync(e, new EventDraft(e.Title, start, end, allDay, e.Location, e.Notes), ct);
        var moved = e with { Start = start, End = end, AllDay = allDay };
        _it = (moved, now);
        using var store = Open();
        var undo = store.Log($"Moved {e.Title}", When.Span(start, end, allDay, now), "moved", new Moved(moved, e), now);
        await r.SayAsync("Moved.");
        var clash = allDay ? [] : (await calendar.EventsAsync(start.Date, end.Date.AddDays(1), ct)).Where(x => x.Uid != e.Uid && !x.AllDay && x.Start < end && x.End > start).ToList();
        if (clash.Count > 0) await r.WarnAsync(Clash(clash));
        await r.ShowAsync(new("moved") { Title = e.Title, Sub = $"{When.Span(start, end, allDay, now)}. It was {When.Span(e.Start, e.End, e.AllDay, now)}", Undo = undo });
    }

    sealed record Moved(EventItem Now, EventItem Before);
    sealed record Removed(long Id);

    async Task CancelAsync(Step s, Reply r, CancellationToken ct)
    {
        var which = s.Which ?? s.Title ?? "it";
        if (Everything().IsMatch(which))
        {
            const string one = "I only remove one thing at a time, so nothing disappears by mistake. Which one?";
            if (On(s.Date) is not { } day) { await r.SayAsync(one); return; }
            var there = await calendar.EventsAsync(day.From.ToDateTime(default), day.To.AddDays(1).ToDateTime(default), ct);
            var left = there.Where(e => e.End > clock()).DistinctBy(e => e.Uid).OrderBy(e => e.Start).ToList();
            if (left.Count == 0) await r.SayAsync("There's nothing left in your calendar then.");
            else await PickAsync(left, one, r, RemoveAsync, ct);
            return;
        }
        await OnTheOneAsync(which, s.Date, r, RemoveAsync, ct);

        async Task RemoveAsync(EventItem e, Reply r2, CancellationToken ct2)
        {
            var now = clock();
            const string yes = "Yes, remove it", no = "Keep it";
            await AskAsync(r2, $"Remove {e.Title}, {When.Span(e.Start, e.End, e.AllDay, now)}?", [yes, no], async (text, r3, ct3) =>
            {
                if (text != yes && !Yes().IsMatch(text))
                {
                    if (text != no && !No().IsMatch(text)) return false;
                    await r3.SayAsync("OK, it stays.");
                    return true;
                }
                var id = await calendar.RemoveAsync(e, ct3);
                using var store = Open();
                var undo = store.Log($"Removed {e.Title}", When.Span(e.Start, e.End, e.AllDay, now), "removed", new Removed(id), clock());
                await r3.SayAsync("Removed.");
                await r3.ShowAsync(new("removed") { Title = e.Title, Sub = When.Span(e.Start, e.End, e.AllDay, now), Undo = undo });
                return true;
            }, confirm: true);
        }
    }

    // ---- My day ----

    static AgendaLine Line(EventItem e, DateTime now) => new(
        LastsAllDay(e) ? "All day" : $"{e.Start:HH:mm}", e.Title,
        string.Join(". ", new[] { LastsAllDay(e) ? null : Length(e.End - e.Start), string.IsNullOrWhiteSpace(e.Location) ? null : e.Location.Split('\n')[0] }.Where(x => x is not null)) is { Length: > 0 } sub ? sub : null,
        !e.AllDay && e.End <= now);

    static string Length(TimeSpan t) => t.TotalMinutes < 60 ? $"{t.TotalMinutes:0} min" : t.Minutes == 0 ? $"{t.TotalHours:0} h" : $"{(int)t.TotalHours} h {t.Minutes} min";

    async Task DayAsync(Step s, Reply r, CancellationToken ct)
    {
        var now = clock();
        if (s.Which is { } which) { await WhenIsAsync(which, s.LookUp ? s.Text : null, r, ct); return; }
        await r.DoingAsync("Looking in your calendar");
        var (from, to) = On(s.Date) ?? (Today, Today);
        if (to > from.AddDays(31)) to = from.AddDays(31);
        var events = await calendar.EventsAsync(from.ToDateTime(default), to.AddDays(1).ToDateTime(default), ct);
        if (s.Free) { await FreeAsync(events, from, to, r); return; }

        var one = from == to;
        var name = one ? When.OnDay(from.ToDateTime(default), now) : from == Today ? "this week" : $"from {When.Day(from.ToDateTime(default), now)} to {When.Day(to.ToDateTime(default), now)}";
        var left = events.Where(e => e.AllDay || e.End > now).ToList();
        var next = left.FirstOrDefault(e => !e.AllDay && e.Start > now);
        var dates = KeyDates.Coming(KeyDates.Load(home.Dates), now).Where(d => d.Covers(from, to)).ToList();
        var also = one || dates.Count == 0 ? "" : $", {(events.Count == 0 ? "but" : "and")} {Count(dates.Count, "date")} to keep in mind";
        if (events.Count == 0) await r.SayAsync($"Nothing in your calendar {name}{also}.");
        else if (one && from == Today)
            await r.SayAsync(left.Count == 0 ? "You're done for today." : $"{Count(left.Count, "thing")} left today.{(next is null ? "" : $" Next is {next.Title} at {next.Start:HH:mm}.")}");
        else await r.SayAsync($"{Count(events.Count, "thing")} {name}{also}.");
        if (one) foreach (var d in dates.Take(3)) await r.SayAsync($"{d.Title}: {Lower(d.Sub(now))}.{(d.Url is null ? "" : $" [{Prompts.Host(d.Url)}]({d.Url})")}");
        await RelatedAsync(left.Where(e => !e.Recurring || one).Select(e => e.Title), r);

        // What I've planned to study those days, when there's a plan.
        var plan = await StudyNowAsync(ct);
        List<StudyBlock> study = plan is null || to < Today ? [] : [.. plan.Today.Concat(to > Today ? await AheadAsync(plan, ct, to.DayNumber - Today.DayNumber) : []).Where(b => !b.Answered && b.Day >= from && b.Day <= to)];
        if (study.Count > 0) await r.SayAsync($"{(events.Count == 0 ? "But there's" : "And there's")} {Count(study.Count, "study block")}{(one ? $", {(study.Count == 1 ? "at" : "the first at")} {study[0].Start:HH:mm}" : "")}.");

        // Day by day, and the dates I mustn't miss on the day they start.
        var lines = new List<AgendaLine>();
        DateTime In(DateTime day) => day < from.ToDateTime(default) ? from.ToDateTime(default) : day;
        foreach (var day in events.Select(e => In(e.Start.Date)).Concat(one ? [] : dates.Select(d => In(d.From.ToDateTime(default)))).Concat(study.Select(b => b.Start.Date)).Distinct().Order())
        {
            if (!one) lines.Add(new(null, null, Day: When.Day(day, now)));
            if (!one) lines.AddRange(dates.Where(d => In(d.From.ToDateTime(default)) == day).Select(d => new AgendaLine("", d.Title,
                string.Join(". ", new[] { d.From == d.To ? null : $"Until {When.Day(d.To.ToDateTime(default), now)}", d.Note?.TrimEnd('.') }.Where(x => x is not null)) is { Length: > 0 } sub ? sub : null)));
            lines.AddRange(events.Where(e => In(e.Start.Date) == day).Select(e => (At: LastsAllDay(e) ? day : e.Start, Line: Line(e, now)))
                .Concat(study.Where(b => b.Start.Date == day).Select(b => (At: b.Start, Line: BlockLine(b, plan!)))).OrderBy(x => x.At).Select(x => x.Line));
        }
        if (lines.Count > 0) await r.ShowAsync(Card.Agenda(lines));
    }

    static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
    static string Lower(string s) => s.Length > 0 && (s.StartsWith("Until") || s.StartsWith("Last") || s.StartsWith("Today") || s.StartsWith("Tomorrow")) ? char.ToLower(s[0]) + s[1..] : s;

    /// <summary>The gaps of half an hour or more between 8 and 22.</summary>
    async Task FreeAsync(List<EventItem> events, DateOnly from, DateOnly to, Reply r)
    {
        var now = clock();
        var lines = new List<AgendaLine>();
        for (var d = from; d <= to && d < from.AddDays(7); d = d.AddDays(1))
        {
            var (at, end) = (d.ToDateTime(new(8, 0)), d.ToDateTime(new(22, 0)));
            if (at < now) at = Whole(now);
            var gaps = new List<(DateTime From, DateTime To)>();
            foreach (var e in events.Where(e => !LastsAllDay(e) && e.End > at && e.Start < end).OrderBy(e => e.Start))
            {
                if (e.Start > at) gaps.Add((at, e.Start));
                if (e.End > at) at = e.End;
            }
            if (at < end) gaps.Add((at, end));
            gaps = [.. gaps.Where(g => g.To - g.From >= TimeSpan.FromMinutes(30))];
            if (gaps.Count == 0) continue;
            if (from != to) lines.Add(new(null, null, Day: When.Day(d.ToDateTime(default), now)));
            lines.AddRange(gaps.Select(g => new AgendaLine($"{g.From:HH:mm}", $"Free until {g.To:HH:mm}", Length(g.To - g.From))));
        }
        var name = from == to ? When.OnDay(from.ToDateTime(default), now) : "then";
        // An exam without a time is still an exam, so what's there all day is said too.
        var whole = events.Where(LastsAllDay).DistinctBy(e => e.Uid).Take(3).ToList();
        foreach (var e in whole) await r.SayAsync($"{e.Title} is all day {When.OnDay(e.Start, now)}.");
        if (lines.Count == 0) { await r.SayAsync($"No gap of half an hour {name} between 8 and 22."); return; }
        var open = from == to && lines.Count == 1 && events.All(LastsAllDay);
        if (open && whole.Count > 0) { await r.SayAsync("Nothing else is planned."); return; }
        await r.SayAsync(open ? $"You're free all day {name}." : $"This is when you're free {name}.{(to >= from.AddDays(7) ? " It's the first week of it." : "")}");
        await r.ShowAsync(Card.Agenda(lines));
    }

    /// <summary>When something is. With a question it goes to Claude if my calendar doesn't know, like "when is Ramadan?".</summary>
    async Task WhenIsAsync(string which, string? question, Reply r, CancellationToken ct)
    {
        var now = clock();
        await r.DoingAsync("Looking in your calendar");
        var found = await FindEventsAsync(which, null, ct);
        if (found.Count == 0 && KeyDates.Fitting(KeyDates.Coming(KeyDates.Load(home.Dates), now), which).Count > 0)
        {
            await DatesAsync(new("dates") { Which = which }, r, true, ct);
            return;
        }
        if (found.Count == 0)
        {
            var before = (await calendar.EventsAsync(now.Date.AddDays(-60), now, ct)).Where(e => e.End <= now && which.ToLowerInvariant().Split(' ').Any(w => e.Title.ToLowerInvariant().Split(' ').Any(x => AlmostSame(w, x)))).MaxBy(e => e.Start);
            if (before is null && question is not null)
            {
                await r.SayAsync("That's not in your calendar.");
                r.Next();
                AnswerAsync(question, ct);
                return;
            }
            await r.SayAsync(before is null ? $"I can't find {which} in your calendar." : $"Nothing coming up. The last one was {before.Title}, {When.Span(before.Start, before.End, before.AllDay, now)}.");
            return;
        }
        var e = found[0];
        _it = (e, now);
        await r.SayAsync(IsOn(e, now) + Ahead(e));
        if (found.Count > 1) await r.ShowAsync(Card.Agenda(found.Skip(1).Take(4).SelectMany(x => OnItsDay(x, now))));
    }

    static string IsOn(EventItem e, DateTime now) =>
        $"{e.Title} is {When.OnDay(e.Start, now)}{(LastsAllDay(e) ? "" : e.End.Date == e.Start.Date && e.End - e.Start > TimeSpan.FromMinutes(15) ? $" from {e.Start:HH:mm} to {e.End:HH:mm}" : $" at {e.Start:HH:mm}")}{(string.IsNullOrWhiteSpace(e.Location) ? "" : $", {e.Location.Split('\n')[0]}")}.";

    static AgendaLine[] OnItsDay(EventItem e, DateTime now) => [new(null, null, Day: When.Day(e.Start, now)), Line(e, now)];

    // ---- Dates I mustn't miss ----

    async Task DatesAsync(Step s, Reply r, bool quick, CancellationToken ct)
    {
        var now = clock();
        var all = KeyDates.Load(home.Dates);
        var hits = KeyDates.Coming(all, now, s.Which);
        var mine = await MyExamsAsync(s.Which, all, ct);
        if (hits.Count == 0 && mine.Count == 0) { await r.SayAsync("I have no dates coming up. You can add your own in ~/.jarvis/dates.json."); return; }
        var lines = mine.Skip(1).Take(4).SelectMany(e => OnItsDay(e, now)).ToList();
        if (mine.Count > 0)
        {
            _it = (mine[0], now);
            await r.SayAsync(IsOn(mine[0], now) + Ahead(mine[0]));
        }
        if (hits.Count > 0)
        {
            var first = KeyDates.Closest(hits, s.Which);
            await r.SayAsync($"{first.Title}: {Lower(first.Sub(now))}{(mine.Count == 0 && Ahead(first.From) is { } far ? $", {far}" : "")}.{(first.Note is null ? "" : " " + first.Note)}{(first.Url is null ? "" : $" [{Prompts.Host(first.Url)}]({first.Url})")}");
            lines.AddRange(hits.Where(d => d != first).Take(5).SelectMany(d => new[] { new AgendaLine(null, null, Day: d.Sub(now)), new AgendaLine("", d.Title, d.Note) }));
        }
        if (lines.Count > 0) await r.ShowAsync(Card.Agenda(lines));

        // The alarms go in the calendar once, and only when I say so.
        using var store = Open();
        var rings = RingsLeft(all, store, now);
        if (rings.Count == 0 || quick || string.CompareOrdinal(store["no rings before"], $"{now:s}") > 0) return;
        const string yes = "Yes, remind me", no = "No thanks";
        r.Next();
        var names = rings.Select(x => $"- {x.Date.Title}").Distinct();
        await AskAsync(r, $"Should your phone ring when it's time? I'd put {Count(rings.Count, "reminder")} in your calendar, for:\n\n{string.Join("\n", names)}", [yes, no], async (text, r2, ct2) =>
        {
            if (text != yes && !Yes().IsMatch(text))
            {
                if (text != no && !No().IsMatch(text)) return false;
                using (var s2 = Open()) s2["no rings before"] = $"{clock().AddDays(7):s}"; // a no is a no, at least for a week
                await r2.SayAsync("OK. You can ask me about them any time.");
                return true;
            }
            await RingForDatesAsync(rings, r2, ct2);
            return true;
        }, confirm: true);
    }

    string Ahead(EventItem e) => Ahead(DateOnly.FromDateTime(e.Start)) is { } far ? $" That's {far}." : "";
    string? Ahead(DateOnly day) => day.DayNumber - Today.DayNumber is var days and > 1 and <= 60 ? $"in {days} days" : null;

    /// <summary>
    /// Exams in my own calendar, when that's what I ask about. The school's dates only say which weeks. An entry
    /// with a course code in those weeks is one too: the sign-up page calls it "X1234Y 0001" and never "exam".
    /// </summary>
    async Task<List<EventItem>> MyExamsAsync(string? which, List<KeyDate> school, CancellationToken ct)
    {
        var asked = KeyDates.Words(which ?? "");
        if (!asked.Contains("exam") || asked.Contains("sign")) return [];
        List<EventItem> exams;
        try { exams = await ExamsAheadAsync(school, ct); }
        catch (CalendarException) { return []; } // the school's dates are on this Mac, so those still come
        // "My exam in algorithms" is that one, if it's there.
        var named = exams.Where(e => KeyDates.Words(e.Title).Any(w => w != "exam" && asked.Any(a => AlmostSame(a, w)))).ToList();
        return named.Count > 0 ? named : exams;
    }

    async Task<List<EventItem>> ExamsAheadAsync(List<KeyDate> school, CancellationToken ct)
    {
        var now = clock();
        var all = await calendar.EventsAsync(now, now.AddDays(119), ct);
        var weeks = school.Where(d => KeyDates.Words(d.Title) is var words && words.Contains("exam") && !words.Contains("sign")).ToList();
        return all.Where(e => e.End > now && (KeyDates.Words(e.Title).Contains("exam") || (CourseCode().IsMatch(e.Title) && DateOnly.FromDateTime(e.Start) is var day && weeks.Any(w => w.Covers(day, day)))) && !AroundAnExam().IsMatch(e.Title) && !school.Any(d => SameName(d.Title, e.Title)))
            .DistinctBy(e => e.Uid).OrderBy(e => e.Start).ToList();
    }

    static string Key(KeyDate d, DateTime at) => $"rings {d.Title} {at:s}";
    static List<(KeyDate Date, DateTime At)> RingsLeft(List<KeyDate> all, JarvisStore store, DateTime now) =>
        [.. all.SelectMany(d => (d.Ring ?? []).Select(at => (d, at))).Where(x => x.at > now && store[Key(x.d, x.at)] is null).OrderBy(x => x.at)];

    async Task RingForDatesAsync(List<(KeyDate Date, DateTime At)> rings, Reply r, CancellationToken ct)
    {
        await r.DoingAsync("Putting them in your calendar");
        var now = clock();
        using var store = Open();
        var made = new List<EventItem>();
        try
        {
            foreach (var (d, at) in rings)
            {
                made.Add(await calendar.AddAsync(new EventDraft(d.Title, at, at.AddMinutes(15), false, null, string.Join("\n", new[] { d.Sub(at), d.Note, d.Url }.Where(x => x is not null)), false, 0), ct));
                store[Key(d, at)] = "1";
            }
        }
        finally
        {
            if (made.Count > 0)
            {
                var undo = store.Log($"Added {Count(made.Count, "reminder")}", "Dates from school", "dates", new DatesAdded(made, [.. rings.Take(made.Count).Select(x => Key(x.Date, x.At))]), now);
                await r.ShowAsync(new("reminder") { Title = Count(made.Count, "reminder"), Sub = $"The first is {made[0].Title}, {When.Day(made[0].Start, now)} at {made[0].Start:HH:mm}", Undo = undo });
            }
        }
        await r.SayAsync("Done. Your phone rings for each of them.");
    }

    sealed record DatesAdded(List<EventItem> Events, List<string> Keys);

    // ---- What I want remembered ----

    async Task LearntAsync(Step s, string message, Reply r)
    {
        var now = clock();
        var text = s.Text is { Length: > 0 } t ? t : message;
        var note = _notes.Add(text, s.About, now);
        using var store = Open();
        var undo = store.Log($"Noted: {s.Title ?? text}", "A note", "note", new NoteFile(note.File), now);
        await r.SayAsync("Saved. It comes back when it fits.");
        await r.ShowAsync(new("note") { Title = text.TrimEnd('.'), Sub = "In your notes", Undo = undo });
        if (s.About.Count > 0) return;
        // The AI thinks of the subjects while I go on, so "algorithms" finds a note about heapsort.
        Background = Task.Run(async () =>
        {
            try { if (await understand.SubjectsAsync(text) is { Count: > 0 } about) _notes.SetAbout(note.File, about); }
            catch (LetterException) { } // it's found by its own words anyway
        });
    }

    sealed record NoteFile(string File);

    async Task NotesAsync(Step s, Reply r)
    {
        var now = clock();
        var words = s.Text ?? s.Which ?? s.Title ?? "";
        var any = Notes.Words(words).Count == 0;
        var notes = any ? [.. _notes.All().Take(5)] : _notes.Find(words, 5, 0.01);
        using var store = Open();
        var thoughts = any ? [] : store.SearchThoughts(words).Where(t => t.Found is not null).Take(2).ToList();
        if (notes.Count == 0 && thoughts.Count == 0)
        {
            await r.SayAsync(any ? "You haven't told me anything yet. Say: Today I learnt that…" : $"I have no note about {words.Trim()}.");
            return;
        }
        if (notes.Count > 0)
            await r.SayAsync((any ? "The last things you told me:" : notes.Count == 1 ? "You told me this:" : "You told me these:")
                + "\n\n" + string.Join("\n", notes.Select(n => $"- {n.Text.ReplaceLineEndings(" ")} ({When.OnDay(n.Date.ToDateTime(default), now)})")));
        foreach (var t in thoughts) { r.Next(); await r.SayAsync($"I looked up **{t.Title}** {When.OnDay(t.Created, now)}:\n\n{t.Found}"); }
    }

    /// <summary>Notes that belong to what this is about. Never more than two, or I'd stop reading them.</summary>
    async Task RelatedAsync(IEnumerable<string> titles, Reply r)
    {
        var now = clock();
        var seen = new HashSet<string>();
        foreach (var title in titles.Distinct())
            foreach (var n in _notes.Find(title, 1))
            {
                if (seen.Count == 2 || !seen.Add(n.File)) continue;
                if (seen.Count == 1) r.Next();
                await r.SayAsync($"For {title}, you wrote {When.OnDay(n.Date.ToDateTime(default), now)}: {n.Text.ReplaceLineEndings(" ")}");
            }
    }

    // ---- Thoughts, look-ups and websites ----

    async Task ThoughtAsync(Step s, string message, Reply r)
    {
        var now = clock();
        using var store = Open();
        var same = store.SameThought(s.Title ?? message);
        if (same is not null)
        {
            store.SetLater(same.Id, now, same.Later); // it may have been put off
            if (same.Found is not null || worker.Busy(same.Id) || !s.LookUp)
            {
                await r.SayAsync(worker.Busy(same.Id) ? "I'm looking that up already."
                    : same.Found is not null ? "You have that one already, and it's ready under Thoughts."
                    : "You have that one already. It's under Thoughts.");
                return;
            }
            store.SetLook(same.Id, true);
        }
        var t = same ?? store.AddThought(s.Title ?? message, s.Text ?? message, s.LookUp, now);
        var undo = store.Log($"Saved {t.Title}", "A thought", "thought", new ThoughtId(t.Id), now, quiet: true);
        if (!s.LookUp) await r.SayAsync("Saved. It's under Thoughts.");
        else if (store.LooksToday(now) >= settings().LooksPerDay)
            await r.SayAsync($"Saved. I've looked up {settings().LooksPerDay} things today, so I'll do this one tomorrow. That leaves some of your Claude plan for you.");
        else
        {
            worker.Look(t);
            await r.SayAsync(worker.SignedOut
                ? "Saved. I can't look it up until you're signed in to Claude on your Mac."
                : "Saved. I'm looking it up now, and it'll be under Thoughts when it's ready. You can close this.");
        }
        await r.ShowAsync(new("thought") { Title = t.Title, Sub = s.LookUp ? "Being looked up" : "A thought", Undo = undo });
    }

    sealed record ThoughtId(long Id);

    async Task ThoughtsAsync(Reply r)
    {
        var now = clock();
        using var store = Open();
        var open = store.OpenThoughts(now);
        if (open.Count == 0) { await r.SayAsync("No thoughts saved. Say: I want to look at…, or Idea: …"); return; }
        await r.SayAsync($"You have {Count(open.Count, "thought")}:\n\n" + string.Join("\n", open.Take(12).Select(t =>
            $"- {t.Title}{(t.Ready && !t.Seen ? " (ready to look at)" : worker.Busy(t.Id) ? " (looking it up now)" : "")}")));
    }

    async Task LookAsync(Step s, string message, bool build, Reply r, CancellationToken ct)
    {
        var now = clock();
        var request = s.Text ?? message;
        var title = s.Title ?? request;
        using var store = Open();
        // It's saved first. If I leave before answering, it's looked up without my answers later.
        var t = store.SameThought(title);
        if (t is { Url: null } && !worker.Busy(t.Id)) { store.SetLater(t.Id, now, t.Later); store.SetLook(t.Id, !build); }
        else t = store.AddThought(title, request, !build, now);
        if (store.LooksToday(now) >= settings().LooksPerDay)
        {
            const string yes = "Do it anyway", no = "Tomorrow";
            await AskAsync(r, $"I've done {settings().LooksPerDay} of these today, and I leave the rest of your Claude plan for you. Do this one anyway?", [yes, no], async (text, r2, ct2) =>
            {
                if (text != yes && !Yes().IsMatch(text))
                {
                    if (text != no && !No().IsMatch(text)) return false;
                    await r2.SayAsync("OK. It's saved under Thoughts, and I'll do it tomorrow.");
                    return true;
                }
                await QuestionsAsync(t, request, build, r2, ct2);
                return true;
            });
            return;
        }
        await QuestionsAsync(t, request, build, r, ct);
    }

    /// <summary>Asks at most three things that change the result, one at a time, and then gets going.</summary>
    async Task QuestionsAsync(Thought t, string request, bool build, Reply r, CancellationToken ct)
    {
        await r.DoingAsync("Working out what to ask you");
        var questions = await worker.QuestionsAsync(request, build, ct);
        // Null means Claude can't be used at all. The job says why in the same words as always.
        await NextAsync(questions ?? [], [], r);

        async Task NextAsync(List<Prompts.Question> left, List<string> answers, Reply r2)
        {
            if (left.Count == 0) { Go(answers); return; }
            var q = left[0];
            var go = build ? "Just build it" : "Just look it up";
            await AskAsync(r2, q.Ask, [.. q.Choices, go], async (text, r3, _) =>
            {
                if (text == go) Go(answers);
                else await NextAsync(left[1..], [.. answers, $"{q.Ask} {text}"], r3);
                return true;
            }, anything: true, drop: () => { using var store = Open(); store.SetLook(t.Id, false); });
        }

        void Go(List<string> answers)
        {
            using var store = Open();
            var full = answers.Count == 0 ? request : $"{request}\n\nWhat they answered:\n{string.Join("\n", answers.Select(a => "- " + a))}";
            store.SetText(t.Id, full);
            t = t with { Text = full };
            _job = build ? worker.Build(t) : worker.Look(t);
        }
    }

    async Task ChangeAsync(string message, Reply r)
    {
        if (LastSite() is not { Url: { } url } t) { await r.SayAsync("Which website do you mean? Build one first."); return; }
        await r.DoingAsync("Changing the website");
        _job = worker.Change(t, url.Split('/')[1], message);
    }

    /// <summary>The website it built or changed in the last two hours.</summary>
    Thought? LastSite()
    {
        using var store = Open();
        return store.LastSite(clock().AddHours(-2));
    }

    /// <summary>Claude only hears what it said itself just before. What we said about my calendar and notes stays on the Mac.</summary>
    void AnswerAsync(string question, CancellationToken ct) =>
        _job = worker.Answer(question, [.. Recent().Where(b => b.Web)], () => understand.AnswerAsync(question, ct));

    /// <summary>Passes on what a job does while I'm watching. A look-up goes on without me, an answer doesn't.</summary>
    async Task FollowAsync(Job job, string message, Reply r, CancellationToken ct)
    {
        _following = job;
        try
        {
            await foreach (var line in job.Lines.Reader.ReadAllAsync(ct)) await r.PassAsync(line);
            Remember(message, r.Said, web: true);
            if (job.Thought == 0 || !job.Ok) return;
            using var store = Open();
            store.SetSeen(job.Thought);
        }
        finally
        {
            if (_following == job) _following = null;
            if (job.Thought == 0) job.Stop.Cancel();
        }
    }

    /// <summary>Stops what I'm waiting for right now, and says if there was something. Look-ups in the background go on.</summary>
    public bool Stop()
    {
        if (_following is not { } job) return false;
        job.Stop.Cancel();
        return true;
    }

    static async Task HelpAsync(Reply r) => await r.SayAsync("""
        Say it like you'd say it to a person, in English or Swedish. For example:

        - **Remind me** tomorrow at 5 to call home
        - **Dentist on 7 January at 2**, and later: make it 3 instead
        - **What do I have** on Thursday? When am I free?
        - **Empty my head**, and then everything you're thinking about. I sort it into your calendar, reminders and thoughts
        - **I want to look at** leasing a car. I look it up, and it waits under Thoughts
        - **Look up** the cheapest train to Stockholm
        - **Today I learnt** that heapsort isn't stable. It comes back when it fits
        - **When are my exams?**
        - **Make a study plan**, **ask me questions**, or **I can't start**
        - **I've got 20 minutes**. You get one thing that fits
        - **Build a website** for a barbershop
        - **What did you apply to** today? Or: stop applying

        I never pay, order or sign anything for you, and I only send the job applications you've started yourself. You can undo what I do in your calendar.
        """);

    // ---- The jobs it applies for ----

    async Task JobsAsync(Step s, Reply r, CancellationToken ct)
    {
        var now = await jobs.NowAsync(ct);
        var time = Time(s.Start);
        if (s.Which == "stop")
        {
            if (now.On) await jobs.StopAsync(ct);
            await r.SayAsync((now.On ? "Stopped. No more forms are sent until you start it again." : "It's off already, so no forms are sent.")
                + (now.Emails.Queued > 0 ? $" {Many(now.Emails.Queued, "email")} to companies still wait their turn. You stop those under People in Jobs." : ""));
            return;
        }
        if (s.Which is "start" or "time")
        {
            // I have to see what it sends and what I say yes to, once.
            if (!now.Started) { await r.SayAsync("Open Autopilot in Jobs and press Start there the first time, so you see what it sends. After that you can tell me."); return; }
            if (s.Which == "time" && time is { } at)
            {
                await jobs.TimeAsync(at, ct);
                await r.SayAsync($"It applies at {at:HH:mm} every day from now on." + (now.On ? "" : " It's off right now. Say \"start applying\" to turn it on."));
                return;
            }
            await jobs.StartAsync(time, ct);
            await r.SayAsync($"Started. It applies every day at {time?.ToString("HH:mm") ?? now.Time}. {Ready(now)}");
            return;
        }

        // Days looks ahead, and this is about what's behind: "this week" ends today, and "Monday" was the last one.
        bool week = s.Date is { } said && (said.Contains("week") || said.Contains("vecka"));
        var (from, to) = s.Date == "yesterday" ? (Today.AddDays(-1), Today.AddDays(-1)) : Days.Read(s.Date, Today) ?? (Today, Today);
        if (week) (from, to) = (Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7)), Today);
        else if (from > Today) (from, to) = (from.AddDays(-7), to.AddDays(-7));
        string Past(DateTime d) => (clock().Date - d.Date).Days switch { 0 => "today", 1 => "yesterday", _ => "on " + When.Day(d, clock()) };
        var then = now.Applied.Where(a => DateOnly.FromDateTime(a.At) >= from && DateOnly.FromDateTime(a.At) <= to).ToList();
        var day = week ? "this week" : Past(from.ToDateTime(default));
        if (then.Count > 0)
        {
            await r.SayAsync($"{Many(then.Count, "job")} {day}:");
            await r.ShowAsync(Card.Agenda(then.Take(12).Select(a => new AgendaLine(from == to ? a.At.ToString("HH:mm") : When.Day(a.At, clock()), a.Headline, a.Employer))));
        }
        else await r.SayAsync($"Nothing {day}." + (now.Applied is [var last, ..] ? $" The last one was \"{last.Headline}\"{(last.Employer is null ? "" : $" at {last.Employer}")}, {Past(last.At)}." : ""));
        if (s.Date is null || from == Today)
            await r.SayAsync(now.Stopped is { } why ? $"It has stopped: {why}" : !now.On ? $"The daily run is off. {Ready(now)}" : now.DoneToday ? "It's done for today." : $"It starts at {now.Time} every day. {Ready(now)}");
    }

    static string Many(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
    static string Ready(JobsNow n) => (n.Ready == 0 ? "No job is ready yet." : $"{Many(n.Ready, "job")} {(n.Ready == 1 ? "is" : "are")} ready.")
        + (n.Held > 0 ? $" {Many(n.Held, "job")} {(n.Held == 1 ? "waits" : "wait")} for an answer from you in Jobs." : "");

    // ---- Undo, and the taps under Thoughts ----

    async Task UndoLastAsync(Reply r, CancellationToken ct)
    {
        Deed? last;
        using (var store = Open()) last = store.LastDeed(clock().AddHours(-24));
        if (last is null) { await r.SayAsync("There's nothing to undo."); return; }
        if (clock() - last.At < TimeSpan.FromMinutes(20)) { await Now(r, ct); return; }
        // A while ago: it may not be what I mean anymore.
        const string yes = "Yes, undo it", no = "Leave it";
        await AskAsync(r, $"Last thing, {(last.At.Date == clock().Date ? "" : "yesterday ")}at {last.At:HH:mm}: {last.Title}. Undo that?", [yes, no], async (text, r2, ct2) =>
        {
            if (text != yes && !Yes().IsMatch(text)) return false;
            await Now(r2, ct2);
            return true;
        }, confirm: true);

        async Task Now(Reply to, CancellationToken ct2)
        {
            await UndoAsync(last.Id, ct2);
            await to.SayAsync($"Undone: {last.Title}.");
        }
    }

    public async Task UndoAsync(long id, CancellationToken ct = default)
    {
        using var store = Open();
        var d = store.FindDeed(id) ?? throw new InvalidOperationException("I can't find that one anymore.");
        if (d.Undone) return;
        T Data<T>() => JsonSerializer.Deserialize<T>(d.Data) ?? throw new InvalidOperationException("That one can't be undone.");
        switch (d.Kind)
        {
            case "event": await calendar.DeleteAsync(Data<EventItem>(), ct); _it = null; break;
            case "dates":
                var added = Data<DatesAdded>();
                foreach (var e in added.Events) await calendar.DeleteAsync(e, ct);
                foreach (var k in added.Keys) store[k] = null;
                break;
            case "moved":
                var m = Data<Moved>();
                await calendar.ChangeAsync(m.Now, new EventDraft(m.Before.Title, m.Before.Start, m.Before.End, m.Before.AllDay, m.Before.Location, m.Before.Notes), ct);
                _it = (m.Before, clock());
                break;
            case "removed": await calendar.PutBackAsync(Data<Removed>().Id, ct); break;
            case "note": _notes.Remove(Data<NoteFile>().File); break;
            case "thought": worker.Stop(Data<ThoughtId>().Id); store.SetState(Data<ThoughtId>().Id, "gone"); break;
            case "tap": var was = Data<Tap>(); store.SetState(was.Id, was.State); store.SetLater(was.Id, was.ShowFrom, was.Later); break;
            case "site": var c = Data<SiteChange>(); Sites.PutBack(home.Sites, c.Slug, c.Old); break;
            default: throw new InvalidOperationException("That one can't be undone.");
        }
        store.SetUndone(id);
    }

    sealed record Tap(long Id, string State, DateTime ShowFrom, int Later);

    /// <summary>Done, later, look or seen, from the list. Gives the number for undoing it, if there's something to undo.</summary>
    public long? Touch(long id, string what)
    {
        var now = clock();
        using var store = Open();
        var t = store.FindThought(id) ?? throw new InvalidOperationException("That thought isn't there anymore.");
        switch (what)
        {
            case "seen": store.SetSeen(id); return null;
            case "look": store.SetLook(id, true); worker.Look(t); return null;
            case "done": store.SetState(id, "done"); break;
            case "later": store.SetLater(id, now.Date.AddDays(Late ? 0 : 1).AddHours(8), t.Later + 1); break;
            default: throw new InvalidOperationException("I don't know that button.");
        }
        return store.Log(what == "done" ? $"Done with {t.Title}" : $"Later: {t.Title}", "A thought", "tap", new Tap(id, t.State, t.ShowFrom, t.Later), now, quiet: true);
    }

    // ---- What the page shows, and what happens by itself ----

    public object State()
    {
        var now = clock();
        using var store = Open();
        var open = store.OpenThoughts(now);
        return new
        {
            paused = store.Paused,
            signedOut = store["signed out"] == "1",
            more = Math.Max(0, open.Count - 3),
            thoughts = open.Take(3).Select(t => new
            {
                t.Id, t.Title, t.Url,
                sub = t.Later >= 2 && !t.Ready ? "Still want it?" : t.Found is { } f ? FirstLine(f) : $"Saved {When.OnDay(t.Created, now)}",
                ready = t.Ready && !t.Seen,
                looking = worker.Busy(t.Id),
                found = t.Found,
                note = t.Problem,
                look = t.Look || t.Ready,
                sources = t.Sources,
                related = _notes.Find(t.Title, 1).Select(n => new { n.Text }),
            }),
            did = store.DeedsSince(now.Date, 5).Select(d => new { d.Title, sub = $"{d.Sub}. At {d.At:HH:mm}", undo = d.Undone || d.Kind == "none" ? (long?)null : d.Id, d.Undone }),
        };
    }

    static string FirstLine(string found)
    {
        var line = found.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('|') && !l.StartsWith('#')) ?? "Ready";
        line = line.Replace("**", "");
        return line.Length > 90 ? line[..line.LastIndexOf(' ', 90)] + "…" : line;
    }

    public void Pause(bool paused)
    {
        using var store = Open();
        store.Paused = paused;
        if (paused) worker.StopAll();
    }

    /// <summary>Now and then: looks up what's waiting, puts old thoughts away and copies everything once a day.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var now = clock();
        using var store = Open();
        Backup(store, now);
        store.PutAwayOld(now);
        if (store.Paused) return;
        foreach (var t in store.Waiting(now.AddHours(-1)))
        {
            if (store.LooksToday(now) >= settings().LooksPerDay || worker.Busy(t.Id)) continue;
            await worker.Look(t).Done.WaitAsync(ct);
            if (worker.SignedOut) return; // the others would say the same
        }
    }

    /// <summary>The notes and the database, once a day, the last 14.</summary>
    void Backup(JarvisStore store, DateTime now)
    {
        var dir = Path.Combine(home.Backups, $"{now:yyyy-MM-dd}");
        if (Directory.Exists(dir)) return;
        Directory.CreateDirectory(dir);
        store.CopyTo(Path.Combine(dir, "jarvis.db"));
        Sites.Copy(home.Notes, Path.Combine(dir, "notes"));
        foreach (var old in Directory.EnumerateDirectories(home.Backups).Where(d => BackupName().IsMatch(Path.GetFileName(d))).OrderDescending().Skip(14))
            Directory.Delete(old, recursive: true);
    }

    [GeneratedRegex(@"^(never ?mind|forget (it|that|about it)|stop|cancel( it| that)?|leave it|undo( it| that)?|strunta? i det|glöm det|avbryt|ångra( det| den)?)[.!]?$", RegexOptions.IgnoreCase)] private static partial Regex NeverMind();
    [GeneratedRegex(@"^(no|nope|nej|no,? thanks?( you)?|nej,? tack)[.!]?$", RegexOptions.IgnoreCase)] private static partial Regex OnlyNo();
    [GeneratedRegex(@"\b(site|web ?site|page|header|footer|button|colou?rs?|font|background|logo|menu|headline|section|darker|lighter|sajt(en)?|sidan?|hemsidan?|knapp(en)?|färg(en|erna)?|bakgrund(en)?|rubrik(en)?|meny(n)?|mörkare|ljusare)\b", RegexOptions.IgnoreCase)] private static partial Regex SiteWords();
    [GeneratedRegex(@"^(y|ye|yes+|yea|yeah|ya|yh|yep|yup|sure|ofc|of course|do it|ok|okay|go ahead|ja|japp|absolut|gör det|kör)\b", RegexOptions.IgnoreCase)] private static partial Regex Yes();
    [GeneratedRegex(@"^(n|no|nope|nah|nvm|never ?mind|not now|leave it|keep|don'?t|nej|behåll|låt)\b", RegexOptions.IgnoreCase)] private static partial Regex No();
    [GeneratedRegex(@"^(it|that|this|that one|this one|den|det|den där|det där)$", RegexOptions.IgnoreCase)] private static partial Regex It();
    [GeneratedRegex(@"\b(everything|all|every|allt|alla|samtliga|hela)\b", RegexOptions.IgnoreCase)] private static partial Regex Everything();
    [GeneratedRegex(@"\b(study\w*|revis\w+|practi[cs]e|prep\w*|old|results?|before|after|plugga\w*|förbered\w*|repet\w*|öva|gam(mal|la)|resultat|inför|innan|efter|sign|anmäl\w*)\b", RegexOptions.IgnoreCase)] private static partial Regex AroundAnExam();
    [GeneratedRegex(@"\b\p{L}\d{4}\p{L}\b")] private static partial Regex CourseCode();
    [GeneratedRegex(@"^\d{4}-\d\d-\d\d$")] private static partial Regex BackupName();
}
