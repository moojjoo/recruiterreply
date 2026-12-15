using RecruiterReply.Models;
using Stripe;

namespace RecruiterReply.Services;

/// <summary>
/// Maps signed Stripe objects to durable billing facts. Stripe stays the authority for paid revenue;
/// nothing here is sent to GA4.
/// </summary>
public static class StripeBillingFactMapper
{
    /// <summary>Subscription states that count toward paid-active and contracted MRR.</summary>
    public static bool IsPaidActive(string? status) => status is "active" or "past_due";

    public static StripeBillingFact? FromEvent(Event stripeEvent, Func<string?, string?> resolvePlan)
    {
        var occurredAt = new DateTimeOffset(DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc));
        return stripeEvent.Data.Object switch
        {
            Subscription subscription when stripeEvent.Type.StartsWith("customer.subscription.", StringComparison.Ordinal) =>
                FromSubscription(subscription, stripeEvent.Id, stripeEvent.Type, stripeEvent.Livemode, occurredAt, resolvePlan),
            Invoice invoice when stripeEvent.Type == "invoice.paid" => FromPaidInvoice(invoice, stripeEvent, occurredAt),
            Invoice invoice when stripeEvent.Type == "invoice.payment_failed" => FromFailedInvoice(invoice, stripeEvent, occurredAt),
            Refund refund when stripeEvent.Type == "refund.created" => FromRefund(refund, stripeEvent, occurredAt),
            _ => null,
        };
    }

    public static StripeBillingFact? FromSubscription(
        Subscription subscription, string eventId, string eventType, bool livemode,
        DateTimeOffset occurredAt, Func<string?, string?> resolvePlan)
    {
        if (string.IsNullOrWhiteSpace(subscription.Id)) return null;

        var status = eventType == "customer.subscription.deleted" ? "canceled" : subscription.Status;
        var items = subscription.Items?.Data ?? [];
        var plan = items.Select(item => resolvePlan(item.Price?.Id)).FirstOrDefault(p => p is not null);
        return new StripeBillingFact(
            eventId, eventType, livemode, occurredAt, StripeBillingFactTypes.SubscriptionState, subscription.Id,
            SubscriptionId: subscription.Id,
            SubscriptionStatus: status,
            Plan: plan ?? "unknown",
            Currency: subscription.Currency?.ToLowerInvariant(),
            ContractedMonthlyMinor: IsPaidActive(status) ? MonthlyContractValue(subscription) : null);
    }

    /// <summary>
    /// Normalized monthly value of the subscription's recurring prices. Unknown (null) when any item
    /// uses an unsupported interval or a discount applies, so reports warn rather than overstate MRR.
    /// </summary>
    public static long? MonthlyContractValue(Subscription subscription)
    {
        var items = subscription.Items?.Data;
        if (items is null || items.Count == 0) return null;
        if (subscription.Discounts is { Count: > 0 }) return null;
        decimal total = 0;
        foreach (var item in items)
        {
            if (item.Discounts is { Count: > 0 }) return null;
            var price = item.Price;
            if (price?.UnitAmount is not long unitAmount || price.Recurring is null) return null;
            var count = price.Recurring.IntervalCount <= 0 ? 1 : price.Recurring.IntervalCount;
            decimal months = price.Recurring.Interval switch
            {
                "month" => count,
                "year" => count * 12m,
                _ => 0,
            };
            if (months == 0) return null;
            total += unitAmount * Math.Max(item.Quantity, 1) / months;
        }
        return (long)Math.Round(total, MidpointRounding.AwayFromZero);
    }

    private static StripeBillingFact? FromPaidInvoice(Invoice invoice, Event stripeEvent, DateTimeOffset occurredAt)
    {
        var subscriptionId = invoice.Parent?.SubscriptionDetails?.SubscriptionId;
        if (!PaidInvoiceRules.IsEligible(invoice.Id, invoice.Status, invoice.AmountPaid, invoice.Currency, subscriptionId is not null))
            return null;
        return new StripeBillingFact(
            stripeEvent.Id, stripeEvent.Type, stripeEvent.Livemode, occurredAt, StripeBillingFactTypes.InvoicePaid, invoice.Id,
            SubscriptionId: subscriptionId, Currency: invoice.Currency.ToLowerInvariant(), AmountMinor: invoice.AmountPaid,
            TaxMinor: InvoiceTax(invoice));
    }

    /// <summary>Tax included in a paid invoice. Prices are tax-inclusive, so this is not revenue.</summary>
    public static long? InvoiceTax(Invoice invoice) =>
        invoice.TotalTaxes is null ? null : invoice.TotalTaxes.Sum(t => t.Amount);

    private static StripeBillingFact? FromFailedInvoice(Invoice invoice, Event stripeEvent, DateTimeOffset occurredAt)
    {
        var subscriptionId = invoice.Parent?.SubscriptionDetails?.SubscriptionId;
        if (string.IsNullOrWhiteSpace(invoice.Id) || subscriptionId is null || invoice.AmountDue <= 0
            || string.IsNullOrWhiteSpace(invoice.Currency))
            return null;
        return new StripeBillingFact(
            stripeEvent.Id, stripeEvent.Type, stripeEvent.Livemode, occurredAt, StripeBillingFactTypes.InvoicePaymentFailed, invoice.Id,
            SubscriptionId: subscriptionId, Currency: invoice.Currency.ToLowerInvariant(), AmountMinor: invoice.AmountDue);
    }

    private static StripeBillingFact? FromRefund(Refund refund, Event stripeEvent, DateTimeOffset occurredAt)
    {
        if (string.IsNullOrWhiteSpace(refund.Id) || refund.Amount <= 0 || string.IsNullOrWhiteSpace(refund.Currency)
            || refund.Status is "failed" or "canceled")
            return null;
        return new StripeBillingFact(
            stripeEvent.Id, stripeEvent.Type, stripeEvent.Livemode, occurredAt, StripeBillingFactTypes.Refund, refund.Id,
            Currency: refund.Currency.ToLowerInvariant(), AmountMinor: refund.Amount);
    }
}
