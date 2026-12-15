namespace RecruiterReply.Entities;

/// <summary>
/// A signed-in customer's support request and the draft-only agent's suggestion for the owner (#656).
/// The draft is never shown to or sent to the customer. Rows expire after the configured retention
/// period and are removed with the user's account.
/// </summary>
public class SupportTicketEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Status { get; set; } = SupportTicketStatus.Open;
    public string Outcome { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? ArticleId { get; set; }
    public double Confidence { get; set; }
    public string DraftText { get; set; } = string.Empty;
    /// <summary>jsonb array of source path and section references.</summary>
    public string Sources { get; set; } = "[]";
    public string KnowledgeVersion { get; set; } = string.Empty;
    /// <summary>Owner's verdict on the draft: correct, incorrect or needs-review. Null until reviewed.</summary>
    public string? ReviewVerdict { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public static class SupportTicketStatus
{
    public const string Open = "open";
    public const string Resolved = "resolved";
}
