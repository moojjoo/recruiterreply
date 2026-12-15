using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;

namespace RecruiterReply.Repositories;

/// <summary>Model cost for one UTC calendar month and plan. Cost is null when any call had no known price.</summary>
public sealed record AiMonthlyPlanCost(DateTimeOffset MonthStartUtc, string Plan, long? CostMicroUsd, int Calls);

public interface IAiCostSource
{
    /// <summary>Earliest recorded AI call, or null when none exists yet.</summary>
    Task<DateTimeOffset?> CoverageStartAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AiMonthlyPlanCost>> ListMonthlyAsync(DateTimeOffset beforeUtc, CancellationToken cancellationToken = default);
}

public sealed class AiCostSource : IAiCostSource
{
    private readonly RecruiterReplyDbContext _dbContext;

    public AiCostSource(RecruiterReplyDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<DateTimeOffset?> CoverageStartAsync(CancellationToken cancellationToken = default)
    {
        var first = await _dbContext.Database
            .SqlQuery<DateTime?>($"""SELECT min(occurred_at) AS "Value" FROM ai_usage_costs""")
            .SingleAsync(cancellationToken);
        return first is null ? null : new DateTimeOffset(DateTime.SpecifyKind(first.Value, DateTimeKind.Utc));
    }

    public async Task<IReadOnlyList<AiMonthlyPlanCost>> ListMonthlyAsync(DateTimeOffset beforeUtc, CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.Database.SqlQuery<Row>($"""
            SELECT date_trunc('month', occurred_at AT TIME ZONE 'UTC') AS "MonthStart",
                   plan AS "Plan",
                   CASE WHEN bool_or(cost_micro_usd IS NULL) THEN NULL ELSE sum(cost_micro_usd) END AS "CostMicroUsd",
                   count(*)::int AS "Calls"
            FROM ai_usage_costs
            WHERE occurred_at < {beforeUtc.UtcDateTime}
            GROUP BY 1, 2
            ORDER BY 1, 2
            """).ToListAsync(cancellationToken);
        return rows.Select(r => new AiMonthlyPlanCost(
            new DateTimeOffset(DateTime.SpecifyKind(r.MonthStart, DateTimeKind.Utc)), r.Plan, r.CostMicroUsd, r.Calls)).ToList();
    }

    private sealed class Row
    {
        public DateTime MonthStart { get; set; }
        public string Plan { get; set; } = "";
        public long? CostMicroUsd { get; set; }
        public int Calls { get; set; }
    }
}
