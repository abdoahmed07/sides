using System.Text.Json;

namespace Jarvis.Core;

/// <summary>Where Jarvis keeps everything: ~/.jarvis, or JARVIS_HOME.</summary>
public sealed record JarvisHome(string Dir)
{
    public static JarvisHome Here => new(Environment.GetEnvironmentVariable("JARVIS_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".jarvis"));

    public string Settings => Path.Combine(Dir, "settings.json");
    public string Dates => Path.Combine(Dir, "dates.json");
    public string Database => Path.Combine(Dir, "jarvis.db");
    /// <summary>One small Markdown file for each thing I want remembered. I can read and change them myself.</summary>
    public string Notes => Path.Combine(Dir, "notes");
    /// <summary>The websites it builds, one folder each.</summary>
    public string Sites => Path.Combine(Dir, "sites");
    /// <summary>An empty folder to look things up from, so nothing of mine is in reach.</summary>
    public string Work => Path.Combine(Dir, "work");
    public string Backups => Path.Combine(Dir, "backups");
    /// <summary>How I study. A note like the others, but it has its own lines to change.</summary>
    public string Study => Path.Combine(Dir, "study.md");
    /// <summary>The slides I gave it. They never leave this Mac.</summary>
    public string Slides => Path.Combine(Dir, "slides");

    /// <summary>Makes the folders, and the settings from the examples the first time.</summary>
    public void Prepare(string examples)
    {
        foreach (var d in new[] { Dir, Notes, Sites, Work, Backups, Slides }) Directory.CreateDirectory(d);
        CopyOnce("jarvis-settings.example.json", Settings);
        CopyOnce("dates.example.json", Dates);

        void CopyOnce(string example, string to)
        {
            if (!File.Exists(to)) File.Copy(Path.Combine(examples, example), to);
        }
    }
}

public sealed class JarvisSettings
{
    /// <summary>A line or two about me that helps when it looks things up, like which country I live in.</summary>
    public string About { get; set; } = "";

    public string AgendaUrl { get; set; } = "http://localhost:5319";
    public string JobsUrl { get; set; } = "http://localhost:5317";
    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string Model { get; set; } = "gemma4:12b";
    public string WhisperUrl { get; set; } = "http://127.0.0.1:5321";

    /// <summary>The claude command. Empty means the usual places.</summary>
    public string Claude { get; set; } = "";
    public string LookModel { get; set; } = "sonnet";
    public string BuildModel { get; set; } = "opus";
    /// <summary>How many things it may look up a day, so there's always some of my Claude plan left for me.</summary>
    public int LooksPerDay { get; set; } = 10;

    /// <summary>How long before an appointment the phone rings. Reminders ring at their time.</summary>
    public int RingMinutes { get; set; } = 60;

    /// <summary>One message on the Mac between 7 and 11, on days with something in them.</summary>
    public bool MorningMessage { get; set; } = true;

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static JarvisSettings Load(string path) => JsonFile.Read<JarvisSettings>(path, Options) ?? new();
}

static class JsonFile
{
    public static T? Read<T>(string path, JsonSerializerOptions options)
    {
        if (!File.Exists(path)) return default;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options); }
        catch (JsonException e) { throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}.", e); }
    }
}
