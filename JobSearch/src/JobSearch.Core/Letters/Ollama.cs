using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobSearch.Core.Letters;

/// <summary>One call to the local AI. Errors come out as LetterException with a plain message.</summary>
public static class Ollama
{
    public static async Task<string> GenerateAsync(HttpClient http, string baseUrl, string model, string prompt,
        bool json = false, double temperature = 0.4, CancellationToken ct = default, IReadOnlyList<byte[]>? images = null,
        JsonNode? shape = null)
    {
        // Pictures go along as base64. Only models that can see, like gemma4, use them.
        var pics = images?.Select(Convert.ToBase64String).ToArray();
        var body = new Dictionary<string, object>
        {
            ["model"] = model, ["prompt"] = prompt, ["stream"] = false, ["think"] = false,
            ["options"] = new { temperature },
        };
        // A JSON schema makes the model keep to those fields.
        if (shape is not null) body["format"] = shape;
        else if (json) body["format"] = "json";
        if (pics is { Length: > 0 }) body["images"] = pics;
        HttpResponseMessage res;
        try
        {
            res = await http.PostAsJsonAsync(baseUrl.TrimEnd('/') + "/api/generate", body, ct);
        }
        catch (HttpRequestException e)
        {
            throw new LetterException("The local AI (Ollama) isn't running. Start it with: brew services start ollama", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new LetterException("The local AI took too long. Try again, it's faster once the model is loaded.", e);
        }

        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new LetterException($"The model {model} isn't downloaded. Get it with: ollama pull {model}");
            if (!res.IsSuccessStatusCode)
                throw new LetterException($"The local AI answered {(int)res.StatusCode}: {text}");
            try
            {
                using var doc = JsonDocument.Parse(text);
                var answer = doc.RootElement.GetProperty("response").GetString();
                if (string.IsNullOrWhiteSpace(answer)) throw new LetterException("The local AI wrote nothing. Try again.");
                return answer;
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new LetterException("The local AI's answer looked different than expected.", e);
            }
        }
    }
}
