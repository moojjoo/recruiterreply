namespace RecruiterReply.Entities;

/// <summary>
/// What a candidate consented to give Career Agent: contact details, work history and
/// qualifications. Kept apart from <see cref="CareerProfileEntity"/>, which holds job preferences
/// and is shared with the recruiter inbox, so withdrawing consent removes only this row.
/// </summary>
public class CareerAgentProfileEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    /// <summary>Version of <see cref="Models.CareerAgentConsent"/> the candidate accepted.</summary>
    public int ConsentVersion { get; set; }
    public DateTime ConsentedAt { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    /// <summary>When the candidate last confirmed the contact details. Null = never.</summary>
    public DateTime? ContactConfirmedAt { get; set; }
    /// <summary>jsonb array of <see cref="Models.CareerAgentEmployment"/>.</summary>
    public string Employment { get; set; } = "[]";
    /// <summary>jsonb array of <see cref="Models.CareerAgentQualification"/>.</summary>
    public string Qualifications { get; set; } = "[]";
    public bool GapReviewed { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
