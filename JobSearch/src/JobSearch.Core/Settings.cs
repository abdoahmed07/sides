using System.Text.Json;

namespace JobSearch.Core;

/// <summary>What I'm looking for. Read from settings.json.</summary>
public sealed class Settings
{
    /// <summary>Occupation fields to fetch. apaJ_2ja_LuF is Data/IT.</summary>
    public List<string> OccupationFields { get; set; } = ["apaJ_2ja_LuF"];

    /// <summary>Occupation fields with every kind of job, where only the tech jobs are kept. 6Hq3_tKo_V57 is technical work.</summary>
    public List<string> MixedFields { get; set; } = [];

    /// <summary>
    /// Company job sites to read, like "ashby:legora" or "teamtailor:career.example.se". The Teamtailor
    /// ones that show up in saved ads are found by themselves and don't need to be here.
    /// </summary>
    public List<string> CompanySites { get; set; } = [];

    /// <summary>Ads with fewer points than this are hidden.</summary>
    public int MinPoints { get; set; } = 3;

    /// <summary>Autopilot also takes jobs from this many points, when nothing in the ad counts against me.</summary>
    public int ApplyPoints { get; set; } = 9;

    /// <summary>Points by region name, for example "Stockholms län".</summary>
    public Dictionary<string, int> Places { get; set; } = new();
    public int OtherPlaces { get; set; }
    public int Remote { get; set; }

    public int FullTime { get; set; }
    public int PartTime { get; set; }

    /// <summary>Skills I have. Added up, but never more than MaxSkillPoints.</summary>
    public Dictionary<string, int> Skills { get; set; } = new();
    public int MaxSkillPoints { get; set; } = 8;

    /// <summary>Skill points for a tech job where I only get the title, like from a LinkedIn email.</summary>
    public int ShortAd { get; set; }

    /// <summary>Other words, good (plus) or bad (minus). Each counts once.</summary>
    public Dictionary<string, int> Words { get; set; } = new();

    /// <summary>Words that only count when they're in the title.</summary>
    public Dictionary<string, int> TitleWords { get; set; } = new();

    /// <summary>A word in the ad's title counts this many times.</summary>
    public int TitleTimes { get; set; } = 2;

    /// <summary>Ads asking for more years of experience than this get TooManyYears.</summary>
    public int MaxYears { get; set; } = 2;
    public int TooManyYears { get; set; } = -5;
    public int NoExperienceNeeded { get; set; }

    /// <summary>Remote jobs from abroad (Himalayas): on or off, what to search for, and who I am.</summary>
    public bool RemoteAbroad { get; set; } = true;
    public List<string> RemoteSearches { get; set; } = ["developer", "software engineer"];
    public int RemoteMaxPages { get; set; } = 5;
    public string RemoteCountry { get; set; } = "Sweden";

    /// <summary>UTC offsets I can work in. Sweden is +1 in winter and +2 in summer.</summary>
    public List<double> RemoteTimezones { get; set; } = [1, 2];
    public bool RemoteContractors { get; set; }

    /// <summary>The local AI that writes cover letters.</summary>
    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string LetterModel { get; set; } = "gemma4:12b";

    /// <summary>The mail to watch for answers. MailUser empty means the email under Your details.</summary>
    public string MailHost { get; set; } = "imap.mail.me.com";
    public int MailPort { get; set; } = 993;
    public string MailUser { get; set; } = "";
    public List<string> MailFolders { get; set; } = ["INBOX", "Junk"];

    /// <summary>Where the emails on the People page are sent from, with the same user and password.</summary>
    public string SmtpHost { get; set; } = "smtp.mail.me.com";
    public int SmtpPort { get; set; } = 587;
    public string SentFolder { get; set; } = "Sent Messages";

    /// <summary>For trying things out: saves the emails as files in this folder instead of sending them.</summary>
    public string SendToFolder { get; set; } = "";

    /// <summary>The browser that fills in application forms. Empty means the one Playwright downloaded, or else Chrome.</summary>
    public string BrowserPath { get; set; } = "";

    /// <summary>How far back the first check reads.</summary>
    public int MailDaysBack { get; set; } = 60;

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Settings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (JsonException e)
        {
            var what = e.Message.Split(" Path:")[0].Split(" LineNumber:")[0];
            throw new InvalidDataException($"{path} has a mistake on line {e.LineNumber + 1}: {what}");
        }
    }
}
