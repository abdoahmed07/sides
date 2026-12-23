namespace JobSearch.Core;

/// <summary>Someone an ad says to contact, as the ad writes it.</summary>
public sealed record AdContact(string? Name, string Email, string? Role);

/// <summary>
/// One job ad, cut down to what the tool needs. Contact names and emails
/// from the ad are never stored.
/// </summary>
public sealed record Ad
{
    public required string Id { get; init; }
    public required string Headline { get; init; }
    public string? Employer { get; init; }
    public string? Municipality { get; init; }
    public string? Region { get; init; }
    public DateTime? Published { get; init; }
    public DateTime? Deadline { get; init; }

    /// <summary>The ad on Platsbanken.</summary>
    public required string Link { get; init; }

    /// <summary>Where to apply, if the ad gives a web address.</summary>
    public string? ApplyLink { get; init; }

    /// <summary>"Heltid" or "Deltid", as the ad says.</summary>
    public string? WorkingHours { get; init; }

    /// <summary>"Arbete på plats", "Hybridarbete" or "Distansarbete".</summary>
    public string? WorkplaceModel { get; init; }

    public bool? ExperienceRequired { get; init; }

    /// <summary>
    /// Where to email the application, when the ad asks for that, and the reference
    /// to quote. Only read when I apply, never stored.
    /// </summary>
    public string? ApplyEmail { get; init; }
    public string? ApplyReference { get; init; }

    /// <summary>The people the ad says to contact. Only read when I write to one of them.</summary>
    public IReadOnlyList<AdContact> Contacts { get; init; } = [];

    /// <summary>The ad text. Used for points, never stored.</summary>
    public string Text { get; init; } = "";
}
