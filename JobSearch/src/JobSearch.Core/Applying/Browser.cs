using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace JobSearch.Core.Applying;

/// <summary>The browser or the page didn't do what it should, in plain words.</summary>
public sealed class BrowserException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A browser without a window, for filling in forms. It's driven with Chrome's DevTools protocol, so no package is needed.
/// It runs the page as it is and doesn't hide that a program is at the wheel: a site that asks gets a true answer.
/// </summary>
public sealed class Browser : IAsyncDisposable
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    readonly Process _process;
    readonly string _dir;
    readonly ClientWebSocket _socket = new();
    readonly SemaphoreSlim _oneAtATime = new(1);
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = [];
    readonly CancellationTokenSource _closed = new();
    string? _session;
    int _last;

    Browser(Process process, string dir) => (_process, _dir) = (process, dir);

    /// <summary>The browser from settings, or else the windowless one Playwright downloads (the newest), or else a normal Chrome.</summary>
    public static string? Find(string chosen = "")
    {
        if (chosen.Length > 0) return File.Exists(chosen) ? chosen : null;
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Caches/ms-playwright");
        var shells = !Directory.Exists(cache) ? Enumerable.Empty<string>() : Directory.GetDirectories(cache, "chromium_headless_shell-*")
            .OrderByDescending(d => int.TryParse(d[(d.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .SelectMany(d => Directory.GetFiles(d, "chrome-headless-shell", SearchOption.AllDirectories));
        return shells.Concat(new[] { "Google Chrome", "Chromium", "Microsoft Edge" }.Select(n => $"/Applications/{n}.app/Contents/MacOS/{n}")).FirstOrDefault(File.Exists);
    }

    public static async Task<Browser> StartAsync(string path, CancellationToken ct = default)
    {
        // A new folder each time, so no cookies follow from one company to the next.
        var dir = Directory.CreateTempSubdirectory("jobs-browser-").FullName;
        var start = new ProcessStartInfo(path)
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
            ArgumentList =
            {
                "--headless", "--remote-debugging-port=0", $"--user-data-dir={dir}", "--no-first-run", "--no-default-browser-check",
                "--mute-audio", "--window-size=1100,1400", "about:blank",
            },
        };
        var process = Process.Start(start) ?? throw new BrowserException("The browser didn't start.");
        var browser = new Browser(process, dir);
        try
        {
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(ct);
            slow.CancelAfter(TimeSpan.FromSeconds(30));
            string? address = null;
            while (address is null && await process.StandardError.ReadLineAsync(slow.Token) is { } line)
                if (Regex.Match(line, @"ws://127\.0\.0\.1:\d+/\S+") is { Success: true } m) address = m.Value;
            if (address is null) throw new BrowserException("The browser stopped before it was ready.");
            // Nobody reads the rest, but it has to go somewhere or the browser waits.
            process.ErrorDataReceived += (_, _) => { };
            _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
            _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);

            await browser._socket.ConnectAsync(new Uri(address), slow.Token);
            _ = browser.ListenAsync();
            var tab = await browser.AskAsync("Target.createTarget", new { url = "about:blank" }, slow.Token);
            var session = await browser.AskAsync("Target.attachToTarget", new { targetId = (string?)tab!["targetId"], flatten = true }, slow.Token);
            browser._session = (string?)session!["sessionId"];
            await browser.AskAsync("Page.enable", new { }, slow.Token);
            return browser;
        }
        catch (Exception e)
        {
            await browser.DisposeAsync();
            if (e is OperationCanceledException && !ct.IsCancellationRequested) throw new BrowserException("The browser took too long to start.", e);
            throw;
        }
    }

    /// <summary>Opens a page and waits until it has loaded.</summary>
    public async Task OpenAsync(string url, CancellationToken ct = default)
    {
        var r = await AskAsync("Page.navigate", new { url }, ct);
        if ((string?)r?["errorText"] is { Length: > 0 } error) throw new BrowserException($"Couldn't open {new Uri(url).Host} ({error}).");
        await UntilAsync("document.readyState === 'complete' && location.href !== 'about:blank'", TimeSpan.FromSeconds(30), ct);
    }

    /// <summary>Runs JavaScript in the page and gives back what it returns. A promise is waited for.</summary>
    public async Task<T?> RunAsync<T>(string script, CancellationToken ct = default)
    {
        var r = await AskAsync("Runtime.evaluate", new { expression = script, awaitPromise = true, returnByValue = true, userGesture = true }, ct);
        if (r?["exceptionDetails"] is { } bad)
            throw new BrowserException("The page didn't work as expected: " + ((string?)bad["exception"]?["description"] ?? (string?)bad["text"])?.Split('\n')[0]);
        return r?["result"]?["value"] is { } v ? v.Deserialize<T>(Json) : default;
    }

    /// <summary>Waits until this is true in the page. False if it never was.</summary>
    public async Task<bool> UntilAsync(string script, TimeSpan atMost, CancellationToken ct = default)
    {
        for (var end = DateTime.UtcNow + atMost; DateTime.UtcNow < end; await Task.Delay(200, ct))
        {
            // Between two pages there's nowhere to run it.
            try { if (await RunAsync<bool>(script, ct)) return true; }
            catch (BrowserException) { }
        }
        return false;
    }

    /// <summary>Puts a file in a file field, like when I choose one.</summary>
    /// <param name="field">JavaScript that gives the field.</param>
    public async Task<bool> ChooseFileAsync(string field, string file, CancellationToken ct = default)
    {
        var r = await AskAsync("Runtime.evaluate", new { expression = field }, ct);
        if ((string?)r?["result"]?["objectId"] is not { } id) return false;
        await AskAsync("DOM.setFileInputFiles", new { files = new[] { file }, objectId = id }, ct);
        return true;
    }

    /// <summary>A picture of the whole page, or of one part of it, as JPEG.</summary>
    /// <param name="of">JavaScript that gives the part's x, y, width and height.</param>
    public async Task<byte[]> PictureAsync(string? of = null, CancellationToken ct = default)
    {
        var size = (await AskAsync("Page.getLayoutMetrics", new { }, ct))!["cssContentSize"]!;
        var part = of is null ? new(0, 0, (double)size["width"]!, (double)size["height"]!) : (await RunAsync<Part>(of, ct))!;
        var clip = new { x = part.X, y = part.Y, width = Math.Min(part.Width, 1400), height = Math.Min(part.Height, 7000), scale = of is null ? 0.7 : 1 };
        var r = await AskAsync("Page.captureScreenshot", new { format = "jpeg", quality = 70, captureBeyondViewport = true, clip }, ct);
        return Convert.FromBase64String((string)r!["data"]!);
    }

    sealed record Part(double X, double Y, double Width, double Height);

    async Task<JsonNode?> AskAsync(string method, object args, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _last);
        var answer = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await SendAsync(new { id, method, @params = args, sessionId = _session }, ct);
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(90), ct);
        }
        catch (Exception e) when (e is TimeoutException or WebSocketException or ObjectDisposedException) { throw new BrowserException("The browser stopped answering.", e); }
        finally { _waiting.TryRemove(id, out _); }
    }

    async Task SendAsync(object message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        await _oneAtATime.WaitAsync(ct);
        try { await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
        finally { _oneAtATime.Release(); }
    }

    async Task ListenAsync()
    {
        var buffer = new byte[1 << 16];
        try
        {
            while (!_closed.IsCancellationRequested)
            {
                using var whole = new MemoryStream();
                WebSocketReceiveResult part;
                do
                {
                    part = await _socket.ReceiveAsync(buffer, _closed.Token);
                    if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                    whole.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);
                var m = JsonNode.Parse(Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length))!;
                // "Leave this page?" and other boxes stop everything until someone answers.
                if ((string?)m["method"] == "Page.javascriptDialogOpening") _ = SendAsync(new { id = Interlocked.Increment(ref _last), method = "Page.handleJavaScriptDialog", @params = new { accept = false }, sessionId = _session }, _closed.Token);
                if ((int?)m["id"] is not { } id || !_waiting.TryGetValue(id, out var answer)) continue;
                if (m["error"] is { } error) answer.TrySetException(new BrowserException("The browser said no: " + (string?)error["message"]));
                else answer.TrySetResult(m["result"]);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or JsonException)
        {
            foreach (var w in _waiting.Values) w.TrySetException(new BrowserException("The browser closed."));
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _session = null;
            if (_socket.State == WebSocketState.Open) await SendAsync(new { id = Interlocked.Increment(ref _last), method = "Browser.close" }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(_socket.State == WebSocketState.None ? 0.1 : 5));
        }
        catch (Exception e) when (e is TimeoutException or WebSocketException) { }
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _closed.Cancel();
        _socket.Dispose();
        _process.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* it's in the temp folder, the Mac tidies it */ }
    }
}
