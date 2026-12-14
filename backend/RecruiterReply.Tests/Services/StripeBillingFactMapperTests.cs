using RecruiterReply.Models;
using RecruiterReply.Services;
using Stripe;

namespace RecruiterReply.Tests.Services;

public class StripeBillingFactMapperTests
{
    private static string? Plan(string? priceId) => priceId switch
    {
        "price_pro_month" or "price_pro_year" => PlanTiers.Professional,
        _ => null,
    };

    private static Event Parse(string json) => EventUtility.ParseEvent(json, throwOnApiVersionMismatch: false);

    private static string SubscriptionEvent(string type, string status, string interval = "month", long amount = 2400,
        string discounts = "[]", long created = 1765000000) => $$"""
        { "id": "evt_{{type}}_{{status}}", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "{{type}}",
          "created": {{created}}, "livemode": false,
          "data": { "object": { "id": "sub_1", "object": "subscription", "customer": "cus_1", "status": "{{status}}",
            "currency": "usd", "discounts": {{discounts}},
            "items": { "object": "list", "data": [ { "id": "si_1", "object": "subscription_item", "quantity": 1, "discounts": [],
              "price": { "id": "price_pro_{{interval}}", "object": "price", "unit_amount": {{amount}},
                "recurring": { "interval": "{{interval}}", "interval_count": 1 } } } ] } } } }
        """;

    [Fact]
    public void ActiveMonthlySubscriptionRecordsMonthlyContractValueAndUtcEventTime()
    {
        var fact = StripeBillingFactMapper.FromEvent(Parse(SubscriptionEvent("customer.subscription.updated", "active")), Plan)!;
        Assert.Equal(StripeBillingFactTypes.SubscriptionState, fact.FactType);
        Assert.Equal("sub_1", fact.SubscriptionId);
        Assert.Equal(PlanTiers.Professional, fact.Plan);
        Assert.Equal(2400, fact.ContractedMonthlyMinor);
        Assert.Equal(TimeSpan.Zero, fact.OccurredAt.Offset);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765000000), fact.OccurredAt);
        Assert.False(fact.Livemode);
    }

    [Fact]
    public void AnnualPriceIsNormalizedToMonthlyValue()
    {
        var fact = StripeBillingFactMapper.FromEvent(Parse(SubscriptionEvent("customer.subscription.updated", "active", "year", 22900)), Plan)!;
        Assert.Equal(1908, fact.ContractedMonthlyMinor);
    }

    [Fact]
    public void DiscountMakesContractValueUnknownInsteadOfOverstated()
    {
        var json = SubscriptionEvent("customer.subscription.updated", "active", discounts: """["di_1"]""");
        Assert.Null(StripeBillingFactMapper.FromEvent(Parse(json), Plan)!.ContractedMonthlyMinor);
    }

    [Theory]
    [InlineData("customer.subscription.updated", "trialing", "trialing")]
    [InlineData("customer.subscription.created", "incomplete", "incomplete")]
    [InlineData("customer.subscription.deleted", "active", "canceled")]
    public void UnpaidStatesCarryNoContractValue(string type, string status, string expectedStatus)
    {
        var fact = StripeBillingFactMapper.FromEvent(Parse(SubscriptionEvent(type, status)), Plan)!;
        Assert.Equal(expectedStatus, fact.SubscriptionStatus);
        Assert.Null(fact.ContractedMonthlyMinor);
    }

    [Theory]
    [InlineData("paid", 2400, true, true)]
    [InlineData("paid", 0, true, false)]
    [InlineData("open", 2400, true, false)]
    [InlineData("paid", 2400, false, false)]
    public void OnlyPositivePaidSubscriptionInvoicesAreRevenue(string status, long amount, bool subscription, bool expected)
    {
        var parent = subscription
            ? """{ "type": "subscription_details", "subscription_details": { "subscription": "sub_1" } }"""
            : "null";
        var json = $$"""
            { "id": "evt_inv", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "invoice.paid", "created": 1765000000,
              "data": { "object": { "id": "in_1", "object": "invoice", "customer": "cus_1", "status": "{{status}}",
                "amount_paid": {{amount}}, "currency": "usd", "parent": {{parent}} } } }
            """;
        var fact = StripeBillingFactMapper.FromEvent(Parse(json), Plan);
        Assert.Equal(expected, fact is not null);
        if (fact is not null)
        {
            Assert.Equal(StripeBillingFactTypes.InvoicePaid, fact.FactType);
            Assert.Equal(2400, fact.AmountMinor);
            Assert.Equal("sub_1", fact.SubscriptionId);
        }
    }

    [Fact]
    public void FailedSubscriptionInvoiceAndRefundAreRecorded()
    {
        var failed = StripeBillingFactMapper.FromEvent(Parse("""
            { "id": "evt_fail", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "invoice.payment_failed", "created": 1765000000,
              "data": { "object": { "id": "in_2", "object": "invoice", "customer": "cus_1", "status": "open", "amount_due": 2400,
                "currency": "usd", "parent": { "type": "subscription_details", "subscription_details": { "subscription": "sub_1" } } } } }
            """), Plan)!;
        Assert.Equal(StripeBillingFactTypes.InvoicePaymentFailed, failed.FactType);
        Assert.Equal(2400, failed.AmountMinor);

        var refund = StripeBillingFactMapper.FromEvent(Parse("""
            { "id": "evt_re", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "refund.created", "created": 1765000000,
              "data": { "object": { "id": "re_1", "object": "refund", "amount": 1200, "currency": "usd", "status": "succeeded" } } }
            """), Plan)!;
        Assert.Equal(StripeBillingFactTypes.Refund, refund.FactType);
        Assert.Equal("re_1", refund.ObjectId);
        Assert.Equal(1200, refund.AmountMinor);
    }

    [Fact]
    public void CheckoutCompletionIsNotARevenueFact()
    {
        var fact = StripeBillingFactMapper.FromEvent(Parse("""
            { "id": "evt_cs", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "checkout.session.completed", "created": 1765000000,
              "data": { "object": { "id": "cs_1", "object": "checkout.session" } } }
            """), Plan);
        Assert.Null(fact);
    }
}
