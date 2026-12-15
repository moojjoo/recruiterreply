using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;
using RecruiterReply.Models;

namespace RecruiterReply.Repositories;

public sealed class StripeBillingLedger : IStripeBillingLedger
{
    private readonly RecruiterReplyDbContext _dbContext;

    public StripeBillingLedger(RecruiterReplyDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> RecordAsync(StripeBillingFact fact, CancellationToken cancellationToken = default)
    {
        // The event-id primary key and the unique (fact_type, object_id) index for money movements
        // make duplicate, concurrent and backfilled deliveries count once.
        var inserted = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stripe_billing_events
                (stripe_event_id, event_type, livemode, occurred_at, fact_type, object_id,
                 subscription_id, subscription_status, plan, currency, amount_minor, contracted_monthly_minor)
            VALUES
                ({fact.StripeEventId}, {fact.EventType}, {fact.Livemode}, {fact.OccurredAt.UtcDateTime}, {fact.FactType}, {fact.ObjectId},
                 {fact.SubscriptionId}, {fact.SubscriptionStatus}, {fact.Plan}, {fact.Currency}, {fact.AmountMinor}, {fact.ContractedMonthlyMinor})
            ON CONFLICT DO NOTHING
            """, cancellationToken);
        return inserted == 1;
    }

    public async Task<IReadOnlyList<StripeBillingFact>> ListAsync(bool livemode, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.Database.SqlQuery<LedgerRow>($"""
            SELECT stripe_event_id AS "StripeEventId", event_type AS "EventType", livemode AS "Livemode",
                   occurred_at AS "OccurredAt", fact_type AS "FactType", object_id AS "ObjectId",
                   subscription_id AS "SubscriptionId", subscription_status AS "SubscriptionStatus", plan AS "Plan",
                   currency AS "Currency", amount_minor AS "AmountMinor", contracted_monthly_minor AS "ContractedMonthlyMinor"
            FROM stripe_billing_events
            WHERE livemode = {livemode} AND occurred_at < {beforeUtc.UtcDateTime}
            ORDER BY occurred_at, stripe_event_id
            """).ToListAsync(cancellationToken);

        return rows.Select(r => new StripeBillingFact(
            r.StripeEventId, r.EventType, r.Livemode, new DateTimeOffset(DateTime.SpecifyKind(r.OccurredAt, DateTimeKind.Utc)),
            r.FactType, r.ObjectId, r.SubscriptionId, r.SubscriptionStatus, r.Plan, r.Currency, r.AmountMinor, r.ContractedMonthlyMinor))
            .ToList();
    }

    private sealed class LedgerRow
    {
        public string StripeEventId { get; set; } = "";
        public string EventType { get; set; } = "";
        public bool Livemode { get; set; }
        public DateTime OccurredAt { get; set; }
        public string FactType { get; set; } = "";
        public string ObjectId { get; set; } = "";
        public string? SubscriptionId { get; set; }
        public string? SubscriptionStatus { get; set; }
        public string? Plan { get; set; }
        public string? Currency { get; set; }
        public long? AmountMinor { get; set; }
        public long? ContractedMonthlyMinor { get; set; }
    }
}
