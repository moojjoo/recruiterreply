namespace RecruiterReply.Models;

public enum SubscriptionEconomicsFactType { ContractStarted, ContractEnded, InvoicePaid, Refund, AiCost, PaymentFailed, TrialStarted }

public sealed record SubscriptionEconomicsFact(
    string EventId, string ObjectId, string SubscriptionId, SubscriptionEconomicsFactType Type,
    DateTimeOffset OccurredAt, string Environment, string Plan, string Currency,
    long? AmountMinor = null, long? ContractedMonthlyAmountMinor = null);

/// <param name="CompleteSources">
/// Fact types whose source is complete for the period. An empty sum of a complete source is a true zero;
/// any other missing source stays unknown and produces a warning.
/// </param>
public sealed record SubscriptionEconomicsPeriod(
    DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Environment,
    IReadOnlySet<SubscriptionEconomicsFactType>? CompleteSources = null);

/// <summary>
/// Per-plan view. AI cost is USD and null when unknown. UsdCashLessAiCostMinor is USD cash collected less
/// AI cost: a gross figure before refunds, Stripe fees and other costs, not contribution margin.
/// </summary>
public sealed record PlanEconomics(
    string Plan, int PaidActive, long? ContractedMrrMinor,
    IReadOnlyDictionary<string, long> CashCollectedMinorByCurrency, long? AiCostMinor,
    long? UsdCashLessAiCostMinor = null);

public sealed record CurrencyEconomics(
    string Currency, long? CashCollectedMinor, long? RefundsMinor,
    long? AiCostMinor, long? ContributionMinor,
    long? CashLessRefundsAndAiCostMinor = null);

public sealed record SubscriptionEconomicsReport(
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    string Environment,
    long? ContractedMrrMinor,
    long? ContractedArrMinor,
    int? PaidActive,
    IReadOnlyList<CurrencyEconomics> Currencies,
    DateTimeOffset? DataFreshnessUtc,
    IReadOnlyList<string> Warnings,
    int? TrialsStarted = null,
    int? FailedPaymentInvoices = null,
    int? RecoveredPaymentInvoices = null,
    IReadOnlyList<PlanEconomics>? Plans = null);
