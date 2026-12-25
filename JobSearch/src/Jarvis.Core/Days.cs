using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core;

/// <summary>
/// Turns "tomorrow", "next friday" and "7 january" into dates. The AI only copies my words:
/// working out which date a weekday falls on is something it gets wrong now and then.
/// </summary>
public static partial class Days
{
    static readonly string[] Week = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
    static readonly string[] Months = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];

    // It should answer in English, but a Swedish word slips through sometimes.
    static readonly Dictionary<string, string> Swedish = new()
    {
        ["idag"] = "today", ["ikväll"] = "today", ["tonight"] = "today", ["imorgon"] = "tomorrow", ["imorn"] = "tomorrow", ["övermorgon"] = "overmorrow",
        ["måndag"] = "monday", ["tisdag"] = "tuesday", ["onsdag"] = "wednesday", ["torsdag"] = "thursday", ["fredag"] = "friday", ["lördag"] = "saturday", ["söndag"] = "sunday",
        ["januari"] = "january", ["februari"] = "february", ["mars"] = "march", ["maj"] = "may", ["juni"] = "june", ["juli"] = "july", ["augusti"] = "august", ["oktober"] = "october",
        ["nästa"] = "next", ["vecka"] = "week", ["veckan"] = "week", ["helg"] = "weekend", ["helgen"] = "weekend", ["månad"] = "month", ["om"] = "in", ["dagar"] = "days", ["veckor"] = "weeks", ["till"] = "to",
    };

    static readonly Dictionary<string, (int Month, int Day)> Holidays = new()
    {
        ["new years eve"] = (12, 31), ["nyårsafton"] = (12, 31), ["new years day"] = (1, 1), ["nyårsdagen"] = (1, 1), ["christmas eve"] = (12, 24), ["julafton"] = (12, 24),
        ["christmas day"] = (12, 25), ["juldagen"] = (12, 25), ["valentines day"] = (2, 14), ["alla hjärtans dag"] = (2, 14),
    };

    /// <summary>Until this hour of the night it's still last evening to me: "tomorrow" is the day I wake up to.</summary>
    public const int NightEnds = 4;

    /// <summary>The first and last day the words mean, or null if they don't name a day. Late: it's after midnight, and I haven't slept.</summary>
    public static (DateOnly From, DateOnly To)? Read(string? words, DateOnly today, bool late = false)
    {
        if (string.IsNullOrWhiteSpace(words)) return null;
        var w = words.Trim().ToLowerInvariant().Replace("i morgon", "imorgon").Replace("i övermorgon", "övermorgon").Replace("i dag", "idag").Replace("i kväll", "ikväll")
            .Replace("day after tomorrow", "overmorrow");
        w = Ordinal().Replace(w, "$1");
        w = string.Join(' ', w.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => Swedish.GetValueOrDefault(x, x)).Where(x => x is not ("on" or "the" or "of" or "this" or "coming" or "den" or "på")));

        if (w.StartsWith("before ")) return Read(w[7..], today, late) is { } then ? One(then.From > today ? then.From.AddDays(-1) : today) : null;
        if (Exact(w) is { } exact) return (exact, exact);
        if (Holidays.TryGetValue(w.Replace("'", ""), out var h) && Next(today, null, h.Month, h.Day) is { } holiday) return (holiday, holiday);
        if (w.Split(" to ") is [var a, var b] && Read(a, today, late) is { } first && Read(b, first.From) is { } last && last.From >= first.From) return (first.From, last.From);

        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        if (w.Contains("overmorrow")) return One(today.AddDays(late ? 1 : 2));
        if (w.Contains("tomorrow")) return One(today.AddDays(late ? 0 : 1));
        if (w.Contains("today") || w is "now" or "evening" or "afternoon" or "morning" or "night") return One(today);
        if (InSome().Match(w) is { Success: true } i)
        {
            var n = int.TryParse(i.Groups[1].Value, out var x) ? x : 1;
            return n > 500 ? null : One(i.Groups[2].Value switch { "week" => today.AddDays(7 * n), "month" => today.AddMonths(n), _ => today.AddDays(n) });
        }
        if (w is "week") return (today, monday.AddDays(6));
        if (WeekNumber().Match(w) is { Success: true } wn && int.Parse(wn.Groups[1].Value) is var number0 and >= 1 and <= 53)
        {
            // "Week 2" is the next week 2, counting this week.
            for (var d = monday; d < monday.AddDays(400); d = d.AddDays(7))
                if (ISOWeek.GetWeekOfYear(d.ToDateTime(default)) == number0) return (d < today ? today : d, d.AddDays(6));
            return null;
        }
        if (w is "next week") return (monday.AddDays(7), monday.AddDays(13));
        if (w is "weekend") return (today.DayOfWeek == DayOfWeek.Sunday ? today : monday.AddDays(5), monday.AddDays(6));
        if (w is "next weekend") return (monday.AddDays(12), monday.AddDays(13));
        if (w is "month") return (today, LastOf(today));
        if (w is "next month") { var m = new DateOnly(today.Year, today.Month, 1).AddMonths(1); return (m, LastOf(m)); }

        var day = Array.FindIndex(Week, w.Contains);
        if (day >= 0 && !Months.Any(w.Contains))
        {
            // "Next friday" is the friday of next week. A plain "friday" is the first one after today.
            if (w.Contains("next")) return One(monday.AddDays(7 + day));
            var ahead = (day - ((int)today.DayOfWeek + 6) % 7 + 7) % 7;
            return One(today.AddDays(ahead == 0 ? 7 : ahead));
        }

        var month = Array.FindIndex(Months, m => w.Split(' ').Any(x => x == m || (x.Length >= 3 && m.StartsWith(x))));
        var number = Number().Match(w);
        if (month >= 0)
        {
            int? year = Year().Match(w) is { Success: true } y ? int.Parse(y.Value) : null;
            if (!number.Success)
            {
                var start = new DateOnly(year ?? (month + 1 < today.Month ? today.Year + 1 : today.Year), month + 1, 1);
                return (start < today && LastOf(start) >= today ? today : start, LastOf(start));
            }
            return Next(today, year, month + 1, int.Parse(number.Value)) is { } d ? One(d) : null;
        }
        if (DayMonth().Match(w) is { Success: true } s) return Next(today, null, int.Parse(s.Groups[2].Value), int.Parse(s.Groups[1].Value)) is { } d ? One(d) : null;
        // "The 7th" on its own is the next 7th.
        if (OnlyNumber().IsMatch(w) && int.Parse(w) is var n1 and >= 1 and <= 31)
            for (var m = 0; m < 3; m++)
            {
                var at = new DateOnly(today.Year, today.Month, 1).AddMonths(m);
                if (n1 <= DateTime.DaysInMonth(at.Year, at.Month) && at.AddDays(n1 - 1) is var hit && hit >= today) return One(hit);
            }
        return null;

        static (DateOnly, DateOnly) One(DateOnly d) => (d, d);
        static DateOnly LastOf(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
    }

    static DateOnly? Exact(string w) =>
        DateOnly.TryParseExact(w, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>A date without a year is the next time it comes, today or later.</summary>
    static DateOnly? Next(DateOnly today, int? year, int month, int day)
    {
        if (month is < 1 or > 12 || day is < 1 or > 31) return null;
        for (var y = year ?? today.Year; y <= (year ?? today.Year + 4); y++) // 29 February needs a few tries
            if (day <= DateTime.DaysInMonth(y, month) && new DateOnly(y, month, day) is var d && (year is not null || d >= today)) return d;
        return null;
    }

    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th|:e|:a)\b")] private static partial Regex Ordinal();
    [GeneratedRegex(@"^in (\d+|a|one|en|ett) (day|week|month)s?$")] private static partial Regex InSome();
    [GeneratedRegex(@"\b\d{1,2}\b")] private static partial Regex Number();
    [GeneratedRegex(@"\b20\d\d\b")] private static partial Regex Year();
    [GeneratedRegex(@"^(\d{1,2})/(\d{1,2})$")] private static partial Regex DayMonth();
    [GeneratedRegex(@"^\d{1,2}$")] private static partial Regex OnlyNumber();
    [GeneratedRegex(@"^week (\d{1,2})$")] private static partial Regex WeekNumber();
}

/// <summary>Turns "17:00", "5 pm" and "evening" into a time.</summary>
public static partial class Times
{
    /// <summary>
    /// The time in the AI's words. What I said decides when it's unclear: "at 5" is in the
    /// afternoon unless I say morning, and "8 tonight" is in the evening.
    /// </summary>
    public static TimeOnly? Read(string? words, string said)
    {
        if (string.IsNullOrWhiteSpace(words)) return null;
        var w = words.Trim().ToLowerInvariant();
        switch (w)
        {
            case "morning": return new(9, 0);
            case "noon" or "midday" or "lunch" or "lunchtime": return new(12, 0);
            case "afternoon": return new(15, 0);
            case "evening" or "tonight": return new(19, 0);
            case "night": return new(21, 0);
        }
        if (Clock().Match(w) is not { Success: true } c) return null;
        var hour = int.Parse(c.Groups[1].Value);
        var minute = c.Groups[2].Success ? int.Parse(c.Groups[2].Value) : 0;
        if (hour > 23 || minute > 59) return null;
        if (c.Groups[3].Value is "pm" && hour < 12) hour += 12;
        else if (c.Groups[3].Value is "am") hour %= 12;
        else if (hour is >= 1 and <= 6 && !Early().IsMatch(said)) hour += 12;
        else if (hour is >= 7 and <= 11 && Evening(hour).IsMatch(said)) hour += 12;
        return new(hour, minute);
    }

    static Regex Evening(int hour) => new(
        $@"\b{hour}(?:[:.]\d\d)?\s*(?:pm\b|p\.m|tonight|in the evening|ikväll|i kväll|på kvällen)|(?:tonight|this evening|ikväll|i kväll)\s*(?:at|kl\.?|klockan)?\s*{hour}\b",
        RegexOptions.IgnoreCase);

    // "i morgon" is tomorrow, not morning.
    [GeneratedRegex(@"\b(am|a\.m|morning|early|bitti|morse|natten|0[1-6][:.]?\d*)\b|(?<!\bi )\bmorgon(en)?\b|at night|tidigt", RegexOptions.IgnoreCase)]
    private static partial Regex Early();
    [GeneratedRegex(@"^(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)?$")] private static partial Regex Clock();
}

/// <summary>How a day and a time are written back to me.</summary>
public static class When
{
    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"Today", "Tomorrow" or "Thursday 7 January", with the year only when it's far away. After midnight the next date has its name: nobody knows which day "tomorrow" is then.</summary>
    public static string Day(DateTime d, DateTime now) => (d.Date - now.Date).Days switch
    {
        0 => "Today",
        1 when now.Hour >= Days.NightEnds => "Tomorrow",
        -1 => "Yesterday",
        var n => d.ToString(Math.Abs(n) > 300 ? "dddd d MMMM yyyy" : "dddd d MMMM", En),
    };

    /// <summary>The same in the middle of a sentence: "today", "on Thursday 7 January".</summary>
    public static string OnDay(DateTime d, DateTime now) =>
        Day(d, now) is "Today" or "Tomorrow" or "Yesterday" ? Day(d, now).ToLowerInvariant() : "on " + Day(d, now);

    /// <summary>Some calendars write a whole day as 00:00 to 23:59.</summary>
    public static bool AllDay(DateTime start, DateTime end) =>
        start.TimeOfDay == default && end > start && (end.TimeOfDay == default || end.TimeOfDay >= new TimeSpan(23, 59, 0));

    public static string Span(DateTime start, DateTime end, bool allDay, DateTime now)
    {
        if (!allDay && AllDay(start, end)) (allDay, end) = (true, end.AddMinutes(1).Date);
        if (!allDay) return $"{Day(start, now)}, {start:HH:mm}" + (end > start && end.Date == start.Date ? $" to {end:HH:mm}" : "");
        var last = end > start ? end.AddDays(-1).Date : start.Date;
        return last > start.Date ? $"{Day(start, now)} to {Day(last, now)}" : Day(start, now);
    }
}
