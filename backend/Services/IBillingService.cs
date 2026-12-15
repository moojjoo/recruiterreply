using RecruiterReply.Models;

namespace RecruiterReply.Services;

public interface IBillingService
{
    Task<string> CreateCheckoutSessionAsync(Guid userId, string tier, string interval = BillingIntervals.Month, CancellationToken cancellationToken = default);
    Task<string?> UpgradeToRecruiterProAsync(Guid userId, string interval = BillingIntervals.Month, CancellationToken cancellationToken = default);
    Task<string> CreatePortalSessionAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<BillingPlanCatalogResponse> GetPlanCatalogAsync(CancellationToken cancellationToken = default);
    Task CancelSubscriptionAsync(Guid userId, CancellationToken cancellationToken = default);
    /// <summary>Returns true for exactly one caller per verified cancellation, so it is counted once.</summary>
    Task<bool> ClaimCancellationEventAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default);
    Task HandleWebhookAsync(string json, string stripeSignatureHeader, CancellationToken cancellationToken = default);
    /// <summary>Stripe mode of the configured secret key: true live, false test, null unknown.</summary>
    bool? ConfiguredLivemode();
    Task<StripeBackfillResult> BackfillBillingLedgerAsync(CancellationToken cancellationToken = default);
}

public sealed record StripeBackfillResult(int SubscriptionStates, int PaidInvoices, int Refunds);
