using System.Text.Json;

namespace JobSearch.Core;

/// <summary>
/// My details for application forms, and the facts cover letters may use.
/// Saved in ~/.jobsearch/profile.json, never in the repo.
/// </summary>
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string LinkedIn { get; set; } = "";
    public string GitHub { get; set; } = "";
    public string Portfolio { get; set; } = "";

    /// <summary>What I write when a form asks for my salary wish (löneanspråk), for example "32 000 kr i månaden".</summary>
    public string SalaryWish { get; set; } = "";

    /// <summary>Paths to my CV as PDF, in English and Swedish.</summary>
    public string CvEnglish { get; set; } = "";
    public string CvSwedish { get; set; } = "";

    /// <summary>
    /// What a cover letter may say about me: education, projects, work,
    /// skills. The letter writer is told to use nothing else.
    /// </summary>
    public string Facts { get; set; } = "";

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PathIn(string dir) => System.IO.Path.Combine(dir, "profile.json");

    public static Profile Load(string dir)
    {
        var path = PathIn(dir);
        if (!File.Exists(path)) return new Profile();
        try { return JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Options) ?? new Profile(); }
        catch (JsonException e) { throw new InvalidDataException($"{path} has a mistake: {e.Message}"); }
    }

    public void Save(string dir)
    {
        Directory.CreateDirectory(dir);
        var path = PathIn(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
