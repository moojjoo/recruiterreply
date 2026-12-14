using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RecruiterReply.Data;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Integration;

// Runs only with an explicitly provided, disposable PostgreSQL database.
// Never point BILLING_TEST_DATABASE_URL at a shared environment.
[Collection("BillingPostgres")]
public sealed class StripeBillingLedgerPostgresTests
{
    private const string WebhookSecret = "whsec_test_secret";

    [Fact]
    public async Task DuplicateConcurrentBackfilledAndOutOfOrderDeliveriesReconcileOnce()
    {
        var connection = Environment.GetEnvironmentVariable("BILLING_TEST_DATABASE_URL");
        if (string.IsNullOrWhiteSpace(connection)) return;

        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(connection).Options;
        var s = Guid.NewGuid().ToString("N");
        await using var db = new RecruiterReplyDbContext(options);
        await db.Database.MigrateAsync();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-30).ToUnixTimeSeconds();

        try
        {
            // Same invoice under two event ids, each delivered four times at once, then a backfill of it.
            var paid = Enumerable.Range(0, 8).Select(i => InvoicePaid($"evt_{s}_paid_{i % 2}", s, t0 + 60)).ToList();
            await Task.WhenAll(paid.Select(p => DeliverAsync(options, p)));
            await using (var ledgerDb = new RecruiterReplyDbContext(options))
            {
                Assert.False(await new StripeBillingLedger(ledgerDb).RecordAsync(new StripeBillingFact(
                    $"backfill:in_{s}", "backfill.invoice", false, DateTimeOffset.FromUnixTimeSeconds(t0 + 60),
                    StripeBillingFactTypes.InvoicePaid, $"in_{s}", $"sub_{s}", Currency: "usd", AmountMinor: 2400)));
            }

            // Cancellation is delivered before the older active update.
            await DeliverAsync(options, Subscription($"evt_{s}_deleted", s, "customer.subscription.deleted", "canceled", t0 + 300));
            await DeliverAsync(options, Subscription($"evt_{s}_active", s, "customer.subscription.updated", "active", t0 + 120));
            await DeliverAsync(options, Subscription($"evt_{s}_active", s, "customer.subscription.updated", "active", t0 + 120));

            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DeliverAsync(options, Refund($"evt_{s}_refund", s, t0 + 200))));

            var rows = (await new StripeBillingLedger(db).ListAsync(false, DateTimeOffset.UtcNow.AddMinutes(1)))
                .Where(f => f.ObjectId.EndsWith(s, StringComparison.Ordinal)).ToList();
            Assert.Single(rows, f => f.FactType == StripeBillingFactTypes.InvoicePaid);
            Assert.Single(rows, f => f.FactType == StripeBillingFactTypes.Refund);
            Assert.Equal(2, rows.Count(f => f.FactType == StripeBillingFactTypes.SubscriptionState));
            Assert.All(rows, f => Assert.Equal(TimeSpan.Zero, f.OccurredAt.Offset));

            var facts = SubscriptionEconomicsService.ToEconomicsFacts(rows, "test");
            var report = SubscriptionEconomicsReportBuilder.Build(facts, new SubscriptionEconomicsPeriod(
                DateTimeOffset.FromUnixTimeSeconds(t0), DateTimeOffset.UtcNow.AddMinutes(1), "test",
                new HashSet<SubscriptionEconomicsFactType> { SubscriptionEconomicsFactType.Refund, SubscriptionEconomicsFactType.InvoicePaid }));
            Assert.Equal(0, report.PaidActive);
            var usd = Assert.Single(report.Currencies);
            Assert.Equal(2400, usd.CashCollectedMinor);
            Assert.Equal(1000, usd.RefundsMinor);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_billing_events WHERE object_id LIKE {"%" + s}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_paid_invoices WHERE stripe_invoice_id = {"in_" + s}");
        }
    }

    private static async Task DeliverAsync(DbContextOptions<RecruiterReplyDbContext> options, string payload)
    {
        await using var db = new RecruiterReplyDbContext(options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Stripe:WebhookSecret"] = WebhookSecret,
                ["Stripe:PriceId:Professional"] = "price_pro_month",
            }).Build();
        var sut = new BillingService(new UserRepository(db), configuration, NullLogger<BillingService>.Instance,
            dbContext: db, billingLedger: new StripeBillingLedger(db));
        await sut.HandleWebhookAsync(payload, StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret));
    }

    private static string InvoicePaid(string eventId, string s, long created) => $$"""
        { "id": "{{eventId}}", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "invoice.paid", "created": {{created}},
          "data": { "object": { "id": "in_{{s}}", "object": "invoice", "customer": "cus_{{s}}", "status": "paid",
            "amount_paid": 2400, "currency": "usd",
            "parent": { "type": "subscription_details", "subscription_details": { "subscription": "sub_{{s}}" } } } } }
        """;

    private static string Subscription(string eventId, string s, string type, string status, long created) => $$"""
        { "id": "{{eventId}}", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "{{type}}", "created": {{created}},
          "data": { "object": { "id": "sub_{{s}}", "object": "subscription", "customer": "cus_{{s}}", "status": "{{status}}", "currency": "usd",
            "items": { "object": "list", "data": [ { "id": "si_{{s}}", "object": "subscription_item", "quantity": 1,
              "price": { "id": "price_pro_month", "object": "price", "unit_amount": 2400, "recurring": { "interval": "month", "interval_count": 1 } } } ] } } } }
        """;

    private static string Refund(string eventId, string s, long created) => $$"""
        { "id": "{{eventId}}", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "refund.created", "created": {{created}},
          "data": { "object": { "id": "re_{{s}}", "object": "refund", "amount": 1000, "currency": "usd", "status": "succeeded" } } }
        """;
}
