namespace JobSearch.Core;

/// <summary>Which site an ad came from. Its id says it.</summary>
public static class JobSite
{
    public static bool IsPlatsbanken(string id) => char.IsAsciiDigit(id[0]);

    /// <summary>From a company's own career site, like "ashby:legora:1234".</summary>
    public static bool IsCompany(string id) => id.Contains(':');

    /// <summary>
    /// A company whose website takes open applications by email, like "open-firma.se". It's kept as a job that never
    /// closes, and its link is the page that says where to write.
    /// </summary>
    public static bool IsOpenApplication(string id) => id.StartsWith("open-");

    /// <summary>The whole ad can be read again or was kept. The others only gave the title, or the start of it.</summary>
    public static bool HasWholeAd(string id) => IsPlatsbanken(id) || IsCompany(id) || id.StartsWith("hm-") || id.StartsWith("jobicy-");

    /// <summary>The site's name, or null for a job that was made from an email about my application.</summary>
    public static string? Name(string id, string link)
    {
        if (IsPlatsbanken(id)) return "Platsbanken";
        if (IsCompany(id) || IsOpenApplication(id)) return "Company site";
        return id.Split('-')[0] switch
        {
            "mail" => null,
            "hm" => "Himalayas",
            "linkedin" => "LinkedIn",
            // JobAd Links has ads from many sites, so say which one it is.
            "jl" => Uri.TryCreate(link, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : null,
            var site => char.ToUpperInvariant(site[0]) + site[1..],
        };
    }
}
