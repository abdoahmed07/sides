using System.Net.Http.Json;
using System.Text.Json;
using Agenda.Core;

namespace Jarvis.Core;

/// <summary>What Jarvis can do with my calendar. The tests use a pretend one.</summary>
public interface ICalendar
{
    Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<EventItem> AddAsync(EventDraft draft, CancellationToken ct = default);
    Task ChangeAsync(EventItem e, EventDraft draft, CancellationToken ct = default);
    /// <summary>Takes an event out. The number is for putting it back.</summary>
    Task<long> RemoveAsync(EventItem e, CancellationToken ct = default);
    Task PutBackAsync(long id, CancellationToken ct = default);
    /// <summary>Takes away something Jarvis added itself.</summary>
    Task DeleteAsync(EventItem e, CancellationToken ct = default);
}

/// <summary>My calendar, through the calendar app. That one has the password and talks to iCloud, Jarvis never does.</summary>
public sealed class AgendaCalendar(HttpClient http, string baseUrl) : ICalendar
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<List<EventItem>> EventsAsync(DateTime from, DateTime to, CancellationToken ct = default) =>
        await Send<List<EventItem>>(HttpMethod.Get, $"/api/events?from={from:s}&to={to:s}", null, ct) ?? [];

    public async Task<EventItem> AddAsync(EventDraft d, CancellationToken ct = default)
    {
        var state = await Send<State>(HttpMethod.Get, "/api/state", null, ct);
        if (state?.CalendarId is not { Length: > 0 } calendarId) throw new CalendarException(state?.Problem ?? "Your calendar app isn't set up yet.");
        return await Send<EventItem>(HttpMethod.Post, "/api/events", new
        {
            calendarId, d.Title, d.Start, d.End, d.AllDay, d.Location, d.Notes, d.RingMinutes, d.Repeat, source = "jarvis",
        }, ct) ?? throw new CalendarException("The calendar app answered nothing.");
    }

    public Task ChangeAsync(EventItem e, EventDraft d, CancellationToken ct = default) =>
        Send<object>(HttpMethod.Post, "/api/events/update", new { e.Uid, e.CalendarId, e.Href, e.ETag, d.Title, d.Start, d.End, d.AllDay, d.Location, d.Notes }, ct);

    public async Task<long> RemoveAsync(EventItem e, CancellationToken ct = default) =>
        (await Send<Taken>(HttpMethod.Post, "/api/events/remove", e, ct))?.Id ?? throw new CalendarException("The calendar app answered nothing.");

    public Task PutBackAsync(long id, CancellationToken ct = default) => Send<object>(HttpMethod.Post, $"/api/done/{id}/undo", new { }, ct);

    public Task DeleteAsync(EventItem e, CancellationToken ct = default) => Send<object>(HttpMethod.Post, "/api/events/delete", e, ct);

    async Task<T?> Send<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + path);
        if (method != HttpMethod.Get) req.Headers.Add("X-Agenda", "1");
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        try
        {
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new CalendarException(ProblemIn(text) ?? $"Your calendar app answered {(int)res.StatusCode}.");
            return text.Length == 0 ? default : JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (HttpRequestException e) { throw new CalendarException("Your calendar app isn't running on the Mac.", e); }
        catch (JsonException e) { throw new CalendarException("Your calendar app answered something I couldn't read.", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new CalendarException("iCloud took too long to answer.", e); }
    }

    static string? ProblemIn(string text)
    {
        try { using var d = JsonDocument.Parse(text); return d.RootElement.TryGetProperty("problem", out var p) ? p.GetString() : null; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    sealed record State(string? CalendarId, string? Problem);
    sealed record Taken(long Id);
}
