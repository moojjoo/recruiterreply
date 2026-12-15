using RecruiterReply.Models;
using RecruiterReply.Repositories;

namespace RecruiterReply.Services;

public interface ISubscriptionEconomicsService
{
    /// <summary>True when the user may read aggregate billing economics.</summary>
    bool IsReportOwner(Guid userId);
    Task<SubscriptionEconomicsDashboard> GetDashboardAsync(bool livemode, int months, CancellationToken cancellationToken = default);
}

/// <summary>Owner dashboard: current month to date, prior month, monthly trend and data freshness.</summary>
public sealed record SubscriptionEconomicsDashboard(
    string Mode,
    DateTimeOffset GeneratedAtUtc,
    DateTimeOffset? LedgerCoverageStartUtc,
    SubscriptionEconomicsReport Current,
    SubscriptionEconomicsReport Prior,
    IReadOnlyList<SubscriptionEconomicsReport> Trend);

/// <summary>
/// Builds aggregate, owner-only revenue reports from the Stripe billing ledger. Stripe is the source of
/// truth for revenue; GA4 traffic is never joined. Reports carry no customer or payment identifiers.
/// </summary>
public sealed class SubscriptionEconomicsService : ISubscriptionEconomicsService
{
    public const int MaxMonths = 24;
    private readonly IStripeBillingLedger _ledger;
    private readonly IAiCostSource _aiCosts;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;

    public SubscriptionEconomicsService(IStripeBillingLedger ledger, IAiCostSource aiCosts, IConfiguration configuration, TimeProvider? timeProvider = null)
    {
        _ledger = ledger;
        _aiCosts = aiCosts;
        _configuration = configuration;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsReportOwner(Guid userId)
    {
        var configured = _configuration["Billing:ReportOwnerUserIds"];
        if (string.IsNullOrWhiteSpace(configured) || userId == Guid.Empty) return false;
        return configured.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(value => Guid.TryParse(value, out var owner) && owner == userId);
    }

    public async Task<SubscriptionEconomicsDashboard> GetDashboardAsync(bool livemode, int months, CancellationToken cancellationToken = default)
    {
        months = Math.Clamp(months, 2, MaxMonths);
        var now = _timeProvider.GetUtcNow().ToUniversalTime();
        var ledger = await _ledger.ListAsync(livemode, now, cancellationToken);
        var mode = livemode ? "live" : "test";
        var facts = ToEconomicsFacts(ledger, mode).ToList();
        var coverageStart = LedgerCoverageStart(ledger);
        var aiCoverageStart = await _aiCosts.CoverageStartAsync(cancellationToken);
        facts.AddRange(ToAiCostFacts(await _aiCosts.ListMonthlyAsync(now, cancellationToken), aiCoverageStart, mode));

        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var trend = new List<SubscriptionEconomicsReport>();
        for (var i = months - 1; i >= 0; i--)
        {
            var start = monthStart.AddMonths(-i);
            var end = i == 0 ? now : start.AddMonths(1);
            if (end <= start) end = start.AddTicks(1);
            trend.Add(Build(facts, start, end, mode, coverageStart, aiCoverageStart));
        }

        return new SubscriptionEconomicsDashboard(mode, now, coverageStart, trend[^1], trend[^2], trend);
    }

    private static SubscriptionEconomicsReport Build(
        IReadOnlyList<SubscriptionEconomicsFact> facts, DateTimeOffset start, DateTimeOffset end, string mode,
        DateTimeOffset? coverageStart, DateTimeOffset? aiCoverageStart)
    {
        var covered = coverageStart is not null && coverageStart <= start;
        var complete = new HashSet<SubscriptionEconomicsFactType>();
        if (covered)
        {
            complete.UnionWith([
                SubscriptionEconomicsFactType.ContractStarted, SubscriptionEconomicsFactType.InvoicePaid,
                SubscriptionEconomicsFactType.Refund, SubscriptionEconomicsFactType.PaymentFailed,
                SubscriptionEconomicsFactType.TrialStarted,
            ]);
        }
        if (aiCoverageStart is not null && aiCoverageStart <= start) complete.Add(SubscriptionEconomicsFactType.AiCost);
        var report = SubscriptionEconomicsReportBuilder.Build(facts, new SubscriptionEconomicsPeriod(start, end, mode, complete));
        return covered ? report : report with
        {
            Warnings = report.Warnings.Append("LEDGER_COVERAGE_PARTIAL").Order(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>
    /// The ledger is complete from the earliest backfill snapshot onward when a Stripe backfill ran,
    /// because a backfill records all paid invoices and refunds. Otherwise it is complete only from
    /// the first recorded webhook, and earlier periods stay partial.
    /// </summary>
    public static DateTimeOffset? LedgerCoverageStart(IReadOnlyList<StripeBillingFact> ledger)
    {
        if (ledger.Count == 0) return null;
        var backfills = ledger.Where(f => f.StripeEventId.StartsWith("backfill:", StringComparison.Ordinal)
            && f.FactType == StripeBillingFactTypes.SubscriptionState).ToList();
        return backfills.Count > 0 ? DateTimeOffset.MinValue : ledger.Min(f => f.OccurredAt);
    }

    /// <summary>
    /// AI cost facts for whole UTC months recorded from their start. A month in which cost capture began
    /// is left out, so a partial month shows as unknown rather than understated. Costs are in USD cents.
    /// </summary>
    public static IEnumerable<SubscriptionEconomicsFact> ToAiCostFacts(
        IReadOnlyList<AiMonthlyPlanCost> monthly, DateTimeOffset? coverageStart, string mode) =>
        monthly
            .Where(m => coverageStart is not null && coverageStart <= m.MonthStartUtc)
            .Select(m => new SubscriptionEconomicsFact(
                $"ai:{m.MonthStartUtc:yyyy-MM}:{m.Plan}", $"ai:{m.MonthStartUtc:yyyy-MM}:{m.Plan}", "",
                SubscriptionEconomicsFactType.AiCost, m.MonthStartUtc, mode, m.Plan, "usd",
                m.CostMicroUsd is null ? null : (long)Math.Round(m.CostMicroUsd.Value / 10_000m, MidpointRounding.AwayFromZero)));

    public static IReadOnlyList<SubscriptionEconomicsFact> ToEconomicsFacts(IReadOnlyList<StripeBillingFact> ledger, string mode)
    {
        var planBySubscription = ledger
            .Where(f => f.FactType == StripeBillingFactTypes.SubscriptionState && f.SubscriptionId is not null && f.Plan is not null and not "unknown")
            .GroupBy(f => f.SubscriptionId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.OccurredAt).Last().Plan!, StringComparer.Ordinal);
        string PlanFor(string? subscriptionId) =>
            subscriptionId is not null && planBySubscription.TryGetValue(subscriptionId, out var plan) ? plan : "unknown";

        var trialStarted = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SubscriptionEconomicsFact>();
        foreach (var fact in ledger.OrderBy(f => f.OccurredAt).ThenBy(f => f.StripeEventId, StringComparer.Ordinal))
        {
            var currency = fact.Currency ?? "";
            switch (fact.FactType)
            {
                case StripeBillingFactTypes.SubscriptionState:
                    var paid = StripeBillingFactMapper.IsPaidActive(fact.SubscriptionStatus);
                    result.Add(new(fact.StripeEventId, fact.ObjectId, fact.SubscriptionId ?? fact.ObjectId,
                        paid ? SubscriptionEconomicsFactType.ContractStarted : SubscriptionEconomicsFactType.ContractEnded,
                        fact.OccurredAt, mode, fact.Plan ?? "unknown", currency,
                        ContractedMonthlyAmountMinor: paid ? fact.ContractedMonthlyMinor : null));
                    if (fact.SubscriptionStatus == "trialing" && trialStarted.Add(fact.ObjectId))
                    {
                        result.Add(new(fact.StripeEventId + ":trial", fact.ObjectId, fact.ObjectId,
                            SubscriptionEconomicsFactType.TrialStarted, fact.OccurredAt, mode, fact.Plan ?? "unknown", currency));
                    }
                    break;
                case StripeBillingFactTypes.InvoicePaid:
                    result.Add(new(fact.StripeEventId, fact.ObjectId, fact.SubscriptionId ?? "", SubscriptionEconomicsFactType.InvoicePaid,
                        fact.OccurredAt, mode, PlanFor(fact.SubscriptionId), currency, fact.AmountMinor,
                        FeeMinor: fact.FeeMinor, TaxMinor: fact.TaxMinor));
                    break;
                case StripeBillingFactTypes.InvoicePaymentFailed:
                    result.Add(new(fact.StripeEventId, fact.ObjectId, fact.SubscriptionId ?? "", SubscriptionEconomicsFactType.PaymentFailed,
                        fact.OccurredAt, mode, PlanFor(fact.SubscriptionId), currency, fact.AmountMinor));
                    break;
                case StripeBillingFactTypes.Refund:
                    result.Add(new(fact.StripeEventId, fact.ObjectId, fact.SubscriptionId ?? "", SubscriptionEconomicsFactType.Refund,
                        fact.OccurredAt, mode, PlanFor(fact.SubscriptionId), currency, fact.AmountMinor));
                    break;
            }
        }
        return result;
    }
}
