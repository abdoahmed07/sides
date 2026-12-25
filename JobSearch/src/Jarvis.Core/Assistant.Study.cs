using Agenda.Core;

namespace Jarvis.Core;

/// <summary>Studying: the questions about how I do it, the plan, "I can't start", and questions from my slides.</summary>
public sealed partial class Assistant
{
    const int ShortStart = 10;

    Task StudyAsync(Step s, Reply r, bool quick, CancellationToken ct) => s.Which switch
    {
        "today" => StudyDayAsync(r, quick, ct),
        "start" => CantStartAsync(r, quick, ct),
        "quiz" => QuizAsync(s.Text, r, quick, ct),
        "gap" => GapAsync(s.In ?? 20, r, quick, ct),
        "change" => quick ? OnThePage(r) : HabitsAsync(r, ct),
        "done" or "half" or "missed" => TellAsync(s.Which, r, ct),
        _ => PlanAsync(r, quick, ct),
    };

    bool Studying()
    {
        using var store = Open();
        return store.StudyBlocks().Any(b => b.State == "on" && b.Day == Today);
    }

    static Task OnThePage(Reply r) => r.SayAsync("I have a few questions first. Open your dashboard and say it there.");

    // ---- The questions, once ----

    sealed record Habit(string Question, string[] Choices, Func<StudyHabits, string, StudyHabits?> Read);

    static readonly Habit[] Habits =
    [
        new("When do you study best?", ["Morning", "Afternoon", "Evening", "It varies"], (h, t) => StudyWords.Part(t) is { } p ? h with { Best = p } : StudyWords.Varies(t) ? h with { Best = null } : null),
        new("How long can you keep going before you need a break?", ["25 minutes", "45 minutes", "90 minutes"], (h, t) => StudyWords.Minutes(t) is { } m ? h with { Block = m } : null),
        new("How much would you really do in a day? A little that happens beats a lot that doesn't.", ["1 hour", "2 hours", "3 hours", "4 hours"], (h, t) => StudyWords.Hours(t) is { } n ? h with { Hours = n } : null),
        new("Which days do you want free? Write it if it's more than one.", ["None", "Friday", "Saturday", "Sunday"], (h, t) => StudyWords.Days(t) is { Count: < 7 } d ? h with { Off = d } : null),
        new("What helps you most?", ["Old exams", "Exercises", "My own notes", "Getting questions"], (h, t) => StudyWords.Way(t) is { } w ? h with { Helps = w } : null),
    ];

    async Task PlanAsync(Reply r, bool quick, CancellationToken ct)
    {
        await r.DoingAsync("Looking for your exams");
        using var store = Open();
        var inCalendar = await ExamsAheadAsync(KeyDates.Load(home.Dates), ct);
        var have = store.StudyExams().Where(e => e.End > clock()).ToList();
        var fresh = inCalendar.Select(e => (Event: e, Key: ExamKey(e))).DistinctBy(x => x.Key).Where(x => have.All(h => h.Key != x.Key)).ToList();
        if (have.Count == 0 && fresh.Count == 0)
        {
            await r.SayAsync("I can't see an exam in your calendar. Tell me about it first, like \"Exam in geology 14 January at 9\". Then ask me for a plan again.");
            return;
        }
        if (StudyHabits.Load(home.Study) is null)
        {
            if (quick) { await OnThePage(r); return; }
            await r.SayAsync($"{(fresh.Count == 1 ? $"I can see {fresh[0].Key} {When.OnDay(fresh[0].Event.Start, clock())}." : $"I can see {fresh.Count} exams: {string.Join(", ", fresh.Select(f => f.Key))}.")} A few questions first, then you get a plan. It takes a minute.");
            await HabitsAsync(r, ct);
            return;
        }
        if (fresh.Count > 0 && !quick) { await ExamQuestionsAsync([.. fresh.Select(f => f.Event)], 1, 2 * fresh.Count, r, ct); return; }
        await ShowPlanAsync(r, ct);
    }

    async Task HabitsAsync(Reply r, CancellationToken ct)
    {
        using var store = Open();
        var have = store.StudyExams();
        var fresh = (await ExamsAheadAsync(KeyDates.Load(home.Dates), ct)).DistinctBy(ExamKey).Where(e => have.All(h => h.Key != ExamKey(e))).ToList();
        await HabitAsync(0, new(), fresh, r);
    }

    async Task HabitAsync(int i, StudyHabits so, List<EventItem> exams, Reply r)
    {
        var all = Habits.Length + 2 * exams.Count;
        r.Next();
        await AskAsync(r, $"**{i + 1} of {all}.** {Habits[i].Question}", [.. Habits[i].Choices], async (text, r2, ct2) =>
        {
            // "Idk" and "whatever" keep what it starts with.
            if ((Habits[i].Read(so, text) ?? (StudyWords.Varies(text) ? so : null)) is not { } next) return false;
            if (i + 1 < Habits.Length) { await HabitAsync(i + 1, next, exams, r2); return true; }
            using (var store = Open()) next.Save(home.Study, StudySeen.From(next, store.StudyBlocks()).Lines);
            if (exams.Count > 0) await ExamQuestionsAsync(exams, Habits.Length + 1, all, r2, ct2);
            else { await AgainAsync(r2, ct2); await ShowPlanAsync(r2, ct2); }
            return true;
        });
    }

    /// <summary>Two questions about each exam: how much I know, and what's in it.</summary>
    async Task ExamQuestionsAsync(List<EventItem> exams, int n, int all, Reply r, CancellationToken ct)
    {
        var e = exams[0];
        var key = ExamKey(e);
        r.Next();
        await AskAsync(r, $"**{n} of {all}.** How much of {key} do you know already?", ["Hardly anything", "Some of it", "Most of it"], async (text, r2, _) =>
        {
            if (StudyWords.Level(text) is not { } level) return false;
            r2.Next();
            await AskAsync(r2, $"**{n + 1} of {all}.** What's in {key}? Write the parts with a comma between, like \"sorting, graphs, trees\".", ["I don't know yet"], async (parts, r3, ct3) =>
            {
                using (var store = Open()) store.SaveExam(new(key, e.Title, e.Start, e.End, level, StudyWords.Parts(parts)));
                if (exams.Count > 1) { await ExamQuestionsAsync(exams[1..], n + 2, all, r3, ct3); return true; }
                await AgainAsync(r3, ct3);
                await ShowPlanAsync(r3, ct3, first: true);
                return true;
            }, anything: true);
            return true;
        });
    }

    /// <summary>"G0010N 0009" is G0010N, and "Exam in geology" is Geology.</summary>
    static string ExamKey(EventItem e)
    {
        if (CourseCode().Match(e.Title) is { Success: true } code) return code.Value.ToUpperInvariant();
        var name = ExamWords().Replace(e.Title, " ").Trim(' ', ':', '-', ',', '.');
        return name.Length == 0 ? e.Title.Trim() : char.ToUpper(name[0]) + name[1..];
    }

    // ---- The plan ----

    async Task ShowPlanAsync(Reply r, CancellationToken ct, bool first = false)
    {
        await r.DoingAsync("Planning");
        var now = clock();
        if (await StudyNowAsync(ct) is not { Exams.Count: > 0 } p) { await PlanAsync(r, true, ct); return; }
        var ahead = await AheadAsync(p, ct);
        var e = p.Exams[0];
        r.Next();
        var (has, wants) = StudyPlan.Room(e, ahead.Concat(p.Today.Where(b => !b.Answered)), p.Before);
        await r.SayAsync($"{(first ? "Your plan is ready. " : "")}{Left(e)}, and there's room for about {Count((int)Math.Max(1, Math.Round(has)), "hour")} of studying before that.");
        if (wants > has * 1.3) await r.SayAsync($"From where you are I'd like more, about {wants:0} hours, so start with what comes up most in old exams.");
        var lines = new List<AgendaLine>();
        foreach (var day in p.Today.Where(b => !b.Answered).Concat(ahead).GroupBy(b => b.Day).Take(3))
        {
            lines.Add(new(null, null, Day: When.Day(day.Key.ToDateTime(default), now)));
            lines.AddRange(day.Select(b => BlockLine(b, p)));
        }
        if (lines.Count > 0) await r.ShowAsync(Card.Agenda(lines));
        if (first) await r.SayAsync("\n\nIt's on your dashboard. Tap how each block went, and what you don't get to moves by itself. Give me your slides there too, and I'll make questions from them.");
    }

    AgendaLine BlockLine(StudyBlock b, StudyNow p) => new($"{b.Start:HH:mm}", StudyPlan.Title(b, p.Habits),
        string.Join(". ", new[] { p.Exams.Count > 1 ? b.Exam : null, Length(TimeSpan.FromMinutes(b.Minutes)), b.State switch { "done" => "Done", "half" => "Half done", "missed" => "Didn't start", _ => null } }.OfType<string>()), b.Answered);

    string Left(StudyExam e) => (e.Day.DayNumber - Today.DayNumber) switch { <= 0 => $"{e.Key} is today", 1 => $"{e.Key} is tomorrow", var d => $"{d} days left to {e.Key}" };

    async Task StudyDayAsync(Reply r, bool quick, CancellationToken ct)
    {
        await r.DoingAsync("Looking at your plan");
        if (await StudyNowAsync(ct) is not { Exams.Count: > 0 } p) { await PlanAsync(r, quick, ct); return; }
        var left = p.Today.Where(b => !b.Answered).ToList();
        if (left.Count == 0)
        {
            var next = (await AheadAsync(p, ct)).FirstOrDefault();
            await r.SayAsync(p.Today.Any(b => b.State == "done") ? "You're done studying for today." : "Nothing to study today.");
            if (next is not null) await r.SayAsync($"Next is {StudyPlan.Title(next, p.Habits)}, {When.OnDay(next.Start, clock())} at {next.Start:HH:mm}.");
            return;
        }
        await r.SayAsync($"{Left(p.Exams[0])}. {Count(left.Count, "block")} left today.");
        await r.ShowAsync(Card.Agenda(p.Today.Select(b => BlockLine(b, p))));
    }

    /// <summary>What there is to study today, and all it's worked out from.</summary>
    public sealed record StudyNow(StudyHabits Habits, List<StudyExam> Exams, List<StudyBlock> Before, List<StudyBlock> Today, bool NoCalendar)
    {
        /// <summary>From the last day I studied and never said how it went.</summary>
        public List<StudyBlock> Open => Before.Where(b => b.State == "open").GroupBy(b => b.Day).MaxBy(g => g.Key)?.ToList() ?? [];
    }

    readonly SemaphoreSlim _planning = new(1, 1);

    /// <summary>
    /// The blocks for today. They're made the first time someone asks each day, and again when something new in my
    /// calendar is in the way. Null when I haven't answered the questions yet.
    /// </summary>
    async Task<StudyNow?> StudyNowAsync(CancellationToken ct, bool again = false, int pause = 0)
    {
        if (StudyHabits.Load(home.Study) is not { } habits) return null;
        await _planning.WaitAsync(ct);
        try
        {
            var now = clock();
            using var store = Open();
            store.LeaveOpen(now);
            var (events, down) = await EventsOrNoneAsync(now.Date, now.Date.AddDays(1), ct);
            var key = $"{now:yyyy-MM-dd} {habits.Best} {habits.Block} {habits.Hours} {string.Join(",", habits.Off)}"; // changing the note plans today again too
            var made = store["study day"] == key;
            if (!made && !down) await MovedExamsAsync(store, ct);
            var exams = store.StudyExams().Where(e => e.End > now).ToList();
            var today = store.StudyBlocks("start >= $d AND start < $n", ("$d", $"{now.Date:s}"), ("$n", $"{now.Date.AddDays(1):s}"));
            var clash = today.Any(b => b.State == "planned" && b.Start > now && events.Any(e => !LastsAllDay(e) && e.Start < b.End && e.End > b.Start));
            if (!made || again || clash)
            {
                store.DropPlanned(now);
                var before = store.StudyBlocks();
                store.AddBlocks(StudyPlan.Make(now.AddMinutes(pause), Today, habits, exams, events, before));
                store["study day"] = key;
                habits.Save(home.Study, StudySeen.From(habits, before).Lines);
            }
            var all = store.StudyBlocks();
            return new(habits, exams, all, [.. all.Where(b => b.Day == Today)], down);
        }
        finally { _planning.Release(); }
    }

    Task AgainAsync(Reply r, CancellationToken ct) => StudyNowAsync(ct, again: true);

    /// <summary>The days after today, as they look right now.</summary>
    async Task<List<StudyBlock>> AheadAsync(StudyNow p, CancellationToken ct, int days = 60)
    {
        if (p.Exams.Count == 0) return [];
        var tomorrow = clock().Date.AddDays(1);
        var last = DateOnly.FromDateTime(tomorrow.AddDays(Math.Min(days, 100)));
        if (p.Exams.Max(e => e.Day) is var end && end < last) last = end;
        var (events, _) = await EventsOrNoneAsync(tomorrow, last.ToDateTime(default).AddDays(1), ct);
        return StudyPlan.Make(tomorrow, last, p.Habits, p.Exams, events, p.Before);
    }

    async Task<(List<EventItem> Events, bool Down)> EventsOrNoneAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        if (to <= from) return ([], false);
        try { return (await calendar.EventsAsync(from, to, ct), false); }
        catch (CalendarException) { return ([], true); } // a plan that doesn't know my appointments beats no plan
    }

    /// <summary>An exam that got a time or another day in my calendar moves in the plan too.</summary>
    async Task MovedExamsAsync(JarvisStore store, CancellationToken ct)
    {
        try
        {
            var there = (await ExamsAheadAsync(KeyDates.Load(home.Dates), ct)).GroupBy(ExamKey).ToDictionary(g => g.Key, g => g.First());
            foreach (var e in store.StudyExams())
                if (there.TryGetValue(e.Key, out var now) && (now.Start, now.End) != (e.Start, e.End)) store.SaveExam(e with { Start = now.Start, End = now.End });
        }
        catch (CalendarException) { }
    }

    // ---- One block ----

    /// <summary>A tap on a block: start, short, done, half, missed or plan. Gives a line to show, if there's something to say.</summary>
    public async Task<string?> BlockAsync(long id, string what, CancellationToken ct = default)
    {
        var now = clock();
        using var store = Open();
        var b = store.StudyBlock(id) ?? throw new InvalidOperationException("That block isn't there anymore.");
        switch (what)
        {
            case "start" or "short":
                foreach (var other in store.StudyBlocks("state = 'on' AND id != $id", ("$id", id))) store.SetBlock(other.Id, "planned", null);
                store.SetBlock(id, "on", b.State == "on" ? b.Began : now);
                store["study short"] = what == "short" ? $"{id}" : null;
                return null;
            case "plan": store.SetBlock(id, b.Day < Today ? "open" : "planned", null); return null;
            case "done" or "half" or "missed": break;
            default: throw new InvalidOperationException("I don't know that button.");
        }
        store.SetBlock(id, what, b.Began);
        if (b.Day != Today) return null;
        if (what == "done") return (store.StudyBlocks("state = 'done' AND start >= $w", ("$w", $"{now.Date.AddDays(-6):s}")).Sum(x => x.Minutes)) is var week and >= 60 ? $"{Length(TimeSpan.FromMinutes(week))} this week." : null;
        if (what == "half") return "Half counts too.";
        // What didn't happen gets a new time today if there's room, and otherwise the days after take it.
        var had = store.StudyBlocks("state = 'planned' AND start >= $d", ("$d", $"{now.Date:s}")).Select(x => x.Start).ToHashSet();
        var p = await StudyNowAsync(ct, again: true, pause: 30);
        return p?.Today.FirstOrDefault(x => x.State == "planned" && !had.Contains(x.Start)) is { } moved ? $"New time: {moved.Start:HH:mm}." : "It moves to the days after.";
    }

    /// <summary>"I'm done studying" is about the block that's on, or the last one that should have been.</summary>
    async Task TellAsync(string what, Reply r, CancellationToken ct)
    {
        var p = await StudyNowAsync(ct);
        var b = p?.Today.FirstOrDefault(x => x.State == "on") ?? p?.Today.LastOrDefault(x => x.State == "planned" && x.Start <= clock()) ?? p?.Today.FirstOrDefault(x => x.State == "planned");
        if (p is null || b is null) { await r.SayAsync(what == "done" ? "Well done." : "That's fine. Tomorrow is a new day."); return; }
        var said = await BlockAsync(b.Id, what, ct);
        await r.SayAsync($"{(what switch { "done" => "Well done.", "half" => "Good that you started.", _ => "That's fine." })} {StudyPlan.Title(b, p.Habits)}: {(what switch { "done" => "done", "half" => "half done", _ => "not today" })}.{(said is null || what == "half" ? "" : " " + said)}");
    }

    /// <summary>What to say on the Mac right now: a block begins, or the time I set has run out. Asked every half minute.</summary>
    public async Task<(string Title, string Text)?> StudyNoticeAsync(CancellationToken ct = default)
    {
        if (StudyHabits.Load(home.Study) is not { } habits) return null;
        var now = clock();
        var day = $"{now:yyyy-MM-dd}";
        using var store = Open();
        if (store.Paused) return null;
        if (store["study day"]?.StartsWith(day) != true) await StudyNowAsync(ct);
        var today = Blocks();
        if (today.FirstOrDefault(b => b.State == "on") is { Began: { } began } on)
        {
            var isShort = store["study short"] == $"{on.Id}";
            var over = began.AddMinutes(isShort ? ShortStart : on.Minutes);
            if (now < over || now > over.AddMinutes(10) || store["study up"] == $"{on.Id} {over:s}") return null;
            store["study up"] = $"{on.Id} {over:s}";
            return isShort ? ("Ten minutes done", "Keep going, or stop here. Both count.") : ("Time's up", $"How did it go with {StudyPlan.Title(on, habits)}? Tap it on your dashboard, then take a break.");
        }
        // Three messages a day at most, the morning one too, so they don't become something to swipe away.
        var told = (store["study told"] ?? "").Split(' ') is [var on1, .. var ids] && on1 == day ? ids : [];
        if (told.Length + (store["morning"] == day ? 1 : 0) >= 3 || Due() is null) return null;
        await StudyNowAsync(ct); // something new in my calendar may have moved it
        today = Blocks();
        if (Due() is not { } next) return null;
        store["study told"] = $"{day} {string.Join(' ', [.. told, $"{next.Id}"])}";
        return ($"Time to study: {StudyPlan.Title(next, habits)}", StudyPlan.FirstStep(next));

        List<StudyBlock> Blocks() => store.StudyBlocks("start >= $d AND start < $n", ("$d", $"{now.Date:s}"), ("$n", $"{now.Date.AddDays(1):s}"));
        StudyBlock? Due() => today.FirstOrDefault(b => b.State == "planned" && b.Start.AddMinutes(-1) <= now && now < b.Start.AddMinutes(10) && !told.Contains($"{b.Id}"));
    }

    // ---- "I can't start" ----

    async Task CantStartAsync(Reply r, bool quick, CancellationToken ct)
    {
        var p = await StudyNowAsync(ct);
        var b = p?.Today.FirstOrDefault(x => x.State == "on") ?? p?.Today.FirstOrDefault(x => x.State == "planned");
        var step = b is null ? "Put the one thing you should do in front of you. Only that." : StudyPlan.FirstStep(b);
        if (quick) { await r.SayAsync(step + " Then ten minutes, and you may stop."); return; }
        await r.SayAsync("That happens to everyone, and it goes away once you've begun. So only this:");
        await AskAsync(r, step, ["Done, what now?", "Even smaller"], async (text, r2, ct2) =>
        {
            if (text == "Even smaller")
            {
                await AskAsync(r2, "Sit down where you usually study, and put your phone face down. Nothing else.", ["Done, what now?"], TenMinutes, confirm: true);
                return true;
            }
            return await TenMinutes(text, r2, ct2);
        }, confirm: true);

        async Task<bool> TenMinutes(string text, Reply r2, CancellationToken ct2)
        {
            if (text != "Done, what now?" && !Yes().IsMatch(text) && !text.StartsWith("done", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("klar", StringComparison.OrdinalIgnoreCase)) return false;
            if (b is null) { await r2.SayAsync($"Good. Now ten minutes, until {clock().AddMinutes(ShortStart):HH:mm}. After that you may stop."); return true; }
            await BlockAsync(b.Id, "short", ct2);
            await r2.SayAsync($"Good, that was the hard part. Now ten minutes with {StudyPlan.Title(b, p!.Habits)}, until {clock().AddMinutes(ShortStart):HH:mm}. Then you may stop, and it still counts. The time is on your dashboard.");
            return true;
        }
    }

    // ---- "I've got 20 minutes" ----

    async Task GapAsync(int minutes, Reply r, bool quick, CancellationToken ct)
    {
        var now = clock();
        using var store = Open();
        var p = await StudyNowAsync(ct);
        var due = p is null ? [] : store.DueQuestions(now).Where(q => p.Exams.Any(e => e.Key == q.Exam)).ToList();
        var ready = store.OpenThoughts(now).FirstOrDefault(t => t.Ready && !t.Seen);
        var b = p?.Today.FirstOrDefault(x => x.State == "planned");
        // One thing, not a list to choose from.
        if (due.Count >= 3 && !quick)
        {
            var n = Math.Clamp(minutes / 2, 3, Math.Min(10, due.Count));
            await AskAsync(r, $"{n} questions on {due[0].Exam}, about {n * 2} minutes?", ["Ask me", "Something else"], async (text, r2, ct2) =>
            {
                if (text == "Ask me" || Yes().IsMatch(text)) { await RoundAsync([.. due.Where(q => q.Exam == due[0].Exam).Take(n)], r2); return true; }
                if (text == "Something else" || No().IsMatch(text)) { await Rest(r2); return true; }
                return false;
            }, confirm: true);
            return;
        }
        await Rest(r);

        async Task Rest(Reply to)
        {
            if (ready is not null) await to.SayAsync($"Read what I found about {ready.Title}. It's under Thoughts, and takes a few minutes.");
            else if (b is not null && minutes >= 10) await to.SayAsync($"Begin early: {Math.Min(minutes, b.Minutes)} minutes of {StudyPlan.Title(b, p!.Habits)}. Press Start on your dashboard. {StudyPlan.FirstStep(b)}");
            else if (store.OpenThoughts(now).FirstOrDefault() is { } t) await to.SayAsync($"You wanted to do this: {t.Title}. {(t.Look ? "Shall I look it up? Tap it under Thoughts." : "Now is a good time.")}");
            else await to.SayAsync("Nothing is waiting for you. Take the break.");
        }
    }

    // ---- Questions from my slides ----

    async Task QuizAsync(string? about, Reply r, bool quick, CancellationToken ct)
    {
        if (quick) { await r.SayAsync("Open your dashboard and say it there, then I ask you."); return; }
        var now = clock();
        using var store = Open();
        var exams = store.StudyExams().Where(e => e.End > now).ToList();
        var exam = about is null ? null : exams.FirstOrDefault(e => $"{e.Key} {e.Name}".Contains(about, StringComparison.OrdinalIgnoreCase));
        var due = store.DueQuestions(now, exam?.Key).Where(q => exams.Any(e => e.Key == q.Exam)).ToList();
        if (due.Count == 0)
        {
            var making = store.StudyFiles().Any(f => f.State == "waiting");
            var known = exams.Sum(e => store.QuestionCount(e.Key));
            await r.SayAsync(making ? "I'm still making questions from your slides. Try again in a few minutes."
                : known > 0 ? "You've been through all of them for now. The next ones come back tomorrow or later, when you've had time to forget a little."
                : exams.Count > 0 ? $"I have no questions yet. Give me your slides for {exams[0].Key} under Study on your dashboard, and I'll make them." : "I need to know your exams first. Say \"make a study plan\".");
            return;
        }
        await RoundAsync([.. (exam is null ? due.Where(q => q.Exam == due[0].Exam) : due).Take(5)], r);
    }

    Task RoundAsync(List<StudyQuestion> round, Reply r) => QuestionAsync(round, 0, 0, [], r);

    async Task QuestionAsync(List<StudyQuestion> round, int i, int knew, List<StudyQuestion> again, Reply r)
    {
        var q = round[i];
        r.Next();
        await AskAsync(r, $"**{i + 1} of {round.Count}.** {q.Question}", ["Show the answer"], async (_, r2, _) =>
        {
            await r2.SayAsync($"{q.Answer} ({q.File}{(q.Page > 0 ? $", page {q.Page}" : "")})");
            r2.Next();
            await AskAsync(r2, "Did you know it?", ["Yes", "Almost", "No", "Bad question"], async (how, r3, _) =>
            {
                var now = clock();
                using var store = Open();
                var level = StudyWords.Knew(how);
                var knows = level == 2;
                if (StudyWords.Bad().IsMatch(how)) store.RemoveQuestion(q.Id);
                else if (knows) store.SetQuestion(q.Id, q.Box + 1, now.Date.AddDays(q.Box switch { 0 => 1, 1 => 3, 2 => 7, _ => 14 }), now);
                else if (level is { } some) { store.SetQuestion(q.Id, some == 1 ? Math.Max(1, q.Box) : 0, now.Date.AddDays(1), now); again.Add(q); }
                else return false;
                if (knows) knew++;
                if (i + 1 < round.Count) { await QuestionAsync(round, i + 1, knew, again, r3); return true; }
                await r3.SayAsync(again.Count == 0 ? $"That was all {round.Count}. You knew {(knew == round.Count ? "every one" : $"{knew}")}." : $"You knew {knew} of {round.Count}. The others come back tomorrow.");
                return true;
            });
            return true;
        }, anything: true);
    }

    // ---- What the page shows ----

    public async Task<object> StudyStateAsync(CancellationToken ct = default)
    {
        var now = clock();
        using var store = Open();
        var p = await StudyNowAsync(ct);
        if (p is null)
        {
            var (_, soon) = await SoonAsync(ct);
            return new { setUp = false, exam = soon is null ? null : new { name = ExamKey(soon), days = DateOnly.FromDateTime(soon.Start).DayNumber - Today.DayNumber } };
        }
        var ahead = await SoonAheadAsync(p, ct);
        var files = store.StudyFiles();
        var due = store.DueQuestions(now).Where(q => p.Exams.Any(e => e.Key == q.Exam)).GroupBy(q => q.Exam).ToDictionary(g => g.Key, g => g.Count());
        var shortOne = store["study short"];
        return new
        {
            setUp = true,
            noCalendar = p.NoCalendar ? true : (bool?)null,
            exams = p.Exams.Select(e => new
            {
                e.Key, days = e.Day.DayNumber - Today.DayNumber, day = When.Day(e.Start, now), time = e.AllDay ? null : $"{e.Start:HH:mm}",
                done = Math.Round(p.Before.Where(b => b.Exam == e.Key).Sum(b => b.Credit) / 60, 1),
                questions = store.QuestionCount(e.Key), due = due.GetValueOrDefault(e.Key),
                files = files.Where(f => f.Exam == e.Key).Select(f => new { f.Id, f.Name, f.State, f.Done, f.Total, f.Problem, f.Questions }),
            }).ToList(),
            today = p.Today.Select(b => new
            {
                b.Id, title = StudyPlan.Title(b, p.Habits), exam = b.Exam, time = $"{b.Start:HH:mm}", end = $"{b.End:HH:mm}", b.Minutes, b.State,
                first = StudyPlan.FirstStep(b), late = b.State == "planned" && b.End < now,
                isShort = b.State == "on" && shortOne == $"{b.Id}" ? true : (bool?)null,
                left = b is { State: "on", Began: { } began } ? (int)((shortOne == $"{b.Id}" ? ShortStart : b.Minutes) * 60 - (now - began).TotalSeconds) : (int?)null,
            }),
            days = Runway(p, ahead),
            next = ahead.FirstOrDefault() is { } n ? new { title = StudyPlan.Title(n, p.Habits), at = $"{When.OnDay(n.Start, now)} at {n.Start:HH:mm}" } : null,
            open = p.Open is { Count: > 0 } open ? new { day = When.Day(open[0].Start, now), ids = open.Select(b => b.Id) } : null,
            due = due.Values.Sum(),
        };
    }

    /// <summary>One bar for each day, from when I began (two weeks back at most) to the last exam: what I did, and what's planned.</summary>
    List<object> Runway(StudyNow p, List<StudyBlock> ahead)
    {
        var last = p.Exams.Count == 0 ? Today : p.Exams.Max(e => e.Day);
        if (last.DayNumber - Today.DayNumber > 60) last = Today.AddDays(60);
        var first = p.Before.Select(b => b.Day).Append(Today).Min();
        if (first < Today.AddDays(-13)) first = Today.AddDays(-13);
        var did = p.Before.GroupBy(b => b.Day).ToDictionary(g => g.Key, g => (int)g.Sum(b => b.Credit));
        var plan = p.Today.Where(b => !b.Answered).Concat(ahead).GroupBy(b => b.Day).ToDictionary(g => g.Key, g => g.Sum(b => b.Minutes));
        return [.. Enumerable.Range(first.DayNumber, last.DayNumber - first.DayNumber + 1).Select(DateOnly.FromDayNumber).Select(d => new
        {
            did = did.GetValueOrDefault(d), plan = plan.GetValueOrDefault(d), today = d == Today ? true : (bool?)null,
            exam = p.Exams.FirstOrDefault(e => e.Day == d)?.Key,
        })];
    }

    (string Key, DateTime At, List<StudyBlock> Blocks)? _ahead;

    /// <summary>The page asks every half minute, and my calendar doesn't change that often.</summary>
    async Task<List<StudyBlock>> SoonAheadAsync(StudyNow p, CancellationToken ct)
    {
        var key = $"{Today} {p.Habits.GetHashCode()} {string.Join(",", p.Exams.Select(e => $"{e.Key}{e.Start:s}"))} {string.Join("", p.Before.Select(b => b.State[0]))}";
        if (_ahead is { } a && a.Key == key && clock() - a.At is { TotalMinutes: >= 0 and < 10 }) return a.Blocks;
        var blocks = await AheadAsync(p, ct);
        _ahead = (key, clock(), blocks);
        return blocks;
    }

    /// <summary>Every day until the exams, for when I want to see all of it.</summary>
    public async Task<object> StudyPlanAsync(CancellationToken ct = default)
    {
        var now = clock();
        if (await StudyNowAsync(ct) is not { } p) return Array.Empty<object>();
        return (await AheadAsync(p, ct)).GroupBy(b => b.Day).Select(d => new
        {
            day = When.Day(d.Key.ToDateTime(default), now),
            blocks = d.Select(b => new { time = $"{b.Start:HH:mm}", title = StudyPlan.Title(b, p.Habits), b.Exam, b.Minutes }),
        });
    }

    /// <summary>The next exam in my calendar, if it's within two months.</summary>
    async Task<(bool Down, EventItem? Exam)> SoonAsync(CancellationToken ct)
    {
        try { return (false, (await ExamsAheadAsync(KeyDates.Load(home.Dates), ct)).FirstOrDefault(e => e.Start < clock().AddDays(60))); }
        catch (CalendarException) { return (true, null); }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:re-?)?(?:exams?|examination|tent(?:a|amen)?|omtenta(?:men)?)\b|\b(?:in|i|on)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ExamWords();
}
