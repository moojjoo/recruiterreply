namespace RecruiterReply.Models;

/// <summary>Configuration section <c>SupportAgent</c>. Off by default in every environment.</summary>
public sealed class SupportAgentOptions
{
    public bool Enabled { get; set; }
    /// <summary>Comma-separated user IDs who may review tickets. Everyone else gets 404 on review routes.</summary>
    public string ReviewerUserIds { get; set; } = string.Empty;
    public int RetentionDays { get; set; } = 90;
    public int MaxOpenTicketsPerUser { get; set; } = 5;
}

public sealed class CreateSupportTicketRequest
{
    public string? Message { get; set; }
}

public sealed record SupportTicketResponse(Guid Id, string Status, string Message, DateTime CreatedAt, DateTime? ResolvedAt);

public sealed record SupportReviewItem(
    Guid Id, Guid UserId, string CustomerEmail, string Message, string Status,
    string Outcome, string Reason, string Category, string? ArticleId, double Confidence,
    string DraftText, IReadOnlyList<RecruiterReply.Services.SupportSource> Sources, string KnowledgeVersion,
    string? ReviewVerdict, DateTime CreatedAt, DateTime? ResolvedAt);

public sealed class SupportReviewRequest
{
    public string? Verdict { get; set; }
    public bool Resolve { get; set; }
}

public sealed record SupportReviewMetrics(
    int Tickets, int Open, int Escalated, double EscalationRate,
    int Reviewed, int Correct, int Incorrect, int NeedsReview, double? DraftAccuracy,
    double? MedianHoursToResolve, string KnowledgeVersion);
