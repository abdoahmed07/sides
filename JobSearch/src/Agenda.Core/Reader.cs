using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Letters;

namespace Agenda.Core;

/// <summary>Finds events in text, screenshots and photos. Behind an interface so the tests don't need the AI.</summary>
public interface IEventReader
{
    Task<List<EventDraft>> ReadAsync(string? text, IReadOnlyList<byte[]> images, DateTime now, CancellationToken ct = default);
}

public static class EventReaderExtensions
{
    /// <summary>
    /// Reads each picture on its own, with the text, and puts the events together. The local model
    /// reads one picture well but mixes them up or misses some when it gets several at once.
    /// The same event found in two pictures is kept once.
    /// </summary>
    public static async Task<List<EventDraft>> ReadEachAsync(this IEventReader reader, string? text, IReadOnlyList<byte[]> images, DateTime now, CancellationToken ct = default)
    {
        if (images.Count <= 1) return await reader.ReadAsync(text, images, now, ct);
        var all = new List<EventDraft>();
        foreach (var image in images)
            foreach (var d in await reader.ReadAsync(text, [image], now, ct))
                if (!all.Any(x => x.Start == d.Start && string.Equals(x.Title.Trim(), d.Title.Trim(), StringComparison.OrdinalIgnoreCase)))
                    all.Add(d);
        return all;
    }
}

/// <summary>Reads with the local AI (Ollama). The pictures never leave this Mac.</summary>
public sealed class OllamaEventReader(HttpClient http, string baseUrl, string model) : IEventReader
{
    public async Task<List<EventDraft>> ReadAsync(string? text, IReadOnlyList<byte[]> images, DateTime now, CancellationToken ct = default)
    {
        var answer = await Ollama.GenerateAsync(http, baseUrl, model, Prompt(text, images.Count, now),
            json: true, temperature: 0.1, ct: ct, images: images);
        return Read(answer, now);
    }

    public static string Prompt(string? text, int imageCount, DateTime now)
    {
        var what = imageCount switch
        {
            0 => "the text below",
            1 => "the picture" + (string.IsNullOrWhiteSpace(text) ? "" : " and the text below"),
            _ => "the pictures" + (string.IsNullOrWhiteSpace(text) ? "" : " and the text below"),
        };
        var today = now.ToString("dddd d MMMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        // Models are bad at counting days, so it gets the next two weeks spelled out.
        var en = CultureInfo.GetCultureInfo("en-GB");
        var days = string.Join("\n", Enumerable.Range(1, 14).Select(i => now.Date.AddDays(i))
            .Select(d => $"- {d.ToString("dddd d MMMM yyyy", en)} = {d:yyyy-MM-dd}"));
        return $$"""
            Find the calendar events in {{what}}: appointments, meetings, interviews, exams, deadlines, flights,
            trips, bookings, parties, anything with a date I should put in my calendar.
            It may be a screenshot of a chat, an email, a booking, a ticket, a web page, or a photo of a paper or a poster.
            It may be in Swedish or English.

            Today is {{today}} = {{now:yyyy-MM-dd}}. The days after it:
            {{days}}
            Use these for words like "tomorrow", "imorgon", "on Friday", "på fredag", "next week".
            A weekday on its own ("on Saturday", "på lördag") means the first one in this list.
            A date without a year is the next time that date comes, today or later.

            For each event:
            - title: short, like "Dentist" or "Interview at Ericsson". Keep the language it's written in.
            - date: YYYY-MM-DD
            - start and end: HH:mm in 24-hour time, or null if not given. Don't guess times.
            - allDay: true if there is no time, like a deadline or a birthday.
            - location: the place or address if it says one, otherwise null.
            - notes: one short line with useful details, like a booking number, what to bring or who it's with. Or null.
            Leave out things that already happened before today, and things with no date at all.

            ID cards, passports, driving licences, residence permits, bank cards, insurance cards, memberships and
            subscriptions have an expiry date ("Giltig t.o.m.", "Giltigt till", "Utgångsdatum", "Date of expiry",
            "Valid until", "Expires"). For one of those, make one event on the expiry date only, with allDay true,
            "expires": true, and a title that says what runs out, like "Passport expires" or "Körkortet går ut".
            Leave out the birth date and the date it was issued.
            Never copy ID numbers, personal identity numbers (personnummer), card numbers, names or birth dates
            into any field.

            Answer only with JSON: {"events": [{"title": "...", "date": "...", "start": "...", "end": "...", "allDay": false, "expires": false, "location": null, "notes": null}]}
            If there are no events, answer {"events": []}.
            {{(string.IsNullOrWhiteSpace(text) ? "" : "\nThe text:\n" + (text.Length > 6000 ? text[..6000] : text))}}
            """;
    }

    /// <summary>The events in the AI's JSON. Ones with a broken date are left out.</summary>
    public static List<EventDraft> Read(string json, DateTime now)
    {
        var list = new List<EventDraft>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in events.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var title = Str(e, "title");
                if (title is null || !DateOnly.TryParseExact(Str(e, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    continue;
                if (e.TryGetProperty("expires", out var x) && x.ValueKind == JsonValueKind.True)
                {
                    // Only what runs out and when. Nothing else from an ID card is kept, in case the AI copied a number.
                    var what = Regex.Replace(title, @"[\d][\d\s\-/.]{3,}", "").Trim(' ', '-', ':', ',');
                    var day = date.ToDateTime(TimeOnly.MinValue);
                    list.Add(new EventDraft(what.Length > 0 ? what : "Something expires", day, day, true, Expires: true));
                    continue;
                }
                var start = Time(Str(e, "start"));
                var end = Time(Str(e, "end"));
                var allDay = start is null || (e.TryGetProperty("allDay", out var a) && a.ValueKind == JsonValueKind.True && start is null);
                DateTime s, f;
                if (allDay)
                {
                    s = date.ToDateTime(TimeOnly.MinValue);
                    f = s;
                }
                else
                {
                    s = date.ToDateTime(start!.Value);
                    f = end is { } t && t > start ? date.ToDateTime(t) : s.AddHours(1);
                }
                list.Add(new EventDraft(title, s, f, allDay, Str(e, "location"), Str(e, "notes")));
            }
        }
        catch (JsonException) { }
        return list;
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
            ? p.GetString()!.Trim() : null;

    static TimeOnly? Time(string? s) =>
        s is not null && TimeOnly.TryParseExact(s.Replace('.', ':'), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : null;
}

/// <summary>Gets a picture ready for the AI: iPhone HEIC photos become JPEG, and big ones get smaller.</summary>
public static class Pictures
{
    public static readonly string[] Types = ["image/jpeg", "image/png", "image/heic", "image/heif", "image/gif", "image/webp"];

    public static async Task<byte[]> PrepareAsync(byte[] data, CancellationToken ct = default)
    {
        // sips is the Mac's own image tool. Elsewhere the picture goes as it is.
        if (!OperatingSystem.IsMacOS()) return data;
        var dir = Path.Combine(Path.GetTempPath(), "agenda-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "in");
            var output = Path.Combine(dir, "out.jpg");
            await File.WriteAllBytesAsync(input, data, ct);
            var psi = new ProcessStartInfo("/usr/bin/sips", ["-s", "format", "jpeg", "-Z", "1800", input, "--out", output])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return data;
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0 && File.Exists(output) ? await File.ReadAllBytesAsync(output, ct) : data;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
