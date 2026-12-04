using System.Text.Json;

namespace Inbox.Core;

/// <summary>Where the inbox keeps its settings and emails: ~/.inbox, or INBOX_HOME.</summary>
public static class InboxHome
{
    public static string Dir => Environment.GetEnvironmentVariable("INBOX_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".inbox");

    public static string SettingsPath => Path.Combine(Dir, "settings.json");
    public static string DatabasePath => Path.Combine(Dir, "inbox.db");

    /// <summary>Makes the folder, and settings.json from the example the first time.</summary>
    public static void Prepare()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(SettingsPath))
            File.Copy(Path.Combine(AppContext.BaseDirectory, "inbox-settings.example.json"), SettingsPath);
    }
}

/// <summary>Read from settings.json.</summary>
public sealed class InboxSettings
{
    /// <summary>The mailbox. The password is never here, it's in the Keychain under KeychainService.</summary>
    public string MailHost { get; set; } = "imap.mail.me.com";
    public int MailPort { get; set; } = 993;
    public string MailUser { get; set; } = "";
    public string KeychainService { get; set; } = "inbox-mail";

    /// <summary>Folders that are never read. Junk, trash and drafts are skipped anyway.</summary>
    public List<string> SkipFolders { get; set; } = [];

    /// <summary>How far back emails are kept for search the first time. 0 means all of them.</summary>
    public int SearchDaysBack { get; set; } = 365;

    /// <summary>Inbox emails newer than this are sorted by the local AI. Older ones only by the rules.</summary>
    public int SortDaysBack { get; set; } = 30;

    /// <summary>How often to look for new mail while the website runs.</summary>
    public int CheckMinutes { get; set; } = 15;

    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string Model { get; set; } = "gemma4:12b";

    /// <summary>My name, at the end of reply drafts.</summary>
    public string Name { get; set; } = "";

    /// <summary>A line about me, so the AI knows what matters to me. Can be empty.</summary>
    public string AboutMe { get; set; } = "";

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static InboxSettings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<InboxSettings>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (JsonException e)
        {
            var what = e.Message.Split(" Path:")[0].Split(" LineNumber:")[0];
            throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}: {what}");
        }
    }
}
