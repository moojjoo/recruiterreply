using RecruiterReply.Models;

namespace RecruiterReply.Repositories;

/// <summary>Durable, deduplicated Stripe billing facts used for revenue reconciliation.</summary>
public interface IStripeBillingLedger
{
    /// <summary>
    /// Records a fact once. Returns false when the Stripe event, or the same invoice payment or refund
    /// from another event or backfill, was already recorded.
    /// </summary>
    Task<bool> RecordAsync(StripeBillingFact fact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fills fee, tax and subscription details that were unknown when an invoice payment or refund was
    /// first recorded. Known values are never overwritten.
    /// </summary>
    Task EnrichAsync(string factType, string objectId, long? feeMinor, long? taxMinor, string? subscriptionId,
        CancellationToken cancellationToken = default);

    /// <summary>Facts for one Stripe mode that occurred before <paramref name="beforeUtc"/>.</summary>
    Task<IReadOnlyList<StripeBillingFact>> ListAsync(bool livemode, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default);
}
