namespace JobSearch.Core;

/// <summary>Where my settings and saved ads live: ~/.jobsearch, or JOBSEARCH_HOME.</summary>
public static class JobHome
{
    public static string Dir { get; } = Environment.GetEnvironmentVariable("JOBSEARCH_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".jobsearch");

    public static string SettingsPath => Path.Combine(Dir, "settings.json");
    public static string DatabasePath => Path.Combine(Dir, "jobs.db");

    /// <summary>Makes the folder, and settings.json from the example the first time. True if it was made now.</summary>
    public static bool Prepare()
    {
        Directory.CreateDirectory(Dir);
        if (File.Exists(SettingsPath)) return false;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "settings.example.json"), SettingsPath);
        return true;
    }
}
