using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Entities;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Tests.Testing;
using Stripe;
using BillingService = RecruiterReply.Services.BillingService;

namespace RecruiterReply.Tests.Services;

public class BillingServiceTests
{
    private const string WebhookSecret = "whsec_test_secret";
    private readonly Mock<IUserRepository> _userRepository = new();

    private static IConfiguration BuildConfig(Dictionary<string, string?>? values = null)
    {
        var defaults = new Dictionary<string, string?>
        {
            ["Stripe:WebhookSecret"] = WebhookSecret,
            ["Stripe:PriceId:Professional"] = "price_professional_test",
            ["Stripe:PriceId:RecruiterPro"] = "price_recruiterpro_test",
            ["Stripe:PriceId:Professional:Year"] = "price_professional_annual_test",
            ["Stripe:PriceId:RecruiterPro:Year"] = "price_recruiterpro_annual_test",
        };
        foreach (var (key, value) in values ?? [])
        {
            defaults[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(defaults).Build();
    }

    private BillingService CreateSut(IConfiguration? config = null, IStripeClient? stripeClient = null) =>
        new(_userRepository.Object, config ?? BuildConfig(), NullLogger<BillingService>.Instance, stripeClient);

    private static UserEntity BuildUser(string? stripeCustomerId = null) => new()
    {
        Id = Guid.NewGuid(),
        Email = "jane@example.com",
        StripeCustomerId = stripeCustomerId,
        SubscriptionTier = PlanTiers.Free,
    };

    // ----- CreateCheckoutSessionAsync -----

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithInvalidTier_Throws()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.CreateCheckoutSessionAsync(Guid.NewGuid(), "not-a-real-tier"));
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithInvalidInterval_Throws()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.CreateCheckoutSessionAsync(Guid.NewGuid(), PlanTiers.Professional, "week"));
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithExistingSubscription_RejectsDuplicateSubscription()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        user.SubscriptionTier = PlanTiers.Professional;
        user.StripeSubscriptionId = "sub_existing";
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        var sut = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.CreateCheckoutSessionAsync(user.Id, PlanTiers.RecruiterPro));
    }

    [Fact]
    public async Task UpgradeToRecruiterProAsync_WithFreeUser_Throws()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        user.StripeSubscriptionId = "sub_existing";
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        var sut = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.UpgradeToRecruiterProAsync(user.Id));
    }

    [Fact]
    public async Task UpgradeToRecruiterProAsync_WithoutSubscription_StartsRecruiterProCheckout()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        user.SubscriptionTier = PlanTiers.Professional;
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(
                HttpMethod.Get,
                It.IsAny<string>(),
                It.IsAny<BaseOptions>(),
                It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = "cus_existing" });
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.Checkout.Session>(
                It.IsAny<HttpMethod>(),
                It.IsAny<string>(),
                It.IsAny<BaseOptions>(),
                It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.Checkout.Session
            {
                Url = "https://checkout.stripe.com/pay/cs_recovery",
            });
        var sut = CreateSut(stripeClient: stripeClient.Object);

        var checkoutUrl = await sut.UpgradeToRecruiterProAsync(user.Id);

        Assert.Equal("https://checkout.stripe.com/pay/cs_recovery", checkoutUrl);
        var sessionRequest = stripeClient.Invocations
            .Where(invocation => invocation.Method.Name == nameof(IStripeClient.RequestAsync))
            .Select(invocation => invocation.Arguments[2])
            .OfType<Stripe.Checkout.SessionCreateOptions>()
            .Single();
        Assert.True(sessionRequest.AutomaticTax?.Enabled);
        Assert.Equal("required", sessionRequest.BillingAddressCollection);
        Assert.Equal("auto", sessionRequest.CustomerUpdate?.Address);
        Assert.Equal("always", sessionRequest.PaymentMethodCollection);
        stripeClient.Verify(
            c => c.RequestAsync<Subscription>(
                It.IsAny<HttpMethod>(),
                It.IsAny<string>(),
                It.IsAny<BaseOptions>(),
                It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(PlanTiers.Professional, BillingIntervals.Month, "price_professional_test")]
    [InlineData(PlanTiers.Professional, BillingIntervals.Year, "price_professional_annual_test")]
    [InlineData(PlanTiers.RecruiterPro, BillingIntervals.Month, "price_recruiterpro_test")]
    [InlineData(PlanTiers.RecruiterPro, BillingIntervals.Year, "price_recruiterpro_annual_test")]
    public async Task CreateCheckoutSessionAsync_UsesConfiguredPriceForTierAndInterval(
        string tier, string interval, string expectedPriceId)
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = "cus_existing" });
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.Checkout.Session>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.Checkout.Session { Url = "https://checkout.stripe.com/pay/cs_price_test" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        await sut.CreateCheckoutSessionAsync(user.Id, tier, interval);

        var sessionRequest = stripeClient.Invocations
            .Select(invocation => invocation.Arguments[2])
            .OfType<Stripe.Checkout.SessionCreateOptions>()
            .Single();
        Assert.Equal(expectedPriceId, sessionRequest.LineItems.Single().Price);
        Assert.Equal("always", sessionRequest.PaymentMethodCollection);
        Assert.Equal(7, sessionRequest.SubscriptionData.TrialPeriodDays);
        Assert.Equal("cancel", sessionRequest.SubscriptionData.TrialSettings?.EndBehavior?.MissingPaymentMethod);
        Assert.True(sessionRequest.AutomaticTax?.Enabled);
    }

    [Fact]
    public async Task UpgradeToRecruiterProAsync_WithExistingSubscriptionEnablesAutomaticTax()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        user.SubscriptionTier = PlanTiers.Professional;
        user.StripeSubscriptionId = "sub_existing";
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var subscription = new Subscription
        {
            Id = "sub_existing",
            Status = "active",
            Items = new StripeList<SubscriptionItem>
            {
                Data = [new SubscriptionItem { Id = "si_existing" }],
            },
        };
        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .SetupSequence(c => c.RequestAsync<Subscription>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(subscription)
            .ReturnsAsync(subscription);

        var sut = CreateSut(stripeClient: stripeClient.Object);

        await sut.UpgradeToRecruiterProAsync(user.Id, BillingIntervals.Year);

        var updateRequest = stripeClient.Invocations
            .Select(invocation => invocation.Arguments[2])
            .OfType<SubscriptionUpdateOptions>()
            .Single();
        Assert.True(updateRequest.AutomaticTax?.Enabled);
        Assert.Equal("price_recruiterpro_annual_test", updateRequest.Items.Single().Price);
    }

    [Fact]
    public async Task GetPlanCatalogAsync_ReturnsAllConfiguredMonthlyAndAnnualPrices()
    {
        var requestedPricePaths = new List<string>();
        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Price>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback<HttpMethod, string, BaseOptions, RequestOptions, CancellationToken>((_, path, _, _, _) => requestedPricePaths.Add(path))
            .ReturnsAsync(new Price { UnitAmount = 4900, Currency = "usd" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        var catalog = await sut.GetPlanCatalogAsync();

        Assert.Equal(4, catalog.Plans.Count);
        Assert.Equal(
            [
                "price_professional_test",
                "price_professional_annual_test",
                "price_recruiterpro_test",
                "price_recruiterpro_annual_test",
            ],
            requestedPricePaths.Select(path => path.Split('/').Last()).ToArray());
    }

    [Theory]
    [InlineData("Stripe:PriceId:Professional", PlanTiers.Professional, BillingIntervals.Month)]
    [InlineData("Stripe:PriceId:Professional:Year", PlanTiers.Professional, BillingIntervals.Year)]
    [InlineData("Stripe:PriceId:RecruiterPro", PlanTiers.RecruiterPro, BillingIntervals.Month)]
    [InlineData("Stripe:PriceId:RecruiterPro:Year", PlanTiers.RecruiterPro, BillingIntervals.Year)]
    public async Task GetPlanCatalogAsync_OmitsUnconfiguredPrices(string missingPriceKey, string missingTier, string missingInterval)
    {
        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Price>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Price { UnitAmount = 4900, Currency = "usd" });
        var config = BuildConfig(new Dictionary<string, string?>
        {
            [missingPriceKey] = null,
        });

        var sut = CreateSut(config, stripeClient.Object);

        var catalog = await sut.GetPlanCatalogAsync();

        Assert.Equal(3, catalog.Plans.Count);
        Assert.DoesNotContain(catalog.Plans, plan => plan.Tier == missingTier && plan.Interval == missingInterval);
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithUnknownUser_Throws()
    {
        var userId = Guid.NewGuid();
        _userRepository.Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync((UserEntity?)null);
        var sut = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.CreateCheckoutSessionAsync(userId, PlanTiers.Professional));
    }

    // ----- CreatePortalSessionAsync -----

    [Fact]
    public async Task CreatePortalSessionAsync_WithUnknownUser_Throws()
    {
        var userId = Guid.NewGuid();
        _userRepository.Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync((UserEntity?)null);
        var sut = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreatePortalSessionAsync(userId));
    }

    [Fact]
    public async Task CreatePortalSessionAsync_WithNoStripeCustomerId_Throws()
    {
        var user = BuildUser(stripeCustomerId: null);
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        var sut = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreatePortalSessionAsync(user.Id));
    }

    // ----- HandleWebhookAsync: configuration/signature -----

    [Fact]
    public async Task HandleWebhookAsync_WithoutConfiguredSecret_Throws()
    {
        var sut = CreateSut(BuildConfig(new Dictionary<string, string?> { ["Stripe:WebhookSecret"] = null }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.HandleWebhookAsync("{}", "t=1,v1=bad"));
    }

    [Fact]
    public async Task HandleWebhookAsync_WithBadSignature_ThrowsStripeException()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<StripeException>(() =>
            sut.HandleWebhookAsync("{\"type\":\"customer.subscription.updated\"}", "t=1,v1=not-the-real-signature"));
    }

    [Fact]
    public async Task HandleWebhookAsync_WithMismatchedApiVersion_ThrowsStripeException()
    {
        // The live webhook endpoint is pinned to 2025-04-30.basil; Stripe.net must match it.
        var payload = """{"id":"evt_1","object":"event","type":"some.unhandled.event","request":null,"api_version":"2025-02-24.acacia","data":{"object":{"object":"customer"}}}""";
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await Assert.ThrowsAsync<StripeException>(() => sut.HandleWebhookAsync(payload, signature));
    }

    [Fact]
    public async Task HandleWebhookAsync_WithUnhandledEventType_IsNoOp()
    {
        var payload = """{"id":"evt_1","object":"event","type":"some.unhandled.event","request":null,"api_version":"2025-04-30.basil","data":{"object":{"object":"customer"}}}""";
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ----- HandleWebhookAsync: customer.subscription.updated -----

    [Fact]
    public async Task HandleWebhookAsync_SubscriptionUpdated_UpdatesStatusPeriodEndAndTier()
    {
        var user = BuildUser(stripeCustomerId: "cus_123");
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripe = StripeReturningSubscription("sub_123", "active", "price_professional_test", cancelAtEnd: true);
        var sut = CreateSut(stripeClient: stripe.Object);

        await SendAsync(sut, SubscriptionEvent("customer.subscription.updated", "sub_123", "trialing"));

        Assert.Equal("sub_123", user.StripeSubscriptionId);
        Assert.Equal("active", user.SubscriptionStatus);
        Assert.True(user.SubscriptionCancelAtPeriodEnd);
        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000).UtcDateTime, user.SubscriptionCurrentPeriodEnd);
        _userRepository.Verify(r => r.UpdateSubscriptionAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleWebhookAsync_SubscriptionUpdated_ForUnknownCustomer_IsNoOp()
    {
        _userRepository
            .Setup(r => r.GetByStripeCustomerIdAsync("cus_unknown", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserEntity?)null);

        var payload = """
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "customer.subscription.updated",
              "data": {
                "object": {
                  "id": "sub_1",
                  "object": "subscription",
                  "customer": "cus_unknown",
                  "status": "active"
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ----- HandleWebhookAsync: customer.subscription.deleted -----

    [Fact]
    public async Task HandleWebhookAsync_SubscriptionDeleted_RevertsUserToFreeTier()
    {
        var user = BuildUser(stripeCustomerId: "cus_123");
        user.SubscriptionTier = PlanTiers.Professional;
        user.SubscriptionStatus = "active";
        user.StripeSubscriptionId = "sub_123";
        user.SubscriptionCurrentPeriodEnd = DateTime.UtcNow.AddDays(10);
        user.SubscriptionCancelAtPeriodEnd = true;
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var payload = """
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "customer.subscription.deleted",
              "data": {
                "object": {
                  "id": "sub_123",
                  "object": "subscription",
                  "customer": "cus_123",
                  "status": "canceled"
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
        Assert.Equal("canceled", user.SubscriptionStatus);
        Assert.Null(user.StripeSubscriptionId);
        Assert.Null(user.SubscriptionCurrentPeriodEnd);
        Assert.NotNull(user.SubscriptionCancellationEventId);
        var cancellationEventId = user.SubscriptionCancellationEventId;

        await sut.HandleWebhookAsync(payload, signature);

        Assert.Equal(cancellationEventId, user.SubscriptionCancellationEventId);
        Assert.False(user.SubscriptionCancelAtPeriodEnd);
    }

    // ----- HandleWebhookAsync: mode check, duplicates and out-of-order delivery -----

    private static string SubscriptionEvent(string type, string subscriptionId, string status, string eventId = "evt_1", bool live = false) => $$"""
        {
          "id": "{{eventId}}", "object": "event", "request": null, "api_version": "2025-04-30.basil",
          "livemode": {{(live ? "true" : "false")}}, "type": "{{type}}",
          "data": { "object": {
            "id": "{{subscriptionId}}", "object": "subscription", "customer": "cus_123", "status": "{{status}}",
            "items": { "object": "list", "data": [
              { "id": "si_1", "object": "subscription_item", "current_period_end": 1893456000,
                "price": { "id": "price_professional_test", "object": "price" } } ] } } }
        }
        """;

    private static Mock<IStripeClient> StripeReturningSubscription(string subscriptionId, string status,
        string? priceId = "price_recruiterpro_test", string customerId = "cus_123", bool cancelAtEnd = false)
    {
        var client = new Mock<IStripeClient>();
        client
            .Setup(c => c.RequestAsync<Subscription>(
                HttpMethod.Get, It.Is<string>(p => p.Contains(subscriptionId)), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Subscription
            {
                Id = subscriptionId,
                CustomerId = customerId,
                Status = status,
                CancelAtPeriodEnd = cancelAtEnd,
                Items = new StripeList<SubscriptionItem>
                {
                    Data = [new SubscriptionItem
                    {
                        Price = new Price { Id = priceId },
                        CurrentPeriodEnd = DateTimeOffset.FromUnixTimeSeconds(1893456000).UtcDateTime
                    }]
                },
            });
        return client;
    }

    private static Task SendAsync(BillingService sut, string payload) =>
        sut.HandleWebhookAsync(payload, StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret));

    private UserEntity KnownCustomer(string tier, string? status, string? subscriptionId)
    {
        var user = BuildUser(stripeCustomerId: "cus_123");
        user.SubscriptionTier = tier;
        user.SubscriptionStatus = status;
        user.StripeSubscriptionId = subscriptionId;
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user;
    }

    [Theory]
    [InlineData("sk_live_synthetic", false)]
    [InlineData("rk_live_synthetic", false)]
    [InlineData("sk_test_synthetic", true)]
    [InlineData("rk_test_synthetic", true)]
    public async Task HandleWebhookAsync_WithEventFromOtherStripeMode_IsRejectedWithoutChanges(string secretKey, bool liveEvent)
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var sut = CreateSut(BuildConfig(new() { ["Stripe:SecretKey"] = secretKey }));

        await Assert.ThrowsAsync<StripeException>(() =>
            SendAsync(sut, SubscriptionEvent("customer.subscription.deleted", "sub_123", "canceled", live: liveEvent)));

        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("sk_live_synthetic", true)]
    [InlineData("sk_test_synthetic", false)]
    public async Task HandleWebhookAsync_WithEventFromConfiguredStripeMode_IsProcessed(string secretKey, bool liveEvent)
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var sut = CreateSut(BuildConfig(new() { ["Stripe:SecretKey"] = secretKey }));

        await SendAsync(sut, SubscriptionEvent("customer.subscription.deleted", "sub_123", "canceled", live: liveEvent));

        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
    }

    [Fact]
    public async Task DelayedSubscriptionUpdate_DoesNotRestoreHigherPriceOrFailedPayment()
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var stripe = StripeReturningSubscription("sub_123", "active", "price_professional_test");
        var sut = CreateSut(stripeClient: stripe.Object);
        var old = SubscriptionEvent("customer.subscription.updated", "sub_123", "past_due")
            .Replace("price_professional_test", "price_recruiterpro_test");

        await SendAsync(sut, old);
        await SendAsync(sut, old);

        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
        Assert.Equal("active", user.SubscriptionStatus);
        _userRepository.Verify(r => r.UpdateSubscriptionAsync(user, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SubscriptionUpdate_LookupFailureIsRetryableAndDoesNotRecordOrApplySnapshot()
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var stripe = new Mock<IStripeClient>();
        stripe.Setup(c => c.RequestAsync<Subscription>(HttpMethod.Get, It.IsAny<string>(),
            It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StripeException("rate limited"));
        var ledger = new Mock<IStripeBillingLedger>();
        var sut = new BillingService(_userRepository.Object, BuildConfig(), NullLogger<BillingService>.Instance,
            stripe.Object, billingLedger: ledger.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SendAsync(sut, SubscriptionEvent("customer.subscription.updated", "sub_123", "past_due")));

        Assert.Equal("active", user.SubscriptionStatus);
        _userRepository.Verify(r => r.UpdateSubscriptionAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        ledger.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sub_other", "cus_123", false)]
    [InlineData("sub_123", "cus_other", false)]
    [InlineData("sub_123", "cus_123", true)]
    public async Task SubscriptionUpdate_RejectsInconsistentStripeResponse(string id, string customer, bool live)
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var stripe = new Mock<IStripeClient>();
        stripe.Setup(c => c.RequestAsync<Subscription>(HttpMethod.Get, It.IsAny<string>(),
            It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Subscription { Id = id, CustomerId = customer, Status = "past_due", Livemode = live });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SendAsync(CreateSut(stripeClient: stripe.Object), SubscriptionEvent("customer.subscription.updated", "sub_123", "past_due")));

        Assert.Equal("active", user.SubscriptionStatus);
        _userRepository.Verify(r => r.UpdateSubscriptionAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SubscriptionUpdate_OtherSubscriptionCannotReplaceTheCurrentOne()
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var stripe = StripeReturningSubscription("sub_other", "active");

        await SendAsync(CreateSut(stripeClient: stripe.Object),
            SubscriptionEvent("customer.subscription.updated", "sub_other", "active"));

        Assert.Equal("sub_123", user.StripeSubscriptionId);
        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
        _userRepository.Verify(r => r.UpdateSubscriptionAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_StaleUpdateAfterCancellation_DoesNotRestoreThePlan()
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_123", "canceled").Object);

        await SendAsync(sut, SubscriptionEvent("customer.subscription.deleted", "sub_123", "canceled", "evt_deleted"));
        var cancellation = user.SubscriptionCancellationEventId;
        await SendAsync(sut, SubscriptionEvent("customer.subscription.updated", "sub_123", "active", "evt_older"));

        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
        Assert.Equal("canceled", user.SubscriptionStatus);
        Assert.Null(user.StripeSubscriptionId);
        Assert.NotNull(cancellation);
        Assert.Equal(cancellation, user.SubscriptionCancellationEventId);
    }

    [Fact]
    public async Task HandleWebhookAsync_UpdateForNewSubscriptionAfterCancellation_AppliesCurrentStripeState()
    {
        var user = KnownCustomer(PlanTiers.Free, "canceled", null);
        user.SubscriptionCancellationEventId = Guid.NewGuid();
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_new", "active").Object);

        await SendAsync(sut, SubscriptionEvent("customer.subscription.updated", "sub_new", "trialing"));

        Assert.Equal("sub_new", user.StripeSubscriptionId);
        Assert.Equal("active", user.SubscriptionStatus);
        Assert.Equal(PlanTiers.RecruiterPro, user.SubscriptionTier);
        Assert.Null(user.SubscriptionCancellationEventId);
    }

    [Fact]
    public async Task HandleWebhookAsync_LateDeletionOfOldSubscription_KeepsTheCurrentPlan()
    {
        var user = KnownCustomer(PlanTiers.RecruiterPro, "active", "sub_new");

        await SendAsync(CreateSut(), SubscriptionEvent("customer.subscription.deleted", "sub_old", "canceled"));

        Assert.Equal(PlanTiers.RecruiterPro, user.SubscriptionTier);
        Assert.Equal("sub_new", user.StripeSubscriptionId);
        Assert.Null(user.SubscriptionCancellationEventId);
        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_CancellationResentAfterClaim_DoesNotCreateAnotherCancellation()
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var payload = SubscriptionEvent("customer.subscription.deleted", "sub_123", "canceled");
        var sut = CreateSut();

        await SendAsync(sut, payload);
        Assert.NotNull(user.SubscriptionCancellationEventId);
        user.SubscriptionCancellationEventId = null; // Claimed by the browser.
        await SendAsync(sut, payload);

        Assert.Null(user.SubscriptionCancellationEventId);
    }

    [Fact]
    public async Task HandleWebhookAsync_DeletionForAccountWithoutAPlan_IsNotACancellation()
    {
        var user = KnownCustomer(PlanTiers.Free, null, null);

        await SendAsync(CreateSut(), SubscriptionEvent("customer.subscription.deleted", "sub_123", "canceled"));

        Assert.Null(user.SubscriptionCancellationEventId);
    }

    private static string CheckoutEvent(Guid userId, string tier, string customerId = "cus_123", string? subscriptionId = "sub_123") => $$"""
        {
          "id": "evt_checkout", "object": "event", "request": null, "api_version": "2025-04-30.basil",
          "type": "checkout.session.completed",
          "data": { "object": { "id": "cs_1", "object": "checkout.session", "client_reference_id": "{{userId}}",
            "customer": "{{customerId}}", "subscription": {{System.Text.Json.JsonSerializer.Serialize(subscriptionId)}},
            "metadata": { "tier": "{{tier}}" } } }
        }
        """;

    [Theory]
    [InlineData("price_recruiterpro_test", PlanTiers.Professional, PlanTiers.RecruiterPro)]
    [InlineData("price_recruiterpro_annual_test", PlanTiers.Professional, PlanTiers.RecruiterPro)]
    [InlineData("price_professional_test", PlanTiers.RecruiterPro, PlanTiers.Professional)]
    [InlineData("price_professional_annual_test", PlanTiers.RecruiterPro, PlanTiers.Professional)]
    public async Task CheckoutReplay_UsesCurrentPriceInsteadOfStaleMetadata(string price, string staleTier, string currentTier)
    {
        var user = KnownCustomer(currentTier, "active", "sub_123");
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_123", "active", price).Object);
        var payload = CheckoutEvent(user.Id, staleTier);

        await SendAsync(sut, payload);
        await SendAsync(sut, payload);

        Assert.Equal(currentTier, user.SubscriptionTier);
        Assert.Equal("sub_123", user.StripeSubscriptionId);
    }

    [Fact]
    public async Task FirstCheckout_UsesMappedTrialPrice()
    {
        var user = KnownCustomer(PlanTiers.Free, null, null);
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_123", "trialing").Object);

        await SendAsync(sut, CheckoutEvent(user.Id, PlanTiers.Professional));

        Assert.Equal(PlanTiers.RecruiterPro, user.SubscriptionTier);
        Assert.Equal("trialing", user.SubscriptionStatus);
        Assert.Equal("sub_123", user.StripeSubscriptionId);
    }

    [Theory]
    [InlineData("price_unknown", PlanTiers.Professional, PlanTiers.RecruiterPro)]
    [InlineData("price_unknown", PlanTiers.RecruiterPro, PlanTiers.Professional)]
    [InlineData(null, PlanTiers.RecruiterPro, PlanTiers.Professional)]
    public async Task CheckoutReplay_UnmappedPricePreservesPlan(string? price, string tier, string metadata)
    {
        var user = KnownCustomer(tier, "active", "sub_123");
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_123", "active", price).Object);

        await SendAsync(sut, CheckoutEvent(user.Id, metadata));

        Assert.Equal(tier, user.SubscriptionTier);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("cus_other", "sub_123", "cus_other")]
    [InlineData("cus_123", "sub_old", "cus_123")]
    [InlineData("cus_123", null, "cus_123")]
    [InlineData("cus_123", "sub_123", "cus_other")]
    public async Task CheckoutReplay_MismatchedReferencesCannotReplaceSubscription(
        string customer, string? subscription, string fetchedCustomer)
    {
        var user = KnownCustomer(PlanTiers.Professional, "active", "sub_123");
        var stripe = StripeReturningSubscription(subscription ?? "sub_123", "active", customerId: fetchedCustomer);

        await SendAsync(CreateSut(stripeClient: stripe.Object), CheckoutEvent(user.Id, PlanTiers.RecruiterPro, customer, subscription));

        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
        Assert.Equal("cus_123", user.StripeCustomerId);
        Assert.Equal("sub_123", user.StripeSubscriptionId);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FirstCheckout_CannotClaimAnotherUsersCustomer()
    {
        var user = BuildUser();
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildUser("cus_123"));

        await SendAsync(CreateSut(), CheckoutEvent(user.Id, PlanTiers.Professional, subscriptionId: null));

        Assert.Null(user.StripeCustomerId);
        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FirstCheckout_UnrecognizedPriceCannotGrantPaidPlan()
    {
        var user = KnownCustomer(PlanTiers.Free, null, null);
        var sut = CreateSut(stripeClient: StripeReturningSubscription("sub_123", "trialing", "price_unknown").Object);

        await SendAsync(sut, CheckoutEvent(user.Id, PlanTiers.RecruiterPro));

        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
        Assert.Null(user.StripeSubscriptionId);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_CheckoutResentAfterCancellation_DoesNotRestoreThePlan()
    {
        var user = KnownCustomer(PlanTiers.Free, "canceled", null);
        var payload = $$"""
            {
              "id": "evt_checkout", "object": "event", "request": null, "api_version": "2025-04-30.basil",
              "type": "checkout.session.completed",
              "data": { "object": { "id": "cs_1", "object": "checkout.session", "client_reference_id": "{{user.Id}}",
                "customer": "cus_123", "subscription": "sub_123", "metadata": { "tier": "professional" } } }
            }
            """;

        await SendAsync(CreateSut(stripeClient: StripeReturningSubscription("sub_123", "canceled").Object), payload);

        Assert.Equal(PlanTiers.Free, user.SubscriptionTier);
        Assert.Null(user.StripeSubscriptionId);
        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ----- HandleWebhookAsync: checkout.session.completed -----

    [Fact]
    public async Task HandleWebhookAsync_CheckoutCompleted_WithMissingClientReferenceId_IsNoOp()
    {
        var payload = """
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "checkout.session.completed",
              "data": {
                "object": {
                  "id": "cs_1",
                  "object": "checkout.session",
                  "customer": "cus_1"
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_CheckoutCompleted_WithUnknownUser_IsNoOp()
    {
        var userId = Guid.NewGuid();
        _userRepository.Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync((UserEntity?)null);

        var payload = $$"""
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "checkout.session.completed",
              "data": {
                "object": {
                  "id": "cs_1",
                  "object": "checkout.session",
                  "client_reference_id": "{{userId}}",
                  "customer": "cus_1"
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_CheckoutCompleted_WithoutSubscriptionId_SetsCustomerAndTierWithoutFetchingSubscription()
    {
        var user = BuildUser();
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var payload = $$"""
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "checkout.session.completed",
              "data": {
                "object": {
                  "id": "cs_1",
                  "object": "checkout.session",
                  "client_reference_id": "{{user.Id}}",
                  "customer": "cus_new",
                  "metadata": { "userId": "{{user.Id}}", "tier": "recruiter_pro" }
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut();

        await sut.HandleWebhookAsync(payload, signature);

        Assert.Equal("cus_new", user.StripeCustomerId);
        Assert.Equal(PlanTiers.RecruiterPro, user.SubscriptionTier);
        Assert.Null(user.StripeSubscriptionId);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleWebhookAsync_CheckoutCompleted_WithSubscriptionId_FetchesAndAppliesSubscriptionDetails()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Subscription>(
                It.IsAny<HttpMethod>(), It.Is<string>(p => p.Contains("sub_123")), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Subscription
            {
                Id = "sub_123",
                CustomerId = "cus_existing",
                Status = "trialing",
                CancelAtPeriodEnd = true,
                Items = new StripeList<SubscriptionItem>
                {
                    Data = [new SubscriptionItem { CurrentPeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc) }],
                },
            });

        var payload = $$"""
            {
              "id": "evt_1",
              "object": "event",
              "request": null,
              "api_version": "2025-04-30.basil",
              "type": "checkout.session.completed",
              "data": {
                "object": {
                  "id": "cs_1",
                  "object": "checkout.session",
                  "client_reference_id": "{{user.Id}}",
                  "customer": "cus_existing",
                  "subscription": "sub_123",
                  "metadata": { "userId": "{{user.Id}}", "tier": "professional" }
                }
              }
            }
            """;
        var signature = StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret);
        var sut = CreateSut(stripeClient: stripeClient.Object);

        await sut.HandleWebhookAsync(payload, signature);

        Assert.Equal("sub_123", user.StripeSubscriptionId);
        Assert.Equal("trialing", user.SubscriptionStatus);
        Assert.True(user.SubscriptionCancelAtPeriodEnd);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), user.SubscriptionCurrentPeriodEnd);
        Assert.Equal(PlanTiers.Professional, user.SubscriptionTier);
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithoutExistingCustomer_CreatesStripeCustomerAndChecksOutSession()
    {
        var user = BuildUser(stripeCustomerId: null);
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = "cus_brand_new" });
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.Checkout.Session>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.Checkout.Session { Url = "https://checkout.stripe.com/pay/cs_test_123" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        var url = await sut.CreateCheckoutSessionAsync(user.Id, PlanTiers.Professional);

        Assert.Equal("https://checkout.stripe.com/pay/cs_test_123", url);
        Assert.Equal("cus_brand_new", user.StripeCustomerId);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithExistingCustomer_ValidatesAndReusesCustomer()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = "cus_existing" });
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.Checkout.Session>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.Checkout.Session { Url = "https://checkout.stripe.com/pay/cs_test_456" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        await sut.CreateCheckoutSessionAsync(user.Id, PlanTiers.RecruiterPro);

        stripeClient.Verify(
            c => c.RequestAsync<Customer>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
        stripeClient.Verify(
            c => c.RequestAsync<Customer>(HttpMethod.Post, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateCheckoutSessionAsync_WithStaleCustomer_CreatesReplacementAndStartsCheckout()
    {
        var user = BuildUser(stripeCustomerId: "cus_stale");
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(HttpMethod.Get, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StripeException("No such customer: 'cus_stale'"));
        stripeClient
            .Setup(c => c.RequestAsync<Customer>(HttpMethod.Post, It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = "cus_replacement" });
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.Checkout.Session>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.Checkout.Session { Url = "https://checkout.stripe.com/pay/cs_recovered" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        var url = await sut.CreateCheckoutSessionAsync(user.Id, PlanTiers.Professional);

        Assert.Equal("https://checkout.stripe.com/pay/cs_recovered", url);
        Assert.Equal("cus_replacement", user.StripeCustomerId);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreatePortalSessionAsync_WithExistingCustomer_ReturnsPortalUrl()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Stripe.BillingPortal.Session>(It.IsAny<HttpMethod>(), It.IsAny<string>(), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stripe.BillingPortal.Session { Url = "https://billing.stripe.com/session/bps_test_123" });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        var url = await sut.CreatePortalSessionAsync(user.Id);

        Assert.Equal("https://billing.stripe.com/session/bps_test_123", url);
    }

    [Fact]
    public async Task CancelSubscriptionAsync_UpdatesStripeSubscriptionToCancelAtPeriodEnd()
    {
        var user = BuildUser(stripeCustomerId: "cus_existing");
        user.SubscriptionTier = PlanTiers.Professional;
        user.StripeSubscriptionId = "sub_existing";
        _userRepository.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var stripeClient = new Mock<IStripeClient>();
        stripeClient
            .Setup(c => c.RequestAsync<Subscription>(
                It.IsAny<HttpMethod>(),
                It.Is<string>(path => path.Contains("sub_existing")),
                It.IsAny<BaseOptions>(),
                It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Subscription
            {
                Id = "sub_existing",
                Status = "active",
                CancelAtPeriodEnd = true,
                Items = new StripeList<SubscriptionItem>
                {
                    Data = [new SubscriptionItem { CurrentPeriodEnd = new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc) }],
                },
            });

        var sut = CreateSut(stripeClient: stripeClient.Object);

        await sut.CancelSubscriptionAsync(user.Id);

        Assert.True(user.SubscriptionCancelAtPeriodEnd);
        Assert.Equal(new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc), user.SubscriptionCurrentPeriodEnd);
        _userRepository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----- HandleWebhookAsync: revenue reconciliation ledger (#655) -----

    private async Task<(Mock<RecruiterReply.Repositories.IStripeBillingLedger> Ledger, Exception? Error)> DeliverToLedgerAsync(string payload)
    {
        var ledger = new Mock<RecruiterReply.Repositories.IStripeBillingLedger>();
        ledger.Setup(l => l.RecordAsync(It.IsAny<StripeBillingFact>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var sut = new BillingService(_userRepository.Object, BuildConfig(), NullLogger<BillingService>.Instance, billingLedger: ledger.Object);
        var error = await Record.ExceptionAsync(() =>
            sut.HandleWebhookAsync(payload, StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret)));
        return (ledger, error);
    }

    [Fact]
    public async Task HandleWebhookAsync_RecordsSubscriptionStateEvenForUnmappedCustomer()
    {
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>())).ReturnsAsync((UserEntity?)null);

        var (ledger, error) = await DeliverToLedgerAsync(SubscriptionEvent("customer.subscription.updated", "sub_1", "active", "evt_state"));

        Assert.Null(error);
        ledger.Verify(l => l.RecordAsync(It.Is<StripeBillingFact>(f =>
            f.StripeEventId == "evt_state" && f.FactType == StripeBillingFactTypes.SubscriptionState
            && f.SubscriptionStatus == "active" && f.Plan == PlanTiers.Professional && !f.Livemode), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleWebhookAsync_RecordsCreatedSubscriptionWithoutChangingEntitlements()
    {
        var (ledger, error) = await DeliverToLedgerAsync(SubscriptionEvent("customer.subscription.created", "sub_1", "trialing", "evt_created"));

        Assert.Null(error);
        _userRepository.Verify(r => r.UpdateAsync(It.IsAny<UserEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        ledger.Verify(l => l.RecordAsync(It.Is<StripeBillingFact>(f => f.SubscriptionStatus == "trialing"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleWebhookAsync_DoesNotRecordUnhandledEventTypes()
    {
        var (ledger, error) = await DeliverToLedgerAsync(SubscriptionEvent("customer.subscription.paused", "sub_1", "paused", "evt_paused"));

        Assert.Null(error);
        ledger.Verify(l => l.RecordAsync(It.IsAny<StripeBillingFact>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_DoesNotRecordWhenEntitlementUpdateFails()
    {
        _userRepository.Setup(r => r.GetByStripeCustomerIdAsync("cus_123", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        var (ledger, error) = await DeliverToLedgerAsync(SubscriptionEvent("customer.subscription.updated", "sub_1", "active", "evt_retry"));

        Assert.IsType<InvalidOperationException>(error);
        ledger.Verify(l => l.RecordAsync(It.IsAny<StripeBillingFact>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("sk_test_x", false)]
    [InlineData("rk_live_x", true)]
    [InlineData(null, null)]
    public void ConfiguredLivemode_FollowsTheSecretKeyMode(string? key, bool? expected)
    {
        var sut = CreateSut(BuildConfig(new Dictionary<string, string?> { ["Stripe:SecretKey"] = key }));
        Assert.Equal(expected, sut.ConfiguredLivemode());
    }

    // ----- Ledger enrichment: Stripe fees, tax and refund plans (#655) -----

    private static Mock<IStripeClient> StripeListingInvoicePayments(StripeList<InvoicePayment> payments)
    {
        var client = new Mock<IStripeClient>();
        client.Setup(c => c.RequestAsync<StripeList<InvoicePayment>>(
                HttpMethod.Get, It.Is<string>(p => p.Contains("invoice_payments")), It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(payments);
        return client;
    }

    private async Task<Mock<RecruiterReply.Repositories.IStripeBillingLedger>> DeliverWithStripeAsync(string payload, IStripeClient client, bool recorded = true)
    {
        var ledger = new Mock<RecruiterReply.Repositories.IStripeBillingLedger>();
        ledger.Setup(l => l.RecordAsync(It.IsAny<StripeBillingFact>(), It.IsAny<CancellationToken>())).ReturnsAsync(recorded);
        var sut = new BillingService(_userRepository.Object, BuildConfig(), NullLogger<BillingService>.Instance, client, billingLedger: ledger.Object);
        await sut.HandleWebhookAsync(payload, StripeSignatureHelper.BuildSignatureHeader(payload, WebhookSecret));
        return ledger;
    }

    [Fact]
    public async Task HandleWebhookAsync_RefundIsLinkedToItsSubscription()
    {
        var client = StripeListingInvoicePayments(new StripeList<InvoicePayment>
        {
            Data = [new InvoicePayment { Invoice = new Invoice { Parent = new InvoiceParent { SubscriptionDetails = new InvoiceParentSubscriptionDetails { SubscriptionId = "sub_9" } } } }],
        });
        const string refund = """
            { "id": "evt_refund_plan", "object": "event", "request": null, "api_version": "2025-04-30.basil", "type": "refund.created",
              "data": { "object": { "id": "re_9", "object": "refund", "amount": 500, "currency": "usd", "status": "succeeded", "payment_intent": "pi_9" } } }
            """;

        var ledger = await DeliverWithStripeAsync(refund, client.Object);

        ledger.Verify(l => l.RecordAsync(It.Is<StripeBillingFact>(f => f.ObjectId == "re_9" && f.SubscriptionId == "sub_9"), It.IsAny<CancellationToken>()), Times.Once);
    }
}
