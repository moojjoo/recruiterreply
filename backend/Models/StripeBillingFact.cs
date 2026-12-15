namespace RecruiterReply.Models;

/// <summary>Kinds of durable Stripe billing facts kept for revenue reconciliation (#655).</summary>
public static class StripeBillingFactTypes
{
    public const string SubscriptionState = "subscription_state";
    public const string InvoicePaid = "invoice_paid";
    public const string InvoicePaymentFailed = "invoice_payment_failed";
    public const string Refund = "refund";
}

/// <summary>
/// One reconciled fact from a signed Stripe event, or from an owner-started Stripe backfill.
/// It holds no customer identifier, email, payment method or raw payload.
/// </summary>
public sealed record StripeBillingFact(
    string StripeEventId,
    string EventType,
    bool Livemode,
    DateTimeOffset OccurredAt,
    string FactType,
    string ObjectId,
    string? SubscriptionId = null,
    string? SubscriptionStatus = null,
    string? Plan = null,
    string? Currency = null,
    long? AmountMinor = null,
    long? ContractedMonthlyMinor = null,
    long? FeeMinor = null,
    long? TaxMinor = null);
