namespace RecruiterReply.Models;

/// <summary>
/// Accounts that skip monthly plan limits. Bound only in the Development
/// environment (Dev), for the authenticated Dev smoke account (#855).
/// </summary>
public class UsageQuotaOptions
{
    public const string SectionName = "Usage";

    /// <summary>Comma-separated email addresses. Empty means no exemptions.</summary>
    public string QuotaExemptEmails { get; set; } = string.Empty;
}
