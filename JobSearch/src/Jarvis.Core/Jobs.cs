using System.Net.Http.Json;
using System.Text.Json;

namespace Jarvis.Core;

/// <summary>The Jobs app didn't do it, in plain words.</summary>
public sealed class JobsException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record AppliedJob(string Headline, string? Employer, DateTime At);
public sealed record EmailsNow(int Queued, DateTime? Next, int SentToday);

/// <summary>How the daily run is doing.</summary>
/// <param name="Started">I've pressed Start in the Jobs app at least once, so I've seen what it sends.</param>
/// <param name="Held">Jobs whose form asks something I haven't answered yet.</param>
/// <param name="Applied">What I've applied for in the last two weeks, newest first.</param>
public sealed record JobsNow(bool On, bool Started, string Time, string? Stopped, bool DoneToday, int Ready, int Held, List<AppliedJob> Applied, EmailsNow Emails);

/// <summary>What Jarvis can do with my Jobs app. The tests use a pretend one.</summary>
public interface IJobs
{
    Task<JobsNow> NowAsync(CancellationToken ct = default);
    Task StartAsync(TimeOnly? time, CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task TimeAsync(TimeOnly time, CancellationToken ct = default);
}

/// <summary>My Jobs app. That one fills in the forms and sends the emails, Jarvis only turns it on and off and reads what it did.</summary>
public sealed class JobsApp(HttpClient http, string baseUrl) : IJobs
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JobsNow> NowAsync(CancellationToken ct = default) =>
        JsonSerializer.Deserialize<JobsNow>(await Send(HttpMethod.Get, "short", null, ct), Json) ?? throw new JobsException("Your Jobs app answered nothing.");

    public Task StartAsync(TimeOnly? time, CancellationToken ct = default) => Send(HttpMethod.Post, "start", new { time = time?.ToString("HH:mm") }, ct);
    public Task StopAsync(CancellationToken ct = default) => Send(HttpMethod.Post, "stop", new { }, ct);
    public Task TimeAsync(TimeOnly time, CancellationToken ct = default) => Send(HttpMethod.Post, "time", new { time = time.ToString("HH:mm") }, ct);

    async Task<string> Send(HttpMethod method, string what, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, $"{baseUrl.TrimEnd('/')}/api/autopilot/{what}");
        if (method != HttpMethod.Get) req.Headers.Add("X-Jobs", "1");
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        try
        {
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) throw new JobsException($"Your Jobs app answered {(int)res.StatusCode}.");
            return await res.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException e) { throw new JobsException("Your Jobs app isn't running on the Mac.", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new JobsException("Your Jobs app took too long to answer.", e); }
    }
}
