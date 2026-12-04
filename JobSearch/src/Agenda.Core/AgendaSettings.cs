using System.Text.Json;

namespace Agenda.Core;

/// <summary>Where the calendar keeps its settings and notes: ~/.agenda, or AGENDA_HOME.</summary>
public static class AgendaHome
{
    public static string Dir => Environment.GetEnvironmentVariable("AGENDA_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agenda");

    public static string SettingsPath => Path.Combine(Dir, "settings.json");
    public static string DatabasePath => Path.Combine(Dir, "agenda.db");

    public static void Prepare()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(SettingsPath))
            File.Copy(Path.Combine(AppContext.BaseDirectory, "agenda-settings.example.json"), SettingsPath);
    }
}

public sealed class AgendaSettings
{
    /// <summary>The iCloud account. The app-specific password is in the Keychain under KeychainService.</summary>
    public string User { get; set; } = "";
    public string KeychainService { get; set; } = "agenda-icloud";
    public string CalDavUrl { get; set; } = "https://caldav.icloud.com/";
    public string TimeZone { get; set; } = "Europe/Stockholm";

    /// <summary>Where new events go unless I pick another calendar. Empty means the first one.</summary>
    public string DefaultCalendar { get; set; } = "";

    /// <summary>Mail I send to myself with one of these words in the subject becomes events.</summary>
    public List<string> MailWords { get; set; } = ["cal", "kalender", "calendar"];
    public string MailHost { get; set; } = "imap.mail.me.com";
    public int MailPort { get; set; } = 993;
    public int MailCheckMinutes { get; set; } = 2;

    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string Model { get; set; } = "gemma4:12b";

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AgendaSettings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AgendaSettings>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (JsonException e)
        {
            var what = e.Message.Split(" Path:")[0].Split(" LineNumber:")[0];
            throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}: {what}");
        }
    }
}
