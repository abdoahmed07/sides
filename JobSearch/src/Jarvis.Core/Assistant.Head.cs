using System.Text.RegularExpressions;
using Agenda.Core;

namespace Jarvis.Core;

/// <summary>
/// "Empty my head": I say everything I'm thinking about, and each thing ends up where it belongs. What has a
/// day goes in my calendar, the rest waits under Thoughts. It doesn't ask me anything about them: I'm tired,
/// and what nobody can read is kept in my own words.
/// </summary>
public sealed partial class Assistant
{
    const string ThatsAll = "That's all";
    const int MostThings = 40;

    /// <summary>What came out of my head this time: how many things, and those to do that have no day.</summary>
    sealed class Emptied
    {
        public int Count;
        public List<string> ToDo { get; } = [];
    }

    /// <summary>The day after tonight. When I'm still up after midnight, that's today already.</summary>
    DateOnly NextDay => Late ? Today : Today.AddDays(1);

    async Task EmptyAsync(string said, Reply r, bool quick, CancellationToken ct)
    {
        if (said.Length > 0) await SortAsync(said, new(), r, quick, ct);
        else if (quick) await r.SayAsync("Say it in one go: Empty my head, and then everything you're thinking about.");
        else await MoreAsync("Go ahead. Say everything that's on your mind, in any order. I'll sort it.", new(), r);
    }

    /// <summary>Waits for the next part, until I say that was it.</summary>
    async Task MoreAsync(string question, Emptied head, Reply r)
    {
        var remind = head.ToDo.Count == 0 ? null : $"Remind me {When.OnDay(NextDay.ToDateTime(default), clock())} at 09:00";
        List<string> choices = head.Count == 0 ? [] : remind is null ? [ThatsAll] : [ThatsAll, remind];
        await AskAsync(r, question, choices, async (text, r2, ct2) =>
        {
            var them = remind is not null && (text == remind || RemindThem().IsMatch(text));
            var reminder = them ? await RemindThemAsync(head.ToDo, r2, ct2) : null;
            if (them || text == ThatsAll || Head.IsOver(text)) await GoodNightAsync(head, reminder, r2, ct2);
            else await SortAsync(text, head, r2, false, ct2);
            return true;
        }, anything: true);
        _pending = _pending! with { Head = true };
        await r.PatientAsync();
    }

    /// <summary>Puts each thing where it belongs and shows it. More: I'm emptying my head, so there may be more to come.</summary>
    async Task SortAsync(string said, Emptied head, Reply r, bool quick, CancellationToken ct, bool more = true)
    {
        var things = Head.Split(said);
        if (things.Count == 0) // "yes", or only "hmm"
        {
            if (Head.IsOver(said)) await GoodNightAsync(head, null, r, ct);
            else if (quick) await r.SayAsync("I didn't catch anything to sort.");
            else await MoreAsync("Go ahead, I'm listening.", head, r);
            return;
        }
        // Nobody says this many things. A long pasted list shouldn't become a hundred thoughts.
        if (things.Count > MostThings) things = [.. things.Take(MostThings - 1), (string.Join(", ", things.Skip(MostThings - 1).Select(t => t.Text.TrimEnd('.'))), -1)];

        await r.DoingAsync("Sorting it");
        var (rows, also) = (new List<Card>(), new List<string>());
        CalendarException? down = null;
        Step? before = null;
        var sentence = 0;
        foreach (var (text, number) in things)
        {
            var (step, todo) = Head.Read(text);
            if (number != sentence) (before, sentence) = (null, number);
            step = Quick.Following(step, before);
            if (step is { Do: "event" or "remind" })
            {
                if (step.Date is not null) before = step;
                try
                {
                    if (down is null && await InCalendarAsync(step, r, ct) is { } added) { rows.Add(added); continue; }
                }
                catch (CalendarException e) { down = e; }
                (step, todo) = (new("thought") { Title = Quick.Short(Quick.Sentence(text)), Text = text }, step.Do == "remind");
            }
            if (step.Do == "chat") { also.Add(step.Text!); continue; }
            if (step.Do == "learnt") { rows.Add((await QuietlyAsync(q => LearntAsync(step, text, q))).Card!); continue; }
            rows.Add(Think(step, todo));
            if (todo) head.ToDo.Add(rows[^1].Title!);
        }
        head.Count += rows.Count;

        if (rows.Count == 1) await r.SayAsync(quick ? $"Got it: {rows[0].Title}. {rows[0].Sub}." : "Got it.");
        else if (rows.Count > 1) await r.SayAsync($"That's {rows.Count} things.{(quick ? $" {Counted(rows)}." : " Here's where they went.")}");
        if (rows.Count > 0 && !quick) await r.ShowAsync(Card.Sorted(rows));
        foreach (var text in also.Distinct()) { r.Next(); await r.SayAsync(text); }
        if (down is not null) await r.ProblemAsync($"{down.Message} What belongs there is under Thoughts for now.");
        if (quick || !more) return;
        r.Next();
        await MoreAsync("Anything more?", head, r);
    }

    /// <summary>Adds it to my calendar like when I say it alone. Null when it would have to ask me something first.</summary>
    async Task<Card?> InCalendarAsync(Step s, Reply r, CancellationToken ct)
    {
        await r.DoingAsync($"Putting {s.Title ?? "it"} in your calendar");
        // "Gym at 6" without a day is the next time it's six.
        if (s is { Do: "event", Date: null, In: null, Repeat: null } && TodayIfAhead(s) is var today) s = today.Date is null ? s with { Date = $"{Today.AddDays(1):yyyy-MM-dd}" } : today;
        var (card, said) = await QuietlyAsync(q => s.Do == "event" ? EventAsync(s, q, ct) : RemindAsync(s, q, ct));
        if (_pending is not null) { _pending = null; return null; }
        if (card is null) return s.Before is null ? new(s.Do == "event" ? "event" : "reminder") { Title = s.Title, Sub = said.Said.TrimEnd('.') } : null;
        // Short, because there are many of them: no "your phone rings", and no end that I didn't say. What it clashes with matters.
        var sub = Ringing().Replace(card.Sub ?? "", "");
        return card with { Sub = (s.End is null ? HourLong().Replace(sub, "$1") : sub) + (said.Warned is { } warned ? $". {warned.TrimEnd('.')}" : "") };
    }

    /// <summary>Does one thing without sending the answer, and gives the card from it.</summary>
    static async Task<(Card? Card, Reply Said)> QuietlyAsync(Func<Reply, Task> act)
    {
        Card? card = null;
        var r = new Reply(line => { if (line.Card is { Title: not null } c) card = c; return Task.CompletedTask; });
        await act(r);
        return (card, r);
    }

    Card Think(Step s, bool todo)
    {
        var now = clock();
        using var store = Open();
        if (store.SameThought(s.Title!) is { } same)
        {
            store.SetLater(same.Id, now, same.Later);
            if (s.LookUp && same.Found is null) store.SetLook(same.Id, true);
            return new("thought") { Title = same.Title, Sub = "You had this one already" };
        }
        // What I want looked up waits for the next round, so ten things don't start at once.
        var t = store.AddThought(s.Title!, s.Text!, s.LookUp, now);
        var undo = store.Log($"Saved {t.Title}", "A thought", "thought", new ThoughtId(t.Id), now, quiet: true);
        return new("thought") { Title = t.Title, Sub = s.LookUp && !worker.SignedOut ? "I'll look it up" : todo ? "To do" : "A thought", Undo = undo };
    }

    static string Counted(List<Card> rows)
    {
        var parts = new[] { ("event", "in your calendar"), ("reminder", "reminder"), ("note", "note"), ("thought", "thought") }
            .Select(k => (k.Item1, k.Item2, N: rows.Count(c => c.Kind == k.Item1))).Where(k => k.N > 0)
            .Select(k => k.Item1 == "event" ? $"{k.N} {k.Item2}" : Count(k.N, k.Item2)).ToList();
        return parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";
    }

    /// <summary>One reminder in the morning with everything I have to do, not one for each.</summary>
    async Task<EventItem?> RemindThemAsync(List<string> todo, Reply r, CancellationToken ct)
    {
        var now = clock();
        var start = NextDay.ToDateTime(new(9, 0));
        // As many as the phone shows. The whole list is in the note.
        var title = todo[0];
        var shown = 1;
        while (shown < todo.Count && title.Length + todo[shown].Length < 60) title += $", {char.ToLower(todo[shown][0])}{todo[shown++][1..]}";
        if (shown < todo.Count) title += $" and {todo.Count - shown} more";
        EventItem? made = null;
        try
        {
            made = (await calendar.EventsAsync(start, start.AddMinutes(15), ct)).FirstOrDefault(e => e.Start == start && e.Title == title);
            if (made is not null) { await r.SayAsync($"You have that one already, {When.OnDay(start, now)} at {start:HH:mm}."); r.Next(); return made; }
            made = await calendar.AddAsync(new EventDraft(title, start, start.AddMinutes(15), false, null, todo.Count == 1 ? null : string.Join("\n", todo.Select(t => $"- {t}")), false, 0, null), ct);
            _it = (made, now);
            using var store = Open();
            var when = $"{When.Day(start, now)}, {start:HH:mm}";
            var undo = store.Log($"Reminder: {title}", when, "event", made, now);
            await r.SayAsync($"I'll remind you {When.OnDay(start, now)} at {start:HH:mm}.");
            await r.ShowAsync(new("reminder") { Title = title, Sub = $"{when}. Your phone rings", Undo = undo });
        }
        catch (CalendarException e) { await r.ProblemAsync($"{e.Message} They're all under Thoughts."); }
        r.Next();
        return made;
    }

    /// <summary>What tomorrow looks like, without the reminder I just got.</summary>
    async Task GoodNightAsync(Emptied head, EventItem? reminder, Reply r, CancellationToken ct)
    {
        var night = clock().Hour is >= 21 or < Days.NightEnds;
        var next = "";
        if (head.Count > 0 || night)
            try { next = " " + await DaySoFarAsync(NextDay, ct, reminder); }
            catch (CalendarException) { } // it has nothing to do with what I said
        await r.SayAsync($"{(head.Count > 0 ? "Good, it's all saved." : "OK.")}{next}{(night ? " Sleep well." : "")}");
    }

    /// <summary>"3 things tomorrow, first Dentist at 14:00. And 2 study blocks, the first at 10:00."</summary>
    async Task<string> DaySoFarAsync(DateOnly day, CancellationToken ct, EventItem? except = null)
    {
        var now = clock();
        var on = When.OnDay(day.ToDateTime(default), now);
        var events = (await calendar.EventsAsync(day.ToDateTime(default), day.AddDays(1).ToDateTime(default), ct)).Where(e => e.End > now && e.Href != except?.Href).ToList();
        var first = events.Where(e => !LastsAllDay(e)).MinBy(e => e.Start);
        var text = events.Count == 0 ? $"Nothing {(except is null ? "" : "else ")}in your calendar {on}."
            : $"{Count(events.Count, "thing")} {on}{(events.Count == 1 ? ":" : ", first")} {(first ?? events[0]).Title}{(first is null ? ", all day" : $" at {first.Start:HH:mm}")}.";
        if (await StudyNowAsync(ct) is not { } plan) return text;
        var study = (day == Today ? plan.Today : await AheadAsync(plan, ct, 1)).Where(b => b.Day == day && !b.Answered).ToList();
        return study.Count == 0 ? text : $"{text} {(events.Count == 0 ? "But there's" : "And")} {Count(study.Count, "study block")}, {(study.Count == 1 ? "at" : "the first at")} {study[0].Start:HH:mm}.";
    }

    /// <summary>
    /// What to say on the Mac in the morning, once: how the day looks, and what got ready while I slept.
    /// Null when there's nothing worth a message.
    /// </summary>
    public async Task<(string Title, string Text)?> MorningAsync(CancellationToken ct = default)
    {
        var now = clock();
        if (now.Hour is < 7 or >= 11 || !settings().MorningMessage) return null;
        using var store = Open();
        if (store.Paused || store["morning"] == $"{now:yyyy-MM-dd}") return null;
        string day;
        try { day = await DaySoFarAsync(Today, ct); }
        catch (CalendarException) { return null; } // it's asked again in ten minutes
        store["morning"] = $"{now:yyyy-MM-dd}";
        var ready = store.OpenThoughts(now).Where(t => t.Ready && !t.Seen).ToList();
        if (ready.Count > 0) day += ready.Count == 1 ? $" {ready[0].Title} is ready to look at." : $" {ready.Count} things you wanted looked up are ready.";
        return day.StartsWith("Nothing") && !day.Contains("But") && ready.Count == 0 ? null : ("Good morning", day);
    }

    [GeneratedRegex(@"^(?:yes,? |ja,? |please )?(?:remind me|påminn mig)(?: (?:of|about|om) (?:them|it|that|those|dem|det))?(?: (?:tomorrow|today|imorgon|i morgon|idag))?(?: (?:morning|bitti))?(?: (?:at|kl\.?) (?:9|09|9:00|09:00|nine|nio))?[.!]?$", RegexOptions.IgnoreCase)] private static partial Regex RemindThem();
    [GeneratedRegex(@"\. Your phone rings.*$")] private static partial Regex Ringing();
    [GeneratedRegex(@"(\d\d:\d\d) to \d\d:\d\d$")] private static partial Regex HourLong();
}
