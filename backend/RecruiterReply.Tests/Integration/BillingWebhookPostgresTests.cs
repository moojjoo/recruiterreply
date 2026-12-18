using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Integration;

// Runs only with an explicitly provided, disposable PostgreSQL database.
// Never point BILLING_TEST_DATABASE_URL at a shared environment.
[Collection("BillingPostgres")]
public sealed class BillingWebhookPostgresTests
{
    private const string ConnectionVariable = "BILLING_TEST_DATABASE_URL";
    private const string WebhookSecret = "whsec_test_secret";

    [PostgresFact(ConnectionVariable)]
    public async Task DuplicateAndConcurrentDeliveriesAreCountedOnce()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);

        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(connection).Options;
        var suffix = Guid.NewGuid().ToString("N");
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = $"{suffix}@example.invalid",
            StripeCustomerId = $"cus_{suffix}",
            StripeSubscriptionId = $"sub_{suffix}",
            SubscriptionTier = PlanTiers.Professional,
            SubscriptionStatus = "active",
            IsActive = true,
        };
        await using var db = new RecruiterReplyDbContext(options);
        await db.Database.MigrateAsync();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        try
        {
            // Two different events for one invoice, delivered concurrently and then again.
            var invoiceEvents = Enumerable.Range(0, 8).Select(i => InvoicePaid($"evt_{suffix}_{i % 2}", suffix)).ToList();
            await Task.WhenAll(invoiceEvents.Select(payload => DeliverAsync(options, payload)));
            await DeliverAsync(options, invoiceEvents[0]);
            var invoiceCount = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM stripe_paid_invoices WHERE stripe_invoice_id = {"in_" + suffix}")
                .SingleAsync();
            Assert.Equal(1, invoiceCount);

            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DeliverAsync(options, SubscriptionDeleted(suffix))));
            var canceled = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            Assert.Equal(PlanTiers.Free, canceled.SubscriptionTier);
            var eventId = Assert.NotNull(canceled.SubscriptionCancellationEventId);

            // Many tabs or devices ask at once; exactly one may count the cancellation.
            Assert.False(await ClaimAsync(options, Guid.NewGuid(), eventId));
            Assert.False(await ClaimAsync(options, user.Id, Guid.NewGuid()));
            var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ClaimAsync(options, user.Id, eventId)));
            Assert.Single(claims, claimed => claimed);

            await DeliverAsync(options, SubscriptionDeleted(suffix));
            var afterResend = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            Assert.Null(afterResend.SubscriptionCancellationEventId);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM stripe_paid_invoices WHERE stripe_invoice_id = {"in_" + suffix}");
            await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();
        }
    }

    private static async Task<bool> ClaimAsync(DbContextOptions<RecruiterReplyDbContext> options, Guid userId, Guid eventId)
    {
        await using var db = new RecruiterReplyDbContext(options);
        return await new UserRepository(db).TryClaimCancellationEventAsync(userId, eventId);
    }

    private static async Task DeliverAsync(DbContextOptions<RecruiterReplyDbContext> options, string payload)
    {
        await using var db = new RecruiterReplyDbContext(options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Stripe:WebhookSecret"] = WebhookSecret }).Build();
        var sut = new BillingService(new UserRepository(db), configuration, NullLogger<BillingService>.Instance, dbContext: db);
        await sut.HandleWebhookAsync(payload, StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret));
    }

    private static string InvoicePaid(string eventId, string suffix) => $$"""
        {
          "id": "{{eventId}}", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "invoice.paid",
          "data": { "object": {
            "id": "in_{{suffix}}", "object": "invoice", "customer": "cus_{{suffix}}", "status": "paid",
            "amount_paid": 2400, "currency": "usd",
            "parent": { "type": "subscription_details", "subscription_details": { "subscription": "sub_{{suffix}}" } } } }
        }
        """;

    private static string SubscriptionDeleted(string suffix) => $$"""
        {
          "id": "evt_{{suffix}}_deleted", "object": "event", "request": null, "api_version": "2025-04-30.basil",
          "type": "customer.subscription.deleted",
          "data": { "object": { "id": "sub_{{suffix}}", "object": "subscription", "customer": "cus_{{suffix}}", "status": "canceled" } }
        }
        """;
}
