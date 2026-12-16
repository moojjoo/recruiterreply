using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Extensions;
using RecruiterReply.Middleware;
using RecruiterReply.Models;
using RecruiterReply.Services;

namespace RecruiterReply.Controllers;

/// <summary>
/// Signed-in support intake with a draft-only agent and human handoff (#656). Customers see only
/// their own tickets and never see the agent's draft. Configured reviewers see the review queue;
/// everyone else gets 404 there. Nothing here sends a message, issues a refund or changes an account.
/// </summary>
[ApiController]
[Route("api/support")]
[Authorize]
[RequireSupportAgentEnabled]
public sealed class SupportController : ControllerBase
{
    public const int MaxMessageLength = 2000;
    private static readonly string[] Verdicts = ["correct", "incorrect", "needs-review"];

    private readonly RecruiterReplyDbContext _db;
    private readonly ISupportDraftAgent _agent;
    private readonly SupportAgentOptions _options;
    private readonly TimeProvider _time;

    public SupportController(RecruiterReplyDbContext db, ISupportDraftAgent agent, IOptions<SupportAgentOptions> options, TimeProvider time)
    {
        _db = db;
        _agent = agent;
        _options = options.Value;
        _time = time;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    [HttpPost("tickets")]
    [EnableRateLimiting("support-tickets")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<ActionResult<SupportTicketResponse>> Create([FromBody] CreateSupportTicketRequest request, CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var message = request.Message?.Trim();
        if (string.IsNullOrEmpty(message)) return BadRequest(new { error = "Describe what you need help with." });
        if (message.Length > MaxMessageLength) return BadRequest(new { error = $"Keep your message under {MaxMessageLength} characters." });

        await PurgeExpiredAsync(ct);
        var open = await _db.SupportTickets.CountAsync(t => t.UserId == userId && t.Status == SupportTicketStatus.Open, ct);
        if (open >= _options.MaxOpenTicketsPerUser)
            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "You already have several open requests. We'll reply to those first." });

        var draft = _agent.Draft(message);
        var now = Now;
        var ticket = new SupportTicketEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Message = message,
            Status = SupportTicketStatus.Open,
            Outcome = draft.Outcome,
            Reason = draft.Reason,
            Category = draft.Category,
            ArticleId = draft.ArticleId,
            Confidence = draft.Confidence,
            DraftText = draft.Text,
            Sources = JsonSerializer.Serialize(draft.Sources),
            KnowledgeVersion = draft.KnowledgeVersion,
            CreatedAt = now,
            ExpiresAt = now.AddDays(Math.Clamp(_options.RetentionDays, 1, 365)),
        };
        _db.SupportTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, ToCustomer(ticket));
    }

    [HttpGet("tickets")]
    public async Task<ActionResult<IReadOnlyList<SupportTicketResponse>>> List(CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var now = Now;
        var tickets = await _db.SupportTickets.AsNoTracking()
            .Where(t => t.UserId == userId && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt)
            .Take(50)
            .ToListAsync(ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(tickets.Select(ToCustomer).ToList());
    }

    [HttpGet("review")]
    public async Task<ActionResult<IReadOnlyList<SupportReviewItem>>> Review([FromQuery] string status = SupportTicketStatus.Open, CancellationToken ct = default)
    {
        if (!IsReviewer()) return NotFound();
        if (status is not (SupportTicketStatus.Open or SupportTicketStatus.Resolved)) return BadRequest(new { error = "Unknown status." });
        await PurgeExpiredAsync(ct);
        var items = await (from t in _db.SupportTickets.AsNoTracking()
                           join u in _db.Users.AsNoTracking() on t.UserId equals u.Id
                           where t.Status == status
                           orderby t.CreatedAt
                           select new { Ticket = t, u.Email })
            .Take(200)
            .ToListAsync(ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(items.Select(i => ToReview(i.Ticket, i.Email)).ToList());
    }

    [HttpPost("review/{id:guid}")]
    public async Task<ActionResult<SupportReviewItem>> RecordReview(Guid id, [FromBody] SupportReviewRequest request, CancellationToken ct)
    {
        if (!IsReviewer()) return NotFound();
        if (request.Verdict is not null && !Verdicts.Contains(request.Verdict)) return BadRequest(new { error = "Unknown verdict." });
        var now = Now;
        var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id && t.ExpiresAt > now, ct);
        if (ticket is null) return NotFound();

        if (request.Verdict is not null) ticket.ReviewVerdict = request.Verdict;
        if (request.Resolve && ticket.Status != SupportTicketStatus.Resolved)
        {
            ticket.Status = SupportTicketStatus.Resolved;
            ticket.ResolvedAt = now;
        }
        await _db.SaveChangesAsync(ct);
        var email = await _db.Users.AsNoTracking().Where(u => u.Id == ticket.UserId).Select(u => u.Email).FirstOrDefaultAsync(ct) ?? string.Empty;
        return Ok(ToReview(ticket, email));
    }

    /// <summary>Aggregate measurements for #656: escalation rate, reviewed draft accuracy and time to resolve.</summary>
    [HttpGet("review/metrics")]
    public async Task<ActionResult<SupportReviewMetrics>> Metrics(CancellationToken ct)
    {
        if (!IsReviewer()) return NotFound();
        var now = Now;
        var rows = await _db.SupportTickets.AsNoTracking()
            .Where(t => t.ExpiresAt > now)
            .Select(t => new { t.Status, t.Outcome, t.ReviewVerdict, t.CreatedAt, t.ResolvedAt })
            .ToListAsync(ct);
        var reviewed = rows.Where(r => r.ReviewVerdict is not null).ToList();
        var correct = reviewed.Count(r => r.ReviewVerdict == "correct");
        var incorrect = reviewed.Count(r => r.ReviewVerdict == "incorrect");
        var judged = correct + incorrect;
        var hours = rows.Where(r => r.ResolvedAt is not null)
            .Select(r => (r.ResolvedAt!.Value - r.CreatedAt).TotalHours).OrderBy(h => h).ToList();
        var middle = hours.Count / 2;
        double? median = hours.Count switch
        {
            0 => null,
            _ when hours.Count % 2 == 0 => (hours[middle - 1] + hours[middle]) / 2,
            _ => hours[middle]
        };
        Response.Headers.CacheControl = "no-store";
        return Ok(new SupportReviewMetrics(
            rows.Count,
            rows.Count(r => r.Status == SupportTicketStatus.Open),
            rows.Count(r => r.Outcome == "escalate"),
            rows.Count == 0 ? 0 : (double)rows.Count(r => r.Outcome == "escalate") / rows.Count,
            reviewed.Count, correct, incorrect, reviewed.Count(r => r.ReviewVerdict == "needs-review"),
            judged == 0 ? null : (double)correct / judged,
            median,
            _agent.KnowledgeVersion));
    }

    private bool IsReviewer()
    {
        var userId = User.GetRequiredUserId();
        return userId != Guid.Empty && _options.ReviewerUserIds
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(value => Guid.TryParse(value, out var id) && id == userId);
    }

    private async Task PurgeExpiredAsync(CancellationToken ct)
    {
        var now = Now;
        var expired = await _db.SupportTickets.Where(t => t.ExpiresAt <= now).ToListAsync(ct);
        if (expired.Count == 0) return;
        _db.SupportTickets.RemoveRange(expired);
        await _db.SaveChangesAsync(ct);
    }

    private static SupportTicketResponse ToCustomer(SupportTicketEntity t) =>
        new(t.Id, t.Status, t.Message, t.CreatedAt, t.ResolvedAt);

    private static SupportReviewItem ToReview(SupportTicketEntity t, string email) => new(
        t.Id, t.UserId, email, t.Message, t.Status, t.Outcome, t.Reason, t.Category, t.ArticleId, t.Confidence,
        t.DraftText, JsonSerializer.Deserialize<List<SupportSource>>(t.Sources) ?? [], t.KnowledgeVersion,
        t.ReviewVerdict, t.CreatedAt, t.ResolvedAt);
}
