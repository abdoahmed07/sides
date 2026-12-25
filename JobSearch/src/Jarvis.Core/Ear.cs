using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core;

public sealed class EarException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Turns what I said into text with the speech model on this Mac, the same one Hifz uses. The sound never leaves it and isn't saved.</summary>
public sealed partial class Ear(HttpClient http, string baseUrl)
{
    // The model was made to listen to 30 seconds at a time, which is 1500 steps. Half of that takes half the time, but then a short sentence is sometimes wrong. Fewer than that is no quicker.
    const int Whole = 1500;
    const double Unsure = -0.3;

    public async Task<string> HearAsync(byte[] wav, CancellationToken ct = default)
    {
        // 16 kHz, 16 bits, one channel: 32,000 bytes a second. Under half a second there's nothing to hear.
        if (wav.Length < 44 + 16_000) return "";
        var steps = (int)Math.Clamp((wav.Length - 44) / 32_000.0 * 50 + 128, 768, Whole);
        var (text, language, sure) = await RunAsync(wav, "auto", steps, ct);
        if (sure < Unsure && steps < Whole) (text, language, _) = await RunAsync(wav, "auto", Whole, ct); // so it listens properly when it wasn't sure
        // A short sentence in Swedish is sometimes taken for Norwegian, and then it's written wrong.
        if (language is not ("sv" or "swedish" or "en" or "english" or "ar" or "arabic"))
            (text, _, _) = await RunAsync(wav, language is "no" or "norwegian" or "nn" or "nynorsk" or "da" or "danish" or "is" or "icelandic" or "fo" or "faroese" ? "sv" : "en", Whole, ct);
        return Clean(text);
    }

    /// <summary>Sure is close to 0 when it's certain, and further below when it's guessing.</summary>
    async Task<(string Text, string Language, double Sure)> RunAsync(byte[] wav, string language, int steps, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var sound = new ByteArrayContent(wav);
        sound.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(sound, "file", "said.wav");
        form.Add(new StringContent(language), "language");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("0"), "temperature");
        form.Add(new StringContent(steps.ToString()), "audio_ctx");
        form.Add(new StringContent("true"), "no_language_probabilities"); // it would listen once more, only to say how sure it is of the language
        try
        {
            using var res = await http.PostAsync(baseUrl.TrimEnd('/') + "/inference", form, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new EarException($"The speech model on your Mac answered {(int)res.StatusCode}.");
            using var doc = JsonDocument.Parse(body);
            var e = doc.RootElement;
            string Get(string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
            var sure = e.TryGetProperty("segments", out var parts) && parts.ValueKind == JsonValueKind.Array
                ? parts.EnumerateArray().Select(p => p.TryGetProperty("avg_logprob", out var v) && v.TryGetDouble(out var x) ? x : 0).DefaultIfEmpty(0).Min() : 0;
            return (Get("text"), Get("language").ToLowerInvariant(), sure);
        }
        catch (HttpRequestException e) { throw new EarException("The speech model isn't running on your Mac. You can write to me instead.", e); }
        catch (JsonException e) { throw new EarException("The speech model answered something I couldn't read.", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new EarException("Your Mac took too long to hear that. Try again, or write to me.", e); }
    }

    /// <summary>The model writes lines from film subtitles when it hears nothing. Those aren't mine.</summary>
    public static string Clean(string text)
    {
        var s = Noise().Replace(text, " ");
        s = Again().Replace(Spaces().Replace(s, " ").Trim(), "$1");
        return MadeUp().IsMatch(s) ? "" : s;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|♪|\*[^*]*\*")] private static partial Regex Noise();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=^|[.!?] )([^.!?]{6,}[.!?])(?: \1)+(?= |$)", RegexOptions.IgnoreCase)] private static partial Regex Again(); // it sometimes writes a short sentence twice
    [GeneratedRegex(@"^\W*$|^(thank you( so much)?( for watching)?|thanks for watching|please subscribe|you|bye|tack( så mycket)? för (att (du|ni) (tittade|tittat)|er uppmärksamhet))[.! ]*$|textning|undertext(er|ning)|amara\.org|subtitles by|btistudios", RegexOptions.IgnoreCase)]
    private static partial Regex MadeUp();
}
