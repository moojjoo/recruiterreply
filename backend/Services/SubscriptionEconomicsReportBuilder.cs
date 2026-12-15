using RecruiterReply.Models;

namespace RecruiterReply.Services;

public static class SubscriptionEconomicsReportBuilder
{
    public static SubscriptionEconomicsReport Build(IEnumerable<SubscriptionEconomicsFact> facts, SubscriptionEconomicsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (period.StartUtc.Offset != TimeSpan.Zero || period.EndUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Reporting periods must use UTC offsets.", nameof(period));
        if (period.StartUtc >= period.EndUtc)
            throw new ArgumentException("Reporting period start must precede end.", nameof(period));

        var warnings = new List<string>();
        var candidates = facts.Where(f => f.Environment == period.Environment).ToList();
        if (candidates.Any(f => f.OccurredAt.Offset != TimeSpan.Zero)) warnings.Add("NON_UTC_EVENT_EXCLUDED");
        candidates = candidates.Where(f => f.OccurredAt.Offset == TimeSpan.Zero)
            .OrderBy(f => f.OccurredAt).ThenBy(f => f.EventId, StringComparer.Ordinal).ToList();

        if (candidates.Count != candidates.DistinctBy(f => f.EventId, StringComparer.Ordinal).Count())
            warnings.Add("DUPLICATE_EVENT_IGNORED");
        candidates = candidates.DistinctBy(f => f.EventId, StringComparer.Ordinal).ToList();

        var duplicateObjects = candidates
            .Where(f => f.Type is SubscriptionEconomicsFactType.InvoicePaid or SubscriptionEconomicsFactType.Refund)
            .GroupBy(f => new { f.Type, f.ObjectId }).Where(g => g.Count() > 1)
            .SelectMany(g => g.Skip(1).Select(f => f.EventId)).ToHashSet(StringComparer.Ordinal);
        if (duplicateObjects.Count > 0) warnings.Add("DUPLICATE_BILLING_OBJECT_IGNORED");
        candidates = candidates.Where(f => !duplicateObjects.Contains(f.EventId)).ToList();

        var latestContracts = candidates
            .Where(f => f.Type is SubscriptionEconomicsFactType.ContractStarted or SubscriptionEconomicsFactType.ContractEnded)
            .Where(f => f.OccurredAt < period.EndUtc)
            .GroupBy(f => f.SubscriptionId, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(f => f.OccurredAt).ThenByDescending(f => f.EventId, StringComparer.Ordinal).First()).ToList();

        long? mrr = null;
        int? paidActive = null;
        var active = latestContracts.Where(f => f.Type == SubscriptionEconomicsFactType.ContractStarted).ToList();
        var contractsComplete = IsComplete(period, SubscriptionEconomicsFactType.ContractStarted);
        if (latestContracts.Count == 0 && !contractsComplete) warnings.Add("CONTRACT_STATE_UNAVAILABLE");
        else
        {
            paidActive = active.Count;
            if (active.Any(f => f.ContractedMonthlyAmountMinor is null)) warnings.Add("CONTRACT_VALUE_INCOMPLETE");
            else if (active.Select(f => f.Currency.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Count() > 1)
                warnings.Add("CONTRACT_MULTIPLE_CURRENCIES");
            else mrr = active.Sum(f => f.ContractedMonthlyAmountMinor!.Value);
        }

        var periodFacts = candidates.Where(f => f.OccurredAt >= period.StartUtc && f.OccurredAt < period.EndUtc).ToList();
        var currencies = periodFacts
            .Where(f => f.Type is SubscriptionEconomicsFactType.InvoicePaid or SubscriptionEconomicsFactType.Refund or SubscriptionEconomicsFactType.AiCost)
            .Select(f => f.Currency.ToUpperInvariant()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(c => BuildCurrency(c, periodFacts, period, warnings)).ToList();
        if (currencies.Count > 1) warnings.Add("MULTIPLE_CURRENCIES_REPORTED_SEPARATELY");

        int? trials = IsComplete(period, SubscriptionEconomicsFactType.TrialStarted)
            ? periodFacts.Where(f => f.Type == SubscriptionEconomicsFactType.TrialStarted)
                .Select(f => f.SubscriptionId).Distinct(StringComparer.Ordinal).Count()
            : null;

        int? failed = null, recovered = null;
        if (IsComplete(period, SubscriptionEconomicsFactType.PaymentFailed))
        {
            // Failed subscription invoices in the period, and how many of them were paid before period end.
            var failedInvoices = periodFacts.Where(f => f.Type == SubscriptionEconomicsFactType.PaymentFailed)
                .Select(f => f.ObjectId).ToHashSet(StringComparer.Ordinal);
            var paidInvoices = candidates.Where(f => f.Type == SubscriptionEconomicsFactType.InvoicePaid && f.OccurredAt < period.EndUtc)
                .Select(f => f.ObjectId).ToHashSet(StringComparer.Ordinal);
            failed = failedInvoices.Count;
            recovered = failedInvoices.Count(paidInvoices.Contains);
        }

        if (!IsComplete(period, SubscriptionEconomicsFactType.AiCost)
            && !periodFacts.Any(f => f.Type == SubscriptionEconomicsFactType.AiCost))
            warnings.Add("AI_COST_DATA_UNAVAILABLE");

        var plans = active.Select(f => f.Plan)
            .Concat(periodFacts.Where(f => f.Type is SubscriptionEconomicsFactType.InvoicePaid or SubscriptionEconomicsFactType.AiCost
                or SubscriptionEconomicsFactType.Refund).Select(f => f.Plan))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(plan =>
            {
                var planActive = active.Where(f => f.Plan == plan).ToList();
                long? planMrr = mrr is null || planActive.Any(f => f.ContractedMonthlyAmountMinor is null)
                    ? null : planActive.Sum(f => f.ContractedMonthlyAmountMinor!.Value);
                var cash = periodFacts.Where(f => f.Type == SubscriptionEconomicsFactType.InvoicePaid && f.Plan == plan && f.AmountMinor.HasValue)
                    .GroupBy(f => f.Currency.ToUpperInvariant(), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Sum(f => f.AmountMinor!.Value), StringComparer.Ordinal);
                var planCosts = periodFacts.Where(f => f.Type == SubscriptionEconomicsFactType.AiCost && f.Plan == plan).ToList();
                long? planAiCost = IsComplete(period, SubscriptionEconomicsFactType.AiCost) || planCosts.Count > 0
                    ? (planCosts.Any(f => !f.AmountMinor.HasValue) ? null : planCosts.Sum(f => f.AmountMinor!.Value))
                    : null;
                long? cashLessAi = null;
                if (planAiCost is not null && IsComplete(period, SubscriptionEconomicsFactType.InvoicePaid))
                    cashLessAi = cash.GetValueOrDefault("USD") - planAiCost.Value;

                var usdFacts = periodFacts.Where(f => f.Plan == plan && f.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase)).ToList();
                var usdInvoices = usdFacts.Where(f => f.Type == SubscriptionEconomicsFactType.InvoicePaid).ToList();
                var usdRefunds = usdFacts.Where(f => f.Type == SubscriptionEconomicsFactType.Refund).ToList();
                long? planRefunds = IsComplete(period, SubscriptionEconomicsFactType.Refund) && usdRefunds.All(f => f.AmountMinor.HasValue)
                    ? usdRefunds.Sum(f => f.AmountMinor!.Value) : null;
                long? planFees = IsComplete(period, SubscriptionEconomicsFactType.InvoicePaid) && usdInvoices.All(f => f.FeeMinor.HasValue)
                    ? usdInvoices.Sum(f => f.FeeMinor!.Value) : null;
                long? planTax = usdInvoices.All(f => f.TaxMinor.HasValue) ? usdInvoices.Sum(f => f.TaxMinor!.Value) : null;
                long? planContribution = cashLessAi is not null && planRefunds is not null && planFees is not null && planTax is not null
                    ? cashLessAi.Value - planTax.Value - planRefunds.Value - planFees.Value : null;
                return new PlanEconomics(plan, planActive.Count, planMrr, cash, planAiCost, cashLessAi,
                    planRefunds, planFees, planContribution);
            }).ToList();

        return new(period.StartUtc, period.EndUtc, period.Environment, mrr,
            mrr is null ? (long?)null : checked(mrr.Value * 12), paidActive, currencies,
            candidates.Count == 0 ? null : candidates.Max(f => f.OccurredAt),
            warnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            trials, failed, recovered, plans);
    }

    private static bool IsComplete(SubscriptionEconomicsPeriod period, SubscriptionEconomicsFactType type) =>
        period.CompleteSources?.Contains(type) == true;

    private static CurrencyEconomics BuildCurrency(string currency, IReadOnlyList<SubscriptionEconomicsFact> facts,
        SubscriptionEconomicsPeriod period, ICollection<string> warnings)
    {
        var relevant = facts.Where(f => f.Currency.Equals(currency, StringComparison.OrdinalIgnoreCase)).ToList();
        var invoices = relevant.Where(f => f.Type == SubscriptionEconomicsFactType.InvoicePaid).ToList();
        var refunds = relevant.Where(f => f.Type == SubscriptionEconomicsFactType.Refund).ToList();
        var costs = relevant.Where(f => f.Type == SubscriptionEconomicsFactType.AiCost).ToList();
        long? cash = SumIfComplete(invoices, "CASH", currency, IsComplete(period, SubscriptionEconomicsFactType.InvoicePaid), warnings);
        long? refundTotal = SumIfComplete(refunds, "REFUND", currency, IsComplete(period, SubscriptionEconomicsFactType.Refund), warnings);
        long? costTotal = SumIfComplete(costs, "AI_COST", currency, IsComplete(period, SubscriptionEconomicsFactType.AiCost), warnings);
        long? cashSubtotal = cash.HasValue && refundTotal.HasValue && costTotal.HasValue
            ? checked(cash.Value - refundTotal.Value - costTotal.Value) : null;

        long? fees = null, tax = null;
        if (cash.HasValue)
        {
            if (invoices.Any(f => !f.FeeMinor.HasValue)) warnings.Add($"STRIPE_FEE_DATA_INCOMPLETE:{currency}");
            else fees = invoices.Sum(f => f.FeeMinor!.Value);
            if (invoices.Any(f => !f.TaxMinor.HasValue)) warnings.Add($"TAX_DATA_INCOMPLETE:{currency}");
            else tax = invoices.Sum(f => f.TaxMinor!.Value);
        }

        // Cash basis: refunds are subtracted gross of any tax they return, so a refund of a taxed invoice
        // understates contribution slightly rather than overstating it.
        long? contribution = cashSubtotal.HasValue && fees.HasValue && tax.HasValue
            ? checked(cashSubtotal.Value - fees.Value - tax.Value) : null;
        if (contribution is null) warnings.Add($"CONTRIBUTION_MARGIN_DATA_UNAVAILABLE:{currency}");
        return new(currency, cash, refundTotal, costTotal, contribution,
            CashLessRefundsAndAiCostMinor: cashSubtotal, StripeFeesMinor: fees, TaxMinor: tax);
    }

    private static long? SumIfComplete(IReadOnlyList<SubscriptionEconomicsFact> facts, string name, string currency,
        bool sourceComplete, ICollection<string> warnings)
    {
        if (facts.Count == 0 && sourceComplete) return 0;
        if (facts.Count == 0) { warnings.Add($"{name}_DATA_UNAVAILABLE:{currency}"); return null; }
        if (facts.Any(f => !f.AmountMinor.HasValue)) { warnings.Add($"{name}_DATA_INCOMPLETE:{currency}"); return null; }
        return facts.Sum(f => f.AmountMinor!.Value);
    }
}
