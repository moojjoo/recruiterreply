using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using Stripe;
using System.Security.Cryptography;
using System.Text;

namespace RecruiterReply.Services;

public class BillingService : IBillingService
{
    private const int TrialPeriodDays = 7;

    private readonly IUserRepository _userRepository;
    private readonly IConfiguration _configuration;
    private readonly ILogger<BillingService> _logger;
    private readonly IStripeClient? _stripeClient;
    private readonly RecruiterReplyDbContext? _dbContext;
    private readonly IStripeBillingLedger? _billingLedger;

    public BillingService(IUserRepository userRepository, IConfiguration configuration, ILogger<BillingService> logger, IStripeClient? stripeClient = null, RecruiterReplyDbContext? dbContext = null, IStripeBillingLedger? billingLedger = null)
    {
        _userRepository = userRepository;
        _configuration = configuration;
        _logger = logger;
        _stripeClient = stripeClient;
        _dbContext = dbContext;
        _billingLedger = billingLedger;
    }

    public async Task<string> CreateCheckoutSessionAsync(Guid userId, string tier, string interval = BillingIntervals.Month, CancellationToken cancellationToken = default)
    {
        if (tier != PlanTiers.Professional && tier != PlanTiers.RecruiterPro)
        {
            throw new ArgumentException("Invalid subscription tier.");
        }
        ValidateInterval(interval);

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("User not found.");

        if (user.SubscriptionTier != PlanTiers.Free && !string.IsNullOrWhiteSpace(user.StripeSubscriptionId))
        {
            throw new InvalidOperationException("An active subscription already exists. Use the supported upgrade or billing-management flow.");
        }

        return await CreateCheckoutSessionForUserAsync(user, tier, interval, cancellationToken);
    }

    public async Task<string?> UpgradeToRecruiterProAsync(Guid userId, string interval = BillingIntervals.Month, CancellationToken cancellationToken = default)
    {
        ValidateInterval(interval);
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("User not found.");

        if (user.SubscriptionTier != PlanTiers.Professional)
        {
            throw new InvalidOperationException("Only Professional subscriptions can be upgraded to Recruiter Pro.");
        }

        if (string.IsNullOrWhiteSpace(user.StripeSubscriptionId))
        {
            _logger.LogWarning(
                "Professional subscription is missing its Stripe subscription reference; starting a Recruiter Pro checkout");
            return await CreateCheckoutSessionForUserAsync(user, PlanTiers.RecruiterPro, interval, cancellationToken);
        }

        var subscriptionService = _stripeClient is null ? new SubscriptionService() : new SubscriptionService(_stripeClient);
        var subscription = await subscriptionService.GetAsync(user.StripeSubscriptionId, cancellationToken: cancellationToken);
        var item = subscription.Items?.Data?.FirstOrDefault();
        if (item is null || string.IsNullOrWhiteSpace(item.Id))
        {
            throw new InvalidOperationException("The subscription does not contain an upgradeable item.");
        }

        if (subscription.Status is not ("active" or "trialing" or "past_due"))
        {
            throw new InvalidOperationException("This subscription cannot be upgraded in its current state.");
        }

        await subscriptionService.UpdateAsync(subscription.Id, new SubscriptionUpdateOptions
        {
            Items = [new SubscriptionItemOptions { Id = item.Id, Price = GetPriceId(PlanTiers.RecruiterPro, interval) }],
            ProrationBehavior = "always_invoice",
            CancelAtPeriodEnd = false,
            AutomaticTax = new SubscriptionAutomaticTaxOptions { Enabled = true },
        }, cancellationToken: cancellationToken);

        return null;
    }

    private async Task<string> CreateCheckoutSessionForUserAsync(
        RecruiterReply.Entities.UserEntity user,
        string tier,
        string interval,
        CancellationToken cancellationToken)
    {
        await EnsureStripeCustomerAsync(user, cancellationToken);

        var frontendBaseUrl = GetFrontendBaseUrl();
        var sessionService = _stripeClient is null
            ? new Stripe.Checkout.SessionService()
            : new Stripe.Checkout.SessionService(_stripeClient);
        var session = await sessionService.CreateAsync(new Stripe.Checkout.SessionCreateOptions
        {
            Mode = "subscription",
            PaymentMethodCollection = "always",
            AutomaticTax = new Stripe.Checkout.SessionAutomaticTaxOptions { Enabled = true },
            BillingAddressCollection = "required",
            CustomerUpdate = new Stripe.Checkout.SessionCustomerUpdateOptions { Address = "auto" },
            Customer = user.StripeCustomerId,
            ClientReferenceId = user.Id.ToString(),
            LineItems =
            [
                new() { Price = GetPriceId(tier, interval), Quantity = 1 },
            ],
            SubscriptionData = new Stripe.Checkout.SessionSubscriptionDataOptions
            {
                TrialPeriodDays = TrialPeriodDays,
                TrialSettings = new Stripe.Checkout.SessionSubscriptionDataTrialSettingsOptions
                {
                    EndBehavior = new Stripe.Checkout.SessionSubscriptionDataTrialSettingsEndBehaviorOptions
                    {
                        MissingPaymentMethod = "cancel",
                    },
                },
            },
            SuccessUrl = $"{frontendBaseUrl}/dashboard?checkout=success",
            CancelUrl = $"{frontendBaseUrl}/pricing?checkout=cancelled",
            Metadata = new Dictionary<string, string> { ["userId"] = user.Id.ToString(), ["tier"] = tier },
        }, cancellationToken: cancellationToken);

        if (string.IsNullOrWhiteSpace(session.Url))
        {
            throw new InvalidOperationException("Stripe did not return a checkout URL.");
        }

        return session.Url;
    }

    private async Task EnsureStripeCustomerAsync(
        RecruiterReply.Entities.UserEntity user,
        CancellationToken cancellationToken)
    {
        var customerService = _stripeClient is null ? new CustomerService() : new CustomerService(_stripeClient);

        if (!string.IsNullOrWhiteSpace(user.StripeCustomerId))
        {
            try
            {
                var existingCustomer = await customerService.GetAsync(
                    user.StripeCustomerId,
                    cancellationToken: cancellationToken);
                if (existingCustomer is not null)
                {
                    return;
                }
            }
            catch (StripeException ex) when (IsMissingStripeResource(ex))
            {
                _logger.LogWarning(
                    "Stored Stripe customer is unavailable in the configured Stripe environment; creating a replacement customer");
            }

            user.StripeCustomerId = null;
        }

        var customer = await customerService.CreateAsync(new CustomerCreateOptions
        {
            Email = user.Email,
            Metadata = new Dictionary<string, string> { ["userId"] = user.Id.ToString() },
        }, cancellationToken: cancellationToken);

        if (string.IsNullOrWhiteSpace(customer.Id))
        {
            throw new InvalidOperationException("Stripe did not return a customer reference.");
        }

        user.StripeCustomerId = customer.Id;
        await _userRepository.UpdateAsync(user, cancellationToken);
    }

    private static bool IsMissingStripeResource(StripeException exception) =>
        string.Equals(exception.StripeError?.Code, "resource_missing", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("No such customer", StringComparison.OrdinalIgnoreCase);

    public async Task<BillingPlanCatalogResponse> GetPlanCatalogAsync(CancellationToken cancellationToken = default)
    {
        var priceService = _stripeClient is null ? new PriceService() : new PriceService(_stripeClient);
        var plans = new List<BillingPlanResponse>();
        foreach (var (tier, interval) in new[]
        {
            (PlanTiers.Professional, BillingIntervals.Month),
            (PlanTiers.Professional, BillingIntervals.Year),
            (PlanTiers.RecruiterPro, BillingIntervals.Month),
            (PlanTiers.RecruiterPro, BillingIntervals.Year),
        })
        {
            var priceId = TryGetPriceId(tier, interval);
            if (priceId is null) continue;
            var price = await priceService.GetAsync(priceId, cancellationToken: cancellationToken);
            plans.Add(new BillingPlanResponse
            {
                Tier = tier,
                Interval = interval,
                UnitAmount = price.UnitAmount,
                Currency = price.Currency ?? "usd",
                IntervalCount = price.Recurring?.IntervalCount,
                TrialPeriodDays = TrialPeriodDays,
            });
        }

        return new BillingPlanCatalogResponse { Plans = plans };
    }

    public async Task<string> CreatePortalSessionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("User not found.");

        if (string.IsNullOrWhiteSpace(user.StripeCustomerId))
        {
            throw new InvalidOperationException("No billing account found. Subscribe to a plan first.");
        }

        var portalService = _stripeClient is null ? new Stripe.BillingPortal.SessionService() : new Stripe.BillingPortal.SessionService(_stripeClient);
        var session = await portalService.CreateAsync(new Stripe.BillingPortal.SessionCreateOptions
        {
            Customer = user.StripeCustomerId,
            ReturnUrl = $"{GetFrontendBaseUrl()}/profile",
        }, cancellationToken: cancellationToken);

        return session.Url;
    }

    public async Task CancelSubscriptionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("User not found.");

        if (string.IsNullOrWhiteSpace(user.StripeSubscriptionId))
        {
            throw new InvalidOperationException("No active subscription found.");
        }

        if (user.SubscriptionCancelAtPeriodEnd)
        {
            return;
        }

        var subscriptionService = _stripeClient is null
            ? new SubscriptionService()
            : new SubscriptionService(_stripeClient);
        var subscription = await subscriptionService.UpdateAsync(
            user.StripeSubscriptionId,
            new SubscriptionUpdateOptions { CancelAtPeriodEnd = true },
            cancellationToken: cancellationToken);

        user.SubscriptionStatus = subscription.Status;
        user.SubscriptionCurrentPeriodEnd = GetCurrentPeriodEnd(subscription);
        user.SubscriptionCancelAtPeriodEnd = subscription.CancelAtPeriodEnd;
        await _userRepository.UpdateAsync(user, cancellationToken);
    }

    public async Task HandleWebhookAsync(string json, string stripeSignatureHeader, CancellationToken cancellationToken = default)
    {
        var webhookSecret = _configuration["Stripe:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(webhookSecret))
        {
            throw new InvalidOperationException("Stripe webhook secret is not configured.");
        }

        var stripeEvent = EventUtility.ConstructEvent(json, stripeSignatureHeader, webhookSecret);
        EnsureEventMatchesConfiguredMode(stripeEvent);

        switch (stripeEvent.Type)
        {
            case "invoice.paid":
                await HandleInvoicePaidAsync(stripeEvent, cancellationToken);
                break;
            case "checkout.session.completed":
                await HandleCheckoutSessionCompletedAsync(stripeEvent, cancellationToken);
                break;
            case "customer.subscription.updated":
                await HandleSubscriptionUpdatedAsync(stripeEvent, cancellationToken);
                break;
            case "customer.subscription.deleted":
                await HandleSubscriptionDeletedAsync(stripeEvent, cancellationToken);
                break;
            case "customer.subscription.created":
            case "invoice.payment_failed":
            case "refund.created":
                // Revenue reconciliation only; these events never change entitlements.
                break;
            default:
                _logger.LogInformation("Unhandled Stripe webhook event type {EventType}", stripeEvent.Type);
                return;
        }

        await RecordBillingFactAsync(stripeEvent, cancellationToken);
    }

    /// <summary>
    /// Records the reconciliation fact after the entitlement change succeeds, so a failed delivery
    /// that Stripe retries is still recorded exactly once.
    /// </summary>
    private async Task RecordBillingFactAsync(Event stripeEvent, CancellationToken cancellationToken)
    {
        if (_billingLedger is null) return;
        var fact = StripeBillingFactMapper.FromEvent(stripeEvent, ResolveTierFromPriceId);
        if (fact is null) return;
        fact = await EnrichFactAsync(fact, (stripeEvent.Data.Object as Refund)?.PaymentIntentId, cancellationToken);
        if (!await _billingLedger.RecordAsync(fact, cancellationToken))
        {
            _logger.LogInformation("Stripe billing fact already recorded for event type {EventType}", stripeEvent.Type);
            await _billingLedger.EnrichAsync(fact.FactType, fact.ObjectId, fact.FeeMinor, fact.TaxMinor, fact.SubscriptionId, cancellationToken);
        }
    }

    /// <summary>
    /// Adds the Stripe processing fee to a paid invoice and the subscription to a refund. A lookup
    /// failure leaves the value unknown, so reports warn instead of understating cost.
    /// </summary>
    private async Task<StripeBillingFact> EnrichFactAsync(StripeBillingFact fact, string? refundPaymentIntentId, CancellationToken cancellationToken)
    {
        try
        {
            if (fact.FactType == StripeBillingFactTypes.InvoicePaid && fact.FeeMinor is null)
                return fact with { FeeMinor = await GetInvoiceFeeAsync(fact.ObjectId, fact.Currency, cancellationToken) };
            if (fact.FactType == StripeBillingFactTypes.Refund && fact.SubscriptionId is null && !string.IsNullOrWhiteSpace(refundPaymentIntentId))
                return fact with { SubscriptionId = await GetSubscriptionForPaymentIntentAsync(refundPaymentIntentId, cancellationToken) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Stripe billing enrichment failed for {FactType}: {Reason}", fact.FactType, ex.GetType().Name);
        }
        return fact;
    }

    private async Task<long?> GetInvoiceFeeAsync(string invoiceId, string? currency, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(currency)) return null;
        var service = _stripeClient is null ? new InvoicePaymentService() : new InvoicePaymentService(_stripeClient);
        var balances = _stripeClient is null ? new BalanceTransactionService() : new BalanceTransactionService(_stripeClient);
        var seenPayments = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        long total = 0;
        while (true)
        {
            var payments = await service.ListAsync(new InvoicePaymentListOptions
            {
                Invoice = invoiceId,
                Status = "paid",
                Limit = 100,
                StartingAfter = cursor,
                // Stripe limits list expansions to four levels, including "data".
                Expand = ["data.payment.payment_intent.latest_charge", "data.payment.charge.balance_transaction"],
            }, cancellationToken: cancellationToken);
            if (payments?.Data is not { Count: > 0 }) return null;

            foreach (var payment in payments.Data)
            {
                if (string.IsNullOrWhiteSpace(payment.Id) || !seenPayments.Add(payment.Id)) return null;
                var charge = payment.Payment?.Charge ?? payment.Payment?.PaymentIntent?.LatestCharge;
                var balance = charge?.BalanceTransaction;
                if (balance is null)
                {
                    var id = charge?.BalanceTransactionId;
                    if (id is null || !id.StartsWith("txn_", StringComparison.Ordinal) || id.Length == 4
                        || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
                    balance = await balances.GetAsync(id, cancellationToken: cancellationToken);
                    if (balance?.Id != id) return null;
                }

                // The SDK's non-nullable Fee defaults to zero even if a response omits it.
                if (balance.RawJObject is { } raw && raw["fee"]?.Type != Newtonsoft.Json.Linq.JTokenType.Integer)
                    return null;
                // The report groups fees by invoice currency. Stripe may settle in another currency.
                if (balance.Fee < 0 || !string.Equals(balance.Currency, currency, StringComparison.OrdinalIgnoreCase))
                    return null;
                total = checked(total + balance.Fee);
            }

            if (!payments.HasMore) return total;
            cursor = payments.Data[^1].Id;
            if (string.IsNullOrWhiteSpace(cursor)) return null;
        }
    }

    private async Task<string?> GetSubscriptionForPaymentIntentAsync(string paymentIntentId, CancellationToken cancellationToken)
    {
        var service = _stripeClient is null ? new InvoicePaymentService() : new InvoicePaymentService(_stripeClient);
        var payments = await service.ListAsync(new InvoicePaymentListOptions
        {
            Payment = new InvoicePaymentPaymentOptions { Type = "payment_intent", PaymentIntent = paymentIntentId },
            Expand = ["data.invoice"],
        }, cancellationToken: cancellationToken);
        return payments?.Data?.Select(p => p.Invoice?.Parent?.SubscriptionDetails?.SubscriptionId)
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
    }

    /// <summary>Stripe mode the configured secret key belongs to, or null when unknown.</summary>
    public bool? ConfiguredLivemode() => ExpectsLivemode(_configuration["Stripe:SecretKey"]);

    private static bool? ExpectsLivemode(string? key) => key switch
    {
        not null when key.StartsWith("sk_live_", StringComparison.Ordinal) || key.StartsWith("rk_live_", StringComparison.Ordinal) => true,
        not null when key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal) => false,
        _ => null,
    };

    /// <summary>
    /// Records the current state of every subscription, and every paid subscription invoice and refund,
    /// from the configured Stripe mode. Safe to repeat: money movements are unique by Stripe object.
    /// </summary>
    public async Task<StripeBackfillResult> BackfillBillingLedgerAsync(CancellationToken cancellationToken = default)
    {
        if (_billingLedger is null)
            throw new InvalidOperationException("The billing ledger is not configured.");
        var livemode = ConfiguredLivemode()
            ?? throw new InvalidOperationException("The Stripe mode is not configured.");

        var now = TimeProvider.System.GetUtcNow();
        var snapshotId = now.ToUnixTimeSeconds();
        int subscriptions = 0, invoices = 0, refunds = 0;

        var subscriptionService = _stripeClient is null ? new SubscriptionService() : new SubscriptionService(_stripeClient);
        await foreach (var subscription in subscriptionService.ListAutoPagingAsync(
            new SubscriptionListOptions { Status = "all", Limit = 100 }, cancellationToken: cancellationToken))
        {
            var fact = StripeBillingFactMapper.FromSubscription(subscription, $"backfill:{subscription.Id}:{snapshotId}",
                "backfill.subscription", livemode, now, ResolveTierFromPriceId);
            if (fact is not null && await _billingLedger.RecordAsync(fact, cancellationToken)) subscriptions++;
        }

        var invoiceService = _stripeClient is null ? new InvoiceService() : new InvoiceService(_stripeClient);
        await foreach (var invoice in invoiceService.ListAutoPagingAsync(
            new InvoiceListOptions { Status = "paid", Limit = 100 }, cancellationToken: cancellationToken))
        {
            var subscriptionId = invoice.Parent?.SubscriptionDetails?.SubscriptionId;
            if (!PaidInvoiceRules.IsEligible(invoice.Id, invoice.Status, invoice.AmountPaid, invoice.Currency, subscriptionId is not null))
                continue;
            var paidAt = invoice.StatusTransitions?.PaidAt ?? invoice.Created;
            var fact = await EnrichFactAsync(new StripeBillingFact($"backfill:{invoice.Id}", "backfill.invoice", livemode,
                new DateTimeOffset(DateTime.SpecifyKind(paidAt, DateTimeKind.Utc)), StripeBillingFactTypes.InvoicePaid, invoice.Id,
                SubscriptionId: subscriptionId, Currency: invoice.Currency.ToLowerInvariant(), AmountMinor: invoice.AmountPaid,
                TaxMinor: StripeBillingFactMapper.InvoiceTax(invoice)), null, cancellationToken);
            if (await _billingLedger.RecordAsync(fact, cancellationToken)) invoices++;
            else await _billingLedger.EnrichAsync(fact.FactType, fact.ObjectId, fact.FeeMinor, fact.TaxMinor, fact.SubscriptionId, cancellationToken);
        }

        var refundService = _stripeClient is null ? new RefundService() : new RefundService(_stripeClient);
        await foreach (var refund in refundService.ListAutoPagingAsync(
            new RefundListOptions { Limit = 100 }, cancellationToken: cancellationToken))
        {
            if (refund.Amount <= 0 || string.IsNullOrWhiteSpace(refund.Currency) || refund.Status is "failed" or "canceled")
                continue;
            var fact = await EnrichFactAsync(new StripeBillingFact($"backfill:{refund.Id}", "backfill.refund", livemode,
                new DateTimeOffset(DateTime.SpecifyKind(refund.Created, DateTimeKind.Utc)), StripeBillingFactTypes.Refund, refund.Id,
                Currency: refund.Currency.ToLowerInvariant(), AmountMinor: refund.Amount), refund.PaymentIntentId, cancellationToken);
            if (await _billingLedger.RecordAsync(fact, cancellationToken)) refunds++;
            else await _billingLedger.EnrichAsync(fact.FactType, fact.ObjectId, fact.FeeMinor, fact.TaxMinor, fact.SubscriptionId, cancellationToken);
        }

        return new StripeBackfillResult(subscriptions, invoices, refunds);
    }

    /// <summary>
    /// A valid signature does not prove the event came from the Stripe mode this environment uses,
    /// so a test-mode event must never change live billing state, or the reverse.
    /// </summary>
    private void EnsureEventMatchesConfiguredMode(Event stripeEvent)
    {
        var expectsLive = ExpectsLivemode(_configuration["Stripe:SecretKey"]);
        if (expectsLive is not null && stripeEvent.Livemode != expectsLive)
        {
            throw new StripeException("The webhook event mode does not match the configured Stripe environment.");
        }
    }

    private async Task HandleInvoicePaidAsync(Event stripeEvent, CancellationToken cancellationToken)
    {
        if (stripeEvent.Data.Object is not Invoice invoice) return;

        // Stripe API 2025-04-30.basil puts subscription details under invoice.parent.
        // Trial invoices and one-off invoices are excluded from paid conversions.
        if (!PaidInvoiceRules.IsEligible(invoice.Id, invoice.Status, invoice.AmountPaid,
            invoice.Currency, invoice.Parent?.SubscriptionDetails is not null))
            return;

        if (string.IsNullOrWhiteSpace(invoice.CustomerId))
        {
            _logger.LogWarning("Paid invoice missing customer; cannot record payment");
            return;
        }

        if (_dbContext is null)
            throw new InvalidOperationException("Database context is required for paid invoice persistence.");

        // Unique invoice ID provides atomic idempotency across concurrent webhook retries.
        // Do not log customer identifiers or send them to GA4.
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stripe_paid_invoices
                (id, stripe_invoice_id, stripe_event_id, stripe_customer_id,
                 amount_paid, currency, paid_at)
            VALUES
                ({Guid.NewGuid()}, {invoice.Id}, {stripeEvent.Id}, {invoice.CustomerId},
                 {invoice.AmountPaid}, {invoice.Currency}, {TimeProvider.System.GetUtcNow().UtcDateTime})
            ON CONFLICT (stripe_invoice_id) DO NOTHING
            """, cancellationToken);
    }

    private async Task HandleCheckoutSessionCompletedAsync(Event stripeEvent, CancellationToken cancellationToken)
    {
        if (stripeEvent.Data.Object is not Stripe.Checkout.Session session)
        {
            return;
        }

        if (!Guid.TryParse(session.ClientReferenceId, out var userId))
        {
            _logger.LogWarning("Stripe checkout.session.completed missing a valid client_reference_id");
            return;
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            _logger.LogWarning("Stripe checkout.session.completed for unknown user {UserId}", userId);
            return;
        }

        // A signed Checkout session describes the original purchase, not necessarily today's subscription.
        if (string.IsNullOrWhiteSpace(session.CustomerId)
            || (!string.IsNullOrWhiteSpace(user.StripeCustomerId) && user.StripeCustomerId != session.CustomerId)
            || (!string.IsNullOrWhiteSpace(user.StripeSubscriptionId) && user.StripeSubscriptionId != session.SubscriptionId))
        {
            _logger.LogWarning("Ignored a Stripe checkout with mismatched billing references");
            return;
        }

        if (string.IsNullOrWhiteSpace(user.StripeCustomerId)
            && await _userRepository.GetByStripeCustomerIdAsync(session.CustomerId, cancellationToken) is { } owner
            && owner.Id != user.Id)
        {
            _logger.LogWarning("Ignored a Stripe checkout for a different account");
            return;
        }

        Subscription? subscription = null;
        if (!string.IsNullOrWhiteSpace(session.SubscriptionId))
        {
            subscription = await GetCurrentSubscriptionAsync(session.SubscriptionId, cancellationToken);
            if (subscription.Id != session.SubscriptionId || subscription.CustomerId != session.CustomerId)
            {
                _logger.LogWarning("Ignored a Stripe checkout that does not match its current subscription");
                return;
            }
            if (IsEnded(subscription))
            {
                // A late or resent checkout event must not restore access after the subscription ended.
                _logger.LogInformation("Ignored a Stripe checkout event for a subscription that already ended");
                return;
            }
        }

        var priceId = subscription?.Items?.Data?.FirstOrDefault()?.Price?.Id;
        var tier = ResolveTierFromPriceId(priceId);
        if (tier is null)
        {
            // Only a first Checkout without price data may use legacy metadata. Never override an
            // existing entitlement or guess a plan for an unrecognized price.
            if (!string.IsNullOrWhiteSpace(priceId) || user.SubscriptionTier != PlanTiers.Free
                || !string.IsNullOrWhiteSpace(user.StripeSubscriptionId) || user.SubscriptionStatus is not null
                || session.Metadata is null || !session.Metadata.TryGetValue("tier", out tier)
                || tier is not (PlanTiers.Professional or PlanTiers.RecruiterPro))
            {
                _logger.LogWarning("Ignored a Stripe checkout without a recognized current plan");
                return;
            }
        }

        user.StripeCustomerId = session.CustomerId;
        user.StripeSubscriptionId = session.SubscriptionId;
        user.SubscriptionTier = tier;
        user.SubscriptionCancellationEventId = null;

        if (subscription is not null)
        {
            user.SubscriptionStatus = subscription.Status;
            user.SubscriptionCurrentPeriodEnd = GetCurrentPeriodEnd(subscription);
            user.SubscriptionCancelAtPeriodEnd = subscription.CancelAtPeriodEnd;
        }

        await _userRepository.UpdateAsync(user, cancellationToken);
    }

    private async Task HandleSubscriptionUpdatedAsync(Event stripeEvent, CancellationToken cancellationToken)
    {
        if (stripeEvent.Data.Object is not Subscription snapshot
            || string.IsNullOrWhiteSpace(snapshot.CustomerId) || string.IsNullOrWhiteSpace(snapshot.Id))
        {
            return;
        }

        var user = await _userRepository.GetByStripeCustomerIdAsync(snapshot.CustomerId, cancellationToken);
        if (user is null || user.StripeCustomerId != snapshot.CustomerId
            || (!string.IsNullOrWhiteSpace(user.StripeSubscriptionId) && user.StripeSubscriptionId != snapshot.Id))
        {
            return;
        }

        // A retry can predate a recovery or plan change even on the same subscription.
        // Keep the original event for the ledger, but only apply Stripe's current state.
        Subscription current;
        try
        {
            current = await GetCurrentSubscriptionAsync(snapshot.Id, cancellationToken);
        }
        catch (StripeException ex)
        {
            // The controller reserves StripeException for rejected webhook signatures (400).
            throw new InvalidOperationException("Could not refresh the Stripe subscription.", ex);
        }

        if (current is null || current.Id != snapshot.Id || current.CustomerId != snapshot.CustomerId
            || current.Livemode != stripeEvent.Livemode || string.IsNullOrWhiteSpace(current.Status))
        {
            throw new InvalidOperationException("Stripe returned an inconsistent subscription.");
        }

        // A deletion event owns the transition to Free. Never reattach an ended subscription.
        if (IsEnded(current) || current.Status == "incomplete")
        {
            return;
        }

        var tier = ResolveTierFromPriceId(current.Items?.Data?.FirstOrDefault()?.Price?.Id);
        if (user.StripeSubscriptionId != current.Id &&
            (tier is null || current.Status is not ("active" or "trialing" or "past_due")))
        {
            return;
        }

        user.StripeSubscriptionId = current.Id;
        user.SubscriptionStatus = current.Status;
        user.SubscriptionCurrentPeriodEnd = GetCurrentPeriodEnd(current);
        user.SubscriptionCancelAtPeriodEnd = current.CancelAtPeriodEnd;
        user.SubscriptionTier = tier ?? user.SubscriptionTier;
        user.SubscriptionCancellationEventId = null;
        await _userRepository.UpdateSubscriptionAsync(user, cancellationToken);
    }

    // Since API version 2025-03-31.basil, billing periods live on subscription items.
    private static DateTime? GetCurrentPeriodEnd(Subscription subscription) =>
        subscription.Items?.Data?.FirstOrDefault()?.CurrentPeriodEnd;

    private Task<Subscription> GetCurrentSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        var subscriptionService = _stripeClient is null ? new SubscriptionService() : new SubscriptionService(_stripeClient);
        return subscriptionService.GetAsync(subscriptionId, cancellationToken: cancellationToken);
    }

    private static bool IsEnded(Subscription subscription) =>
        subscription.Status is "canceled" or "incomplete_expired";

    private async Task HandleSubscriptionDeletedAsync(Event stripeEvent, CancellationToken cancellationToken)
    {
        if (stripeEvent.Data.Object is not Subscription subscription)
        {
            return;
        }

        var user = await _userRepository.GetByStripeCustomerIdAsync(subscription.CustomerId, cancellationToken);
        if (user is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(user.StripeSubscriptionId) && user.StripeSubscriptionId != subscription.Id)
        {
            // A late deletion of an old subscription must not end the customer's current one.
            _logger.LogInformation("Ignored a Stripe deletion for a subscription that is not the current one");
            return;
        }

        // Only a change from a plan to no plan is a cancellation. Retries find the account already free.
        var wasActive = user.SubscriptionTier != PlanTiers.Free || user.StripeSubscriptionId == subscription.Id;
        user.SubscriptionTier = PlanTiers.Free;
        user.SubscriptionStatus = "canceled";
        user.StripeSubscriptionId = null;
        user.SubscriptionCurrentPeriodEnd = null;
        user.SubscriptionCancelAtPeriodEnd = false;
        if (wasActive)
        {
            user.SubscriptionCancellationEventId = ToOpaqueEventId(stripeEvent.Id);
        }

        await _userRepository.UpdateAsync(user, cancellationToken);
    }

    public Task<bool> ClaimCancellationEventAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default) =>
        _userRepository.TryClaimCancellationEventAsync(userId, eventId, cancellationToken);

    private static Guid ToOpaqueEventId(string eventId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(eventId));
        return new Guid(bytes[..16]);
    }

    private string? ResolveTierFromPriceId(string? priceId)
    {
        if (string.IsNullOrWhiteSpace(priceId))
        {
            return null;
        }

        foreach (var tier in new[] { PlanTiers.Professional, PlanTiers.RecruiterPro })
        {
            foreach (var interval in new[] { BillingIntervals.Month, BillingIntervals.Year })
            {
                if (priceId == TryGetPriceId(tier, interval))
                {
                    return tier;
                }
            }
        }

        return null;
    }

    private string GetPriceId(string tier, string interval = BillingIntervals.Month)
    {
        return TryGetPriceId(tier, interval)
            ?? throw new InvalidOperationException($"Stripe price is not configured for tier '{tier}' and interval '{interval}'.");
    }

    private string? TryGetPriceId(string tier, string interval)
    {
        var plan = tier == PlanTiers.RecruiterPro ? "RecruiterPro" : "Professional";
        var key = interval == BillingIntervals.Month
            ? $"Stripe:PriceId:{plan}"
            : $"Stripe:PriceId:{plan}:{char.ToUpperInvariant(interval[0])}{interval[1..]}";
        var priceId = _configuration[key];
        if (interval == BillingIntervals.Month && string.IsNullOrWhiteSpace(priceId))
        {
            priceId = _configuration[$"Stripe:PriceId:{plan}:Monthly"];
        }
        return string.IsNullOrWhiteSpace(priceId) ? null : priceId;
    }

    private static void ValidateInterval(string interval)
    {
        if (!BillingIntervals.IsSupported(interval))
        {
            throw new ArgumentException("Invalid billing interval.");
        }
    }

    private string GetFrontendBaseUrl()
    {
        return _configuration["Frontend:BaseUrl"]?.TrimEnd('/') ?? "http://localhost:5173";
    }
}
