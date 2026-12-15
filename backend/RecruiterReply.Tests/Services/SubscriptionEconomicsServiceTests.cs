using Microsoft.Extensions.Configuration;
using Moq;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;

namespace RecruiterReply.Tests.Services;

public class SubscriptionEconomicsServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static StripeBillingFact State(string id, string sub, string status, DateTimeOffset at, long? monthly = null, string plan = PlanTiers.Professional) =>
        new(id, "customer.subscription.updated", false, at, StripeBillingFactTypes.SubscriptionState, sub, sub, status, plan, "usd",
            ContractedMonthlyMinor: monthly);

    private static StripeBillingFact Money(string id, string type, string obj, DateTimeOffset at, long amount, string? sub = "sub_1") =>
        new(id, "test", false, at, type, obj, sub, Currency: "usd", AmountMinor: amount);

    private static SubscriptionEconomicsService Sut(IReadOnlyList<StripeBillingFact> ledger, string? owners = null,
        IReadOnlyList<AiMonthlyPlanCost>? aiCosts = null, DateTimeOffset? aiCoverageStart = null)
    {
        var ai = new Mock<IAiCostSource>();
        ai.Setup(a => a.CoverageStartAsync(It.IsAny<CancellationToken>())).ReturnsAsync(aiCoverageStart);
        ai.Setup(a => a.ListMonthlyAsync(It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(aiCosts ?? []);
        var mock = new Mock<IStripeBillingLedger>();
        mock.Setup(l => l.ListAsync(false, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((bool _, DateTimeOffset before, CancellationToken _) => ledger.Where(f => f.OccurredAt < before).ToList());
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billing:ReportOwnerUserIds"] = owners ?? Owner.ToString(),
        }).Build();
        return new SubscriptionEconomicsService(mock.Object, ai.Object, config, new FixedTimeProvider(Now));
    }

    [Fact]
    public void OnlyConfiguredOwnersMayReadReports()
    {
        var sut = Sut([]);
        Assert.True(sut.IsReportOwner(Owner));
        Assert.False(sut.IsReportOwner(Guid.NewGuid()));
        Assert.False(Sut([], owners: "").IsReportOwner(Owner));
    }

    [Fact]
    public async Task DashboardReconcilesTrialConversionRenewalFailureRecoveryRefundAndCancellation()
    {
        var nov = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var ledger = new List<StripeBillingFact>
        {
            State("backfill:sub_0:1", "sub_0", "canceled", nov.AddDays(-40)),
            State("evt_trial", "sub_1", "trialing", nov.AddDays(2)),
            State("evt_trial_update", "sub_1", "trialing", nov.AddDays(3)),
            State("evt_active", "sub_1", "active", nov.AddDays(9), 2400),
            Money("evt_paid_nov", StripeBillingFactTypes.InvoicePaid, "in_nov", nov.AddDays(9), 2400),
            State("evt_trial_2", "sub_2", "trialing", nov.AddDays(30).AddDays(1), plan: PlanTiers.RecruiterPro),
            Money("evt_fail_dec", StripeBillingFactTypes.InvoicePaymentFailed, "in_dec", nov.AddDays(39), 2400),
            Money("evt_paid_dec", StripeBillingFactTypes.InvoicePaid, "in_dec", nov.AddDays(41), 2400),
            Money("evt_refund", StripeBillingFactTypes.Refund, "re_1", nov.AddDays(42), 1200, sub: null),
            State("evt_canceled", "sub_2", "canceled", nov.AddDays(42)),
        };

        var dashboard = await Sut(ledger).GetDashboardAsync(livemode: false, months: 3);

        Assert.Equal("test", dashboard.Mode);
        Assert.Equal(3, dashboard.Trend.Count);
        var prior = dashboard.Prior;
        Assert.Equal(nov, prior.PeriodStartUtc);
        Assert.Equal(1, prior.TrialsStarted);
        Assert.Equal(1, prior.PaidActive);
        Assert.Equal(2400, prior.ContractedMrrMinor);
        Assert.Equal(28800, prior.ContractedArrMinor);
        Assert.Equal(2400, Assert.Single(prior.Currencies).CashCollectedMinor);
        Assert.Equal(0, prior.Currencies[0].RefundsMinor);
        Assert.DoesNotContain("LEDGER_COVERAGE_PARTIAL", prior.Warnings);

        var current = dashboard.Current;
        Assert.Equal(Now, current.PeriodEndUtc);
        Assert.Equal(1, current.TrialsStarted);
        Assert.Equal(1, current.FailedPaymentInvoices);
        Assert.Equal(1, current.RecoveredPaymentInvoices);
        Assert.Equal(1, current.PaidActive);
        Assert.Equal(1200, current.Currencies[0].RefundsMinor);
        Assert.Equal(2400, current.Currencies[0].CashCollectedMinor);
        var pro = Assert.Single(current.Plans!, p => p.Plan == PlanTiers.Professional);
        Assert.Equal(2400, pro.CashCollectedMinorByCurrency["USD"]);
        Assert.Null(pro.AiCostMinor);
        Assert.Contains("AI_COST_DATA_UNAVAILABLE:USD", current.Warnings);
        Assert.Equal(nov.AddDays(42), current.DataFreshnessUtc);
    }

    [Fact]
    public async Task PeriodsBeforeTheLedgerStartedAreMarkedPartialNotZero()
    {
        var dec = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var dashboard = await Sut([State("evt_active", "sub_1", "active", dec, 2400)]).GetDashboardAsync(false, 2);

        Assert.Contains("LEDGER_COVERAGE_PARTIAL", dashboard.Prior.Warnings);
        Assert.Contains("CONTRACT_STATE_UNAVAILABLE", dashboard.Prior.Warnings);
        Assert.Null(dashboard.Prior.ContractedMrrMinor);
        Assert.Null(dashboard.Prior.TrialsStarted);
        Assert.Contains("LEDGER_COVERAGE_PARTIAL", dashboard.Current.Warnings);
    }

    [Fact]
    public async Task EmptyLedgerReportsUnknownRatherThanZero()
    {
        var dashboard = await Sut([]).GetDashboardAsync(false, 2);
        Assert.Null(dashboard.LedgerCoverageStartUtc);
        Assert.Null(dashboard.Current.ContractedMrrMinor);
        Assert.Null(dashboard.Current.PaidActive);
        Assert.Null(dashboard.Current.DataFreshnessUtc);
        Assert.Contains("CONTRACT_STATE_UNAVAILABLE", dashboard.Current.Warnings);
    }

    [Fact]
    public async Task OutOfOrderStatesUseStripeOccurrenceTime()
    {
        var dec = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        // The cancellation happened later but was recorded first; delivery order must not matter.
        var ledger = new List<StripeBillingFact>
        {
            State("backfill:sub_1:1", "sub_1", "active", dec, 2400),
            State("evt_z_canceled", "sub_1", "canceled", dec.AddDays(5)),
            State("evt_a_late_active", "sub_1", "active", dec.AddDays(1), 2400),
        };
        var dashboard = await Sut(ledger).GetDashboardAsync(false, 2);
        Assert.Equal(0, dashboard.Current.PaidActive);
        Assert.Equal(0, dashboard.Current.ContractedMrrMinor);
    }

    [Fact]
    public async Task AiCostIsSegmentedByPlanOnlyForFullyCoveredMonths()
    {
        var nov = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var dec = nov.AddMonths(1);
        var ledger = new List<StripeBillingFact>
        {
            State("backfill:sub_1:1", "sub_1", "active", nov.AddDays(-40), 2400),
            Money("evt_paid_nov", StripeBillingFactTypes.InvoicePaid, "in_nov", nov.AddDays(9), 2400),
        };
        var costs = new List<AiMonthlyPlanCost>
        {
            new(nov.AddMonths(-1), PlanTiers.Professional, 999_000, 10), // month capture began in: excluded
            new(nov, PlanTiers.Professional, 412_345, 900),              // $0.412345 -> 41 cents
            new(nov, PlanTiers.Free, 105_000, 300),
            new(dec, PlanTiers.Professional, null, 2),                    // an unpriced model call
        };

        var dashboard = await Sut(ledger, aiCosts: costs, aiCoverageStart: nov.AddMonths(-1).AddDays(12)).GetDashboardAsync(false, 3);

        var oct = dashboard.Trend[0];
        Assert.Null(Assert.Single(oct.Plans!).AiCostMinor);
        Assert.Contains("AI_COST_DATA_UNAVAILABLE", oct.Warnings);

        var prior = dashboard.Prior;
        var pro = Assert.Single(prior.Plans!, p => p.Plan == PlanTiers.Professional);
        Assert.Equal(41, pro.AiCostMinor);
        Assert.Equal(2400 - 41, pro.UsdCashLessAiCostMinor);
        var free = Assert.Single(prior.Plans!, p => p.Plan == PlanTiers.Free);
        Assert.Equal(11, free.AiCostMinor);
        Assert.Equal(-11, free.UsdCashLessAiCostMinor);
        Assert.Equal(52, Assert.Single(prior.Currencies).AiCostMinor);
        Assert.DoesNotContain("AI_COST_DATA_UNAVAILABLE:USD", prior.Warnings);

        var current = dashboard.Current;
        Assert.Null(Assert.Single(current.Plans!, p => p.Plan == PlanTiers.Professional).AiCostMinor);
        Assert.Contains("AI_COST_DATA_INCOMPLETE:USD", current.Warnings);
    }

    [Fact]
    public async Task ContributionSubtractsTaxRefundsFeesAndAiCostByPlan()
    {
        var nov = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var ledger = new List<StripeBillingFact>
        {
            State("backfill:sub_1:1", "sub_1", "active", nov.AddDays(-40), 2400),
            Money("evt_paid", StripeBillingFactTypes.InvoicePaid, "in_1", nov.AddDays(9), 2400) with { FeeMinor = 100, TaxMinor = 150 },
            Money("evt_refund", StripeBillingFactTypes.Refund, "re_1", nov.AddDays(10), 500, sub: "sub_1"),
        };
        var costs = new List<AiMonthlyPlanCost> { new(nov, PlanTiers.Professional, 412_345, 900) };

        var prior = (await Sut(ledger, aiCosts: costs, aiCoverageStart: nov.AddMonths(-2)).GetDashboardAsync(false, 2)).Prior;

        var usd = Assert.Single(prior.Currencies);
        Assert.Equal(100, usd.StripeFeesMinor);
        Assert.Equal(150, usd.TaxMinor);
        Assert.Equal(2400 - 150 - 500 - 100 - 41, usd.ContributionMinor);
        Assert.DoesNotContain("CONTRIBUTION_MARGIN_DATA_UNAVAILABLE:USD", prior.Warnings);
        var pro = Assert.Single(prior.Plans!);
        Assert.Equal(500, pro.UsdRefundsMinor);
        Assert.Equal(100, pro.UsdStripeFeesMinor);
        Assert.Equal(2400 - 150 - 500 - 100 - 41, pro.UsdContributionMinor);
    }

    [Fact]
    public async Task MissingStripeFeeKeepsContributionUnknown()
    {
        var nov = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var ledger = new List<StripeBillingFact>
        {
            State("backfill:sub_1:1", "sub_1", "active", nov.AddDays(-40), 2400),
            Money("evt_paid", StripeBillingFactTypes.InvoicePaid, "in_1", nov.AddDays(9), 2400) with { TaxMinor = 0 },
        };

        var prior = (await Sut(ledger, aiCosts: [], aiCoverageStart: nov.AddMonths(-2)).GetDashboardAsync(false, 2)).Prior;

        Assert.Null(Assert.Single(prior.Currencies).ContributionMinor);
        Assert.Contains("STRIPE_FEE_DATA_INCOMPLETE:USD", prior.Warnings);
        Assert.Contains("CONTRIBUTION_MARGIN_DATA_UNAVAILABLE:USD", prior.Warnings);
        Assert.Null(Assert.Single(prior.Plans!).UsdContributionMinor);
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
