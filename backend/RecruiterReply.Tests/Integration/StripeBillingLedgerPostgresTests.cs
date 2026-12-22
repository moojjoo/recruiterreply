using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RecruiterReply.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RecruiterReply.Data;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;
using Moq;
using Stripe;
using BillingService = RecruiterReply.Services.BillingService;

namespace RecruiterReply.Tests.Integration;

// Runs only with an explicitly provided, disposable PostgreSQL database.
// Never point BILLING_TEST_DATABASE_URL at a shared environment.
[Collection("BillingPostgres")]
public sealed class StripeBillingLedgerPostgresTests
{
    private const string ConnectionVariable = "BILLING_TEST_DATABASE_URL";
    private const string WebhookSecret = "whsec_test_secret";

    [PostgresFact(ConnectionVariable)]
    public async Task ReplayedUpdatePreservesRecoveryAndCannotOverwriteConcurrentCancellation()
    {
        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable(ConnectionVariable)).Options;
        await using var db = new RecruiterReplyDbContext(options);
        await db.Database.MigrateAsync();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new UserEntity
        {
            Id = Guid.NewGuid(), Email = $"{suffix}@example.invalid", StripeCustomerId = $"cus_{suffix}",
            StripeSubscriptionId = $"sub_{suffix}", SubscriptionTier = PlanTiers.Professional,
            SubscriptionStatus = "trialing", IsActive = true
        };
        var control = new UserEntity
        {
            Id = Guid.NewGuid(), Email = $"control-{suffix}@example.invalid", StripeCustomerId = $"cus_control_{suffix}",
            StripeSubscriptionId = $"sub_control_{suffix}", SubscriptionTier = PlanTiers.Professional,
            SubscriptionStatus = "trialing", IsActive = true
        };
        db.Users.AddRange(user, control);
        await db.SaveChangesAsync();

        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
        var failed = Subscription($"evt_{suffix}_failed", suffix, "customer.subscription.updated", "past_due", t0)
            .Replace("price_pro_month", "price_recruiter_month");
        var recovered = Subscription($"evt_{suffix}_active", suffix, "customer.subscription.updated", "active", t0 + 60);
        var deleted = Subscription($"evt_{suffix}_deleted", suffix, "customer.subscription.deleted", "canceled", t0 + 120);
        var current = new Stripe.Subscription
        {
            Id = user.StripeSubscriptionId, CustomerId = user.StripeCustomerId, Status = "past_due",
            Items = new StripeList<SubscriptionItem>
            {
                Data = [new SubscriptionItem { Price = new Price { Id = "price_recruiter_month" } }]
            }
        };
        var stripe = new Mock<IStripeClient>();
        var lookup = stripe.Setup(c => c.RequestAsync<Stripe.Subscription>(
            HttpMethod.Get, It.Is<string>(p => p.EndsWith("/" + current.Id)),
            It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()));
        lookup.ThrowsAsync(new StripeException("rate limited"));
        Task<UserEntity> ReadAsync() => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => DeliverAsync(options, failed, stripe.Object));
            Assert.Equal("trialing", (await ReadAsync()).SubscriptionStatus);

            lookup.ReturnsAsync(current);
            await DeliverAsync(options, failed, stripe.Object);
            Assert.Equal(PlanTiers.RecruiterPro, (await ReadAsync()).SubscriptionTier);
            Assert.Equal("past_due", (await ReadAsync()).SubscriptionStatus);
            current.Status = "active";
            current.Items.Data.Single().Price.Id = "price_pro_month";
            await DeliverAsync(options, recovered, stripe.Object);
            await DeliverAsync(options, failed, stripe.Object);
            Assert.Equal("active", (await ReadAsync()).SubscriptionStatus);
            Assert.Equal(PlanTiers.Professional, (await ReadAsync()).SubscriptionTier);
            var facts = (await new StripeBillingLedger(db).ListAsync(false, DateTimeOffset.UtcNow))
                .Where(f => f.SubscriptionId == current.Id).OrderBy(f => f.OccurredAt).ToList();
            Assert.Equal(["past_due", "active"], facts.Select(f => f.SubscriptionStatus));

            // Deliver a deletion in another scope while the earlier request awaits Stripe.
            lookup.Returns(async () =>
            {
                await DeliverAsync(options, deleted);
                return current;
            });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => DeliverAsync(options, recovered, stripe.Object));
            var canceled = await ReadAsync();
            Assert.Equal(PlanTiers.Free, canceled.SubscriptionTier);
            Assert.Null(canceled.StripeSubscriptionId);
            Assert.NotNull(canceled.SubscriptionCancellationEventId);
            var other = await db.Users.AsNoTracking().SingleAsync(u => u.Id == control.Id);
            Assert.Equal("trialing", other.SubscriptionStatus);
            Assert.Equal(control.StripeSubscriptionId, other.StripeSubscriptionId);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_billing_events WHERE object_id = {current.Id}");
            await db.Users.Where(u => u.Id == user.Id || u.Id == control.Id).ExecuteDeleteAsync();
        }
    }

    [PostgresFact(ConnectionVariable)]
    public async Task DuplicateConcurrentBackfilledAndOutOfOrderDeliveriesReconcileOnce()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);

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

    [PostgresFact(ConnectionVariable)]
    public async Task AiUsageIsRecordedWithPlanAndAggregatedByMonth()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);

        var services = new ServiceCollection();
        services.AddDbContext<RecruiterReplyDbContext>(o => o.UseNpgsql(connection));
        await using var provider = services.BuildServiceProvider();
        await using var db = provider.GetRequiredService<RecruiterReplyDbContext>();
        await db.Database.MigrateAsync();
        var user = new UserEntity
        {
            Id = Guid.NewGuid(), Email = $"{Guid.NewGuid():N}@example.invalid",
            SubscriptionTier = PlanTiers.RecruiterPro, IsActive = true,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var model = $"test-model-{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"AiCost:Prices:{model}:InputUsdPerMillion"] = "1",
            [$"AiCost:Prices:{model}:OutputUsdPerMillion"] = "4",
        }).Build();
        var recorder = new AiUsageRecorder(provider.GetRequiredService<IServiceScopeFactory>(), new AiModelPrices(config),
            NullLogger<AiUsageRecorder>.Instance);

        try
        {
            using (AiUsageAttribution.Begin(user.Id))
            {
                await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => recorder.RecordAsync(model, "GenerateReply", 1000, 250)));
            }
            await recorder.RecordAsync(model, "ExtractRecruiterFacts", 10, 10);

            var monthly = (await new AiCostSource(db).ListMonthlyAsync(DateTimeOffset.UtcNow.AddMinutes(1)))
                .Where(m => m.Plan is PlanTiers.RecruiterPro or "unknown").ToList();
            var pro = Assert.Single(monthly, m => m.Plan == PlanTiers.RecruiterPro && m.Calls >= 3);
            Assert.True(pro.CostMicroUsd >= 3 * (1000 * 1 + 250 * 4));
            Assert.NotNull(await new AiCostSource(db).CoverageStartAsync());
            var stored = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM ai_usage_costs WHERE model = {model} AND user_id = {user.Id} AND cost_micro_usd = 2000")
                .SingleAsync();
            Assert.Equal(3, stored);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM ai_usage_costs WHERE model = {model}");
            await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();
        }
    }

    [PostgresFact(ConnectionVariable)]
    public async Task PaidInvoiceStoresTaxAndFillsStripeFeeOnRedelivery()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);

        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(connection).Options;
        var s = Guid.NewGuid().ToString("N");
        await using var db = new RecruiterReplyDbContext(options);
        await db.Database.MigrateAsync();
        var failing = new Mock<IStripeClient>();
        failing.Setup(c => c.RequestAsync<StripeList<InvoicePayment>>(
                It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StripeException("rate limited"));
        var balance = new BalanceTransaction { Id = $"txn_{s}", Currency = "usd", Fee = 100 };
        var working = new Mock<IStripeClient>();
        working.Setup(c => c.RequestAsync<BalanceTransaction>(
                HttpMethod.Get, It.Is<string>(p => p.EndsWith("/" + balance.Id)), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(balance);
        working.Setup(c => c.RequestAsync<StripeList<InvoicePayment>>(
                HttpMethod.Get, It.Is<string>(p => p.Contains("invoice_payments")), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeList<InvoicePayment>
            {
                Data = [new InvoicePayment
                {
                    Id = $"inpay_{s}",
                    Payment = new InvoicePaymentPayment
                    {
                        PaymentIntent = new PaymentIntent { LatestCharge = new Charge { BalanceTransactionId = balance.Id } }
                    }
                }],
            });
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
        var taxed = InvoicePaid($"evt_{s}_a", s, t0).Replace("\"currency\": \"usd\",", "\"currency\": \"usd\", \"total_taxes\": [{ \"amount\": 150 }],");

        try
        {
            await DeliverAsync(options, taxed, failing.Object);
            var first = Assert.Single(await RowsAsync(db, s));
            Assert.Null(first.FeeMinor);
            Assert.Equal(150, first.TaxMinor);

            await DeliverAsync(options, taxed, working.Object);
            var enriched = Assert.Single(await RowsAsync(db, s));
            Assert.Equal(100, enriched.FeeMinor);
            Assert.Equal(150, enriched.TaxMinor);

            // A second event for the same invoice must not overwrite known values or add revenue.
            balance.Fee = 200;
            await DeliverAsync(options, taxed.Replace($"evt_{s}_a", $"evt_{s}_b").Replace("150 }", "300 }"), working.Object);
            var retained = Assert.Single(await RowsAsync(db, s));
            Assert.Equal(enriched, retained);
            var invoiceId = $"in_{s}";
            var paid = await db.Database.SqlQuery<long>(
                $"SELECT amount_paid AS \"Value\" FROM stripe_paid_invoices WHERE stripe_invoice_id = {invoiceId}").SingleAsync();
            Assert.Equal(2400, paid);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_billing_events WHERE object_id LIKE {"%" + s}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_paid_invoices WHERE stripe_invoice_id = {"in_" + s}");
        }
    }

    private static async Task<List<StripeBillingFact>> RowsAsync(RecruiterReplyDbContext db, string s) =>
        (await new StripeBillingLedger(db).ListAsync(false, DateTimeOffset.UtcNow.AddMinutes(1)))
            .Where(f => f.ObjectId == "in_" + s).ToList();

    private static async Task DeliverAsync(DbContextOptions<RecruiterReplyDbContext> options, string payload, IStripeClient? stripeClient = null)
    {
        await using var db = new RecruiterReplyDbContext(options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Stripe:WebhookSecret"] = WebhookSecret,
                ["Stripe:PriceId:Professional"] = "price_pro_month",
                ["Stripe:PriceId:RecruiterPro"] = "price_recruiter_month",
            }).Build();
        var sut = new BillingService(new UserRepository(db), configuration, NullLogger<BillingService>.Instance,
            stripeClient, dbContext: db, billingLedger: new StripeBillingLedger(db));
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
