using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agenda.Core;
using Jarvis.Core;
using JobSearch.Core;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;

// Jarvis: http://localhost:5330. It has no page of its own, the dashboard is where I talk to it.
// It only listens on this Mac, and my phone reaches it through the dashboard.

var home = JarvisHome.Here;
home.Prepare(AppContext.BaseDirectory);

var builder = WebApplication.CreateBuilder(args);
JarvisSettings Settings() => JarvisSettings.Load(home.Settings);
builder.Services.AddSingleton<ICalendar>(_ => new AgendaCalendar(new HttpClient { Timeout = TimeSpan.FromSeconds(40) }, Settings().AgendaUrl));
builder.Services.AddSingleton<IJobs>(_ => new JobsApp(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, Settings().JobsUrl));
builder.Services.AddSingleton<IUnderstand>(_ => new OllamaUnderstand(new HttpClient { Timeout = TimeSpan.FromMinutes(3) }, Settings().OllamaUrl, Settings().Model));
builder.Services.AddSingleton<IClaude>(_ => new ClaudeCommand(Settings().Claude));
builder.Services.AddSingleton(_ => new Ear(new HttpClient { Timeout = TimeSpan.FromMinutes(1) }, Settings().WhisperUrl));
builder.Services.AddSingleton<IQuestionMaker>(_ => new OllamaQuestions(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, Settings().OllamaUrl, Settings().Model));
builder.Services.AddSingleton(s => new Slides(home, s.GetRequiredService<IQuestionMaker>(), () => DateTime.Now));
builder.Services.AddSingleton(s => new Worker(home, Settings, s.GetRequiredService<IClaude>(), () => DateTime.Now));
builder.Services.AddSingleton(s => new Assistant(home, Settings, s.GetRequiredService<ICalendar>(), s.GetRequiredService<IJobs>(), s.GetRequiredService<IUnderstand>(), s.GetRequiredService<Worker>(), () => DateTime.Now));
var app = builder.Build();
var jarvis = app.Services.GetRequiredService<Assistant>();
var slides = app.Services.GetRequiredService<Slides>();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
};

// Changes need this header, which a page from another site can't add without asking first.
app.Use(async (ctx, next) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method) && ctx.Request.Headers["X-Jarvis"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

// Problems come back as { problem } with a plain message.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (Exception e) when (!ctx.Response.HasStarted && e is InvalidDataException or InvalidOperationException or CalendarException or EarException)
    {
        ctx.Response.StatusCode = e is CalendarException or EarException ? 503 : 400;
        await ctx.Response.WriteAsJsonAsync(new { problem = e.Message });
    }
});

// The websites it built. They run in a sandbox: such a page can't reach Jarvis or the dashboard, even though it comes from the same address.
var sites = new PhysicalFileProvider(home.Sites);
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = sites, RequestPath = "/sites" });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = sites,
    RequestPath = "/sites",
    OnPrepareResponse = ctx =>
    {
        var h = ctx.Context.Response.Headers;
        h.ContentSecurityPolicy = "sandbox allow-scripts allow-forms allow-modals allow-popups";
        h.XContentTypeOptions = "nosniff";
        h.CacheControl = "no-cache";
        if (h.ContentType.ToString() is "text/html" or "text/css" or "text/javascript") h.ContentType += "; charset=utf-8"; // for å, ä and ö
    },
});

app.MapGet("/", () => "Jarvis is running. Talk to it in the dashboard: http://localhost:5300");

app.MapGet("/api/state", () => Results.Json(jarvis.State(), json));

// What I said into the microphone, as text.
app.MapPost("/api/hear", async (HttpRequest req, Ear ear, CancellationToken ct) =>
{
    using var sound = new MemoryStream();
    await req.Body.CopyToAsync(sound, ct);
    return new { text = await jarvis.HeardAsync(await ear.HearAsync(sound.ToArray(), ct), ct) };
});

// One message. The answer is one line of JSON at a time, as soon as there's something to show.
// With ?plain=1 it's plain text all at once, for a button on the phone.
app.MapPost("/api/say", async (Say say, HttpContext ctx, CancellationToken ct) =>
{
    var text = say.Text ?? "";
    if (ctx.Request.Query["plain"] == "1")
    {
        text = await jarvis.HeardAsync(text, ct); // the button on the phone listens too
        var all = new StringBuilder();
        await jarvis.SayAsync(text, line =>
        {
            all.Append(line.Text);
            if (line.Problem is not null) all.Append(line.Problem);
            if (line.Card is { Title: { } title } c) all.Append($"\n{title}{(c.Sub is null ? "" : $". {c.Sub}")}");
            return Task.CompletedTask;
        }, quick: true, ct);
        await ctx.Response.WriteAsync(all.ToString().Trim(), ct);
        return;
    }

    ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-store";
    using var one = new SemaphoreSlim(1, 1);
    async Task Send(string line)
    {
        await one.WaitAsync(ct);
        try
        {
            await ctx.Response.WriteAsync(line + "\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
        }
        finally { one.Release(); }
    }

    // An empty line now and then, or the dashboard thinks nobody is there.
    using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var alive = Task.Run(async () =>
    {
        try { while (true) { await Task.Delay(TimeSpan.FromSeconds(15), end.Token); await Send(""); } }
        catch (Exception e) when (e is OperationCanceledException or IOException) { }
    });
    try { await jarvis.SayAsync(text, line => Send(JsonSerializer.Serialize(line, json)), ct: ct); }
    catch (Exception e) when (ct.IsCancellationRequested && e is OperationCanceledException or IOException) { } // I closed the page
    catch (Exception e)
    {
        app.Logger.LogError(e, "A message failed");
        await Send(JsonSerializer.Serialize(new Line { Problem = e is InvalidDataException ? e.Message : "Something went wrong here. Try saying it again." }, json));
    }
    finally
    {
        await end.CancelAsync();
        await alive;
    }
});

app.MapPost("/api/stop", () => new { stopped = jarvis.Stop() });

app.MapPost("/api/undo/{id:long}", async (long id, CancellationToken ct) => { await jarvis.UndoAsync(id, ct); return Results.NoContent(); });

app.MapPost("/api/thoughts/{id:long}/{what}", (long id, string what) => Results.Json(new { undo = jarvis.Touch(id, what) }, json));

// Studying: today's blocks, the days after, a tap on a block, and my slides.
app.MapGet("/api/study", async (CancellationToken ct) => Results.Json(await jarvis.StudyStateAsync(ct), json));
app.MapGet("/api/study/plan", async (CancellationToken ct) => Results.Json(await jarvis.StudyPlanAsync(ct), json));
app.MapPost("/api/study/{id:long}/{what}", async (long id, string what, CancellationToken ct) => Results.Json(new { said = await jarvis.BlockAsync(id, what, ct) }, json));
app.MapPost("/api/study/files/{exam}", async (string exam, string name, HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = Slides.MostBytes + 1000;
    var id = await slides.AddAsync(exam, name, ctx.Request.Body, ct);
    MakeQuestions();
    return new { id };
});
app.MapPost("/api/study/files/{id:long}/remove", (long id) => { slides.Remove(id); return Results.NoContent(); });

app.MapPost("/api/pause", (Pause p) => { jarvis.Pause(p.Paused); return Results.NoContent(); });

// Every ten minutes: what's waiting to be looked up, and once a day a copy of everything and a good morning.
app.Lifetime.ApplicationStarted.Register(() =>
{
    if (app.Configuration["NoTimer"] == "1") return;
    var stop = app.Lifetime.ApplicationStopping;
    // When a study block begins, and when its time is up.
    _ = Task.Run(async () =>
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stop);
                try { if (await jarvis.StudyNoticeAsync(stop) is { } n) Notice.Show(n.Title, n.Text); }
                catch (Exception e) when (e is not OperationCanceledException) { app.Logger.LogError(e, "The study notice failed"); }
            }
        }
        catch (OperationCanceledException) { }
    });
    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
            while (true)
            {
                try
                {
                    if (await jarvis.MorningAsync(stop) is { } day) Notice.Show(day.Title, day.Text);
                    await jarvis.TickAsync(stop);
                }
                catch (Exception e) when (e is not OperationCanceledException) { app.Logger.LogError(e, "The regular check failed"); }
                MakeQuestions(); // if the AI wasn't running the last time
                await Task.Delay(TimeSpan.FromMinutes(10), stop);
            }
        }
        catch (OperationCanceledException) { }
    });
});

app.Run();

// It takes about ten seconds for each page, so nobody waits for it.
void MakeQuestions() => _ = Task.Run(async () =>
{
    try { await slides.WorkAsync(app.Lifetime.ApplicationStopping); }
    catch (Exception e) when (e is not OperationCanceledException) { app.Logger.LogError(e, "Making questions failed"); }
    catch (OperationCanceledException) { }
});

record Say(string? Text);
record Pause(bool Paused);

// Lets the tests start the app.
public partial class Program;
