namespace RecruiterReply.Models;

/// <summary>Bound from the "CareerAgent" configuration section. Off unless an environment turns it on.</summary>
public class CareerAgentOptions
{
    public bool Enabled { get; set; }

    /// <summary>
    /// Comma-separated user ids of consenting pilot users. A single string because
    /// AwsSecretsLoader does not expand JSON arrays into indexed configuration keys.
    /// </summary>
    public string PilotUserIds { get; set; } = string.Empty;
}

public static class CareerAgentConsent
{
    /// <summary>Raise this when what the candidate agrees to changes. See docs/CAREER_AGENT_PROOF_REVIEW.md.</summary>
    public const int CurrentVersion = 1;
}

public class CareerAgentEmployment
{
    public string? Employer { get; set; }
    public string? Title { get; set; }
    /// <summary>Calendar month, YYYY-MM.</summary>
    public string? Start { get; set; }
    /// <summary>Calendar month, YYYY-MM. A current role has no end month.</summary>
    public string? End { get; set; }
    public bool Current { get; set; }
}

public class CareerAgentQualification
{
    public string? Name { get; set; }
    /// <summary>Where the candidate can show this, in their own words.</summary>
    public string? Evidence { get; set; }
    public bool Confirmed { get; set; }
}

public class SaveCareerAgentProfileRequest
{
    /// <summary>The consent version the candidate accepted. Nothing is stored without the current one.</summary>
    public int? AcceptedConsentVersion { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    /// <summary>True confirms the contact details now. Otherwise an earlier confirmation stands only if they are unchanged.</summary>
    public bool ContactConfirmed { get; set; }
    public List<CareerAgentEmployment> Employment { get; set; } = [];
    public List<CareerAgentQualification> Qualifications { get; set; } = [];
    public bool GapReviewed { get; set; }
}

public class CareerAgentProfileResponse
{
    /// <summary>Whether this user may save a profile. Reading and deleting never depend on it.</summary>
    public bool Entitled { get; set; }
    public int CurrentConsentVersion { get; set; } = CareerAgentConsent.CurrentVersion;
    public CareerAgentProfileDto? Profile { get; set; }
}

public class CareerAgentProfileDto
{
    public int ConsentVersion { get; set; }
    public DateTime ConsentedAt { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public DateTime? ContactConfirmedAt { get; set; }
    public List<CareerAgentEmployment> Employment { get; set; } = [];
    public List<CareerAgentQualification> Qualifications { get; set; } = [];
    public bool GapReviewed { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>What to fix or acknowledge. An empty list is not permission to submit an application.</summary>
    public IReadOnlyList<CareerAgentFinding> Findings { get; set; } = [];
}

/// <param name="Code">One of <see cref="CareerAgentFindingCodes"/>.</param>
/// <param name="Blocking">False when the candidate only needs to acknowledge it.</param>
/// <param name="Entries">Zero-based positions in the employment or qualifications list.</param>
public record CareerAgentFinding(string Code, bool Blocking, IReadOnlyList<int> Entries);

/// <summary>Shared codes match ReviewFinding in frontend/src/utils/applicationProofReview.ts.</summary>
public static class CareerAgentFindingCodes
{
    public const string ContactReview = "contact-review";
    public const string EmploymentDates = "employment-dates";
    /// <summary>Dates with no employer or title to attach them to.</summary>
    public const string EmploymentDetails = "employment-details";
    public const string EmploymentGap = "employment-gap";
    public const string ClaimEvidence = "claim-evidence";
}
