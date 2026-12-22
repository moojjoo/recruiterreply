using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Tests.Testing;
using Stripe;
using BillingService = RecruiterReply.Services.BillingService;

namespace RecruiterReply.Tests.Services;

// Exercise Stripe.net's actual list query serialization and expandable fields without a network.
public class StripeInvoiceFeeTests
{
    private readonly Mock<IStripeBillingLedger> _ledger = new();
    private readonly List<StripeBillingFact> _facts = [];
    private readonly List<Uri> _lookups = [];

    public StripeInvoiceFeeTests()
    {
        _ledger.Setup(l => l.RecordAsync(It.IsAny<StripeBillingFact>(), It.IsAny<CancellationToken>()))
            .Callback<StripeBillingFact, CancellationToken>((fact, _) => _facts.Add(fact))
            .ReturnsAsync(() => _facts.Count == 1);
    }

    private static object Page(bool more, params object[] payments) =>
        new { @object = "list", has_more = more, data = payments };

    private static object Direct(string id, long fee, string? currency = "usd") => new
    {
        id, @object = "invoice_payment", status = "paid",
        payment = new
        {
            type = "charge",
            charge = new
            {
                id = "ch_" + id, @object = "charge",
                balance_transaction = new { id = "txn_" + id, @object = "balance_transaction", currency, fee },
            },
        },
    };

    private static object Intent(string? transaction) => new
    {
        id = "inpay_intent", @object = "invoice_payment", status = "paid",
        payment = new
        {
            type = "payment_intent",
            payment_intent = new
            {
                id = "pi_1", @object = "payment_intent",
                latest_charge = new { id = "ch_1", @object = "charge", balance_transaction = transaction },
            },
        },
    };

    private async Task<int> BackfillAsync(params object[] responses)
    {
        var pending = new Queue<object>(responses);
        var handler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            object body;
            if (uri.AbsolutePath is "/v1/subscriptions" or "/v1/refunds")
                body = Page(false);
            else if (uri.AbsolutePath == "/v1/invoices")
                body = Page(false, new
                {
                    id = "in_1", @object = "invoice", status = "paid", amount_paid = 2400, currency = "usd",
                    parent = new { type = "subscription_details", subscription_details = new { subscription = "sub_1" } },
                    total_taxes = Array.Empty<object>(),
                });
            else
            {
                _lookups.Add(uri);
                body = pending.Dequeue();
            }

            if (body is HttpStatusCode failure)
                return new HttpResponseMessage(failure) { Content = JsonContent.Create(new { error = new { type = "api_error" } }) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        });

        using var http = new HttpClient(handler);
        var client = new StripeClient("sk_test_x", httpClient: new SystemNetHttpClient(http, maxNetworkRetries: 0, enableTelemetry: false));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stripe:SecretKey"] = "sk_test_x",
        }).Build();
        var sut = new BillingService(Mock.Of<IUserRepository>(), config, NullLogger<BillingService>.Instance,
            client, billingLedger: _ledger.Object);

        var result = await sut.BackfillBillingLedgerAsync();

        Assert.Empty(pending);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        return result.PaidInvoices;
    }

    private static void AssertPaymentQuery(Uri uri, string? cursor)
    {
        Assert.Equal("/v1/invoice_payments", uri.AbsolutePath);
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal("in_1", query["invoice"].ToString());
        Assert.Equal("paid", query["status"].ToString());
        Assert.Equal("100", query["limit"].ToString());
        Assert.Equal(cursor, query.TryGetValue("starting_after", out var value) ? value.ToString() : null);
        var expansions = query.Where(p => p.Key.StartsWith("expand[", StringComparison.Ordinal))
            .SelectMany(p => p.Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "data.payment.charge.balance_transaction", "data.payment.payment_intent.latest_charge" }, expansions);
    }

    [Fact]
    public async Task PaidPayments_UseFourLevelExpansionsAndSumEveryPage()
    {
        await BackfillAsync(
            Page(true, Direct("inpay_a", 10), Direct("inpay_b", 20)),
            Page(false, Intent("txn_1")),
            new { id = "txn_1", @object = "balance_transaction", currency = "usd", fee = 70 });

        Assert.Collection(_lookups,
            uri => AssertPaymentQuery(uri, null),
            uri => AssertPaymentQuery(uri, "inpay_b"),
            uri => Assert.Equal("/v1/balance_transactions/txn_1", uri.AbsolutePath));
        Assert.Equal(100, Assert.Single(_facts).FeeMinor);
    }

    [Fact]
    public async Task ExpandedDirectCharge_PreservesKnownZeroWithoutAnotherLookup()
    {
        await BackfillAsync(Page(false, Direct("inpay_a", 0)));

        AssertPaymentQuery(Assert.Single(_lookups), null);
        Assert.Equal(0, Assert.Single(_facts).FeeMinor);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("txn_")]
    [InlineData("txn_1/other")]
    public async Task MissingOrInvalidReference_DiscardsPartialTotalWithoutFetching(string? id)
    {
        await BackfillAsync(Page(false, Direct("inpay_a", 20), Intent(id)));

        AssertPaymentQuery(Assert.Single(_lookups), null);
        Assert.Null(Assert.Single(_facts).FeeMinor);
    }

    [Fact]
    public async Task MissingOrUntrustedFee_RemainsUnknown()
    {
        foreach (var balance in new object[]
        {
            new { id = "txn_1", @object = "balance_transaction", currency = "usd" },
            new { id = "txn_1", @object = "balance_transaction", currency = "usd", fee = -1 },
            new { id = "txn_other", @object = "balance_transaction", currency = "usd", fee = 70 },
        })
        {
            await BackfillAsync(Page(false, Intent("txn_1")), balance);
            Assert.Null(_facts[^1].FeeMinor);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("eur")]
    public async Task UnknownOrDifferentSettlementCurrency_DiscardsPartialTotal(string? currency)
    {
        await BackfillAsync(Page(false, Direct("inpay_a", 20), Direct("inpay_b", 70, currency)));
        await BackfillAsync(Page(false, Direct("inpay_a", 20), Intent("txn_1")),
            new { id = "txn_1", @object = "balance_transaction", currency, fee = 70 });

        Assert.All(_facts, fact => Assert.Null(fact.FeeMinor));
    }

    [Fact]
    public async Task MissingPaymentId_DiscardsPartialTotal()
    {
        await BackfillAsync(Page(false, Direct("inpay_a", 20), Direct("", 30)));
        Assert.Null(Assert.Single(_facts).FeeMinor);
    }

    [Fact]
    public async Task MissingOrRepeatedPage_DiscardsPartialTotal()
    {
        var first = Page(true, Direct("inpay_a", 20));
        await BackfillAsync(first, Page(false));
        await BackfillAsync(first, first);

        Assert.Equal(4, _lookups.Count);
        Assert.All(_facts, fact => Assert.Null(fact.FeeMinor));
    }

    [Fact]
    public async Task TransientBalanceFailure_RetryEnrichesTheOriginalInvoice()
    {
        var payments = Page(false, Direct("inpay_a", 20), Intent("txn_1"));
        Assert.Equal(1, await BackfillAsync(payments, HttpStatusCode.ServiceUnavailable));
        Assert.Null(Assert.Single(_facts).FeeMinor);

        Assert.Equal(0, await BackfillAsync(payments, new { id = "txn_1", @object = "balance_transaction", currency = "usd", fee = 80 }));
        Assert.Equal(100, _facts[1].FeeMinor);
        _ledger.Verify(l => l.EnrichAsync(StripeBillingFactTypes.InvoicePaid, "in_1", 100, 0, "sub_1",
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
