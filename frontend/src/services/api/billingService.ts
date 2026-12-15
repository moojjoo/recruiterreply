import apiClient from "./apiClient";
import { SubscriptionTier, UsageStatus } from "../../types/index";

export type BillingInterval = "month" | "year";

export const billingService = {
  createCheckoutSession: (tier: SubscriptionTier, interval: BillingInterval = "month") =>
    apiClient.post<{ url: string }>("/billing/checkout-session", { tier, interval }),

  upgradeToRecruiterPro: (interval: BillingInterval = "month") =>
    apiClient.post<{ status: "pending" | "checkout_required"; tier: SubscriptionTier; url?: string | null }>(
      "/billing/upgrade-recruiter-pro",
      { interval },
    ),

  getPlans: () =>
    apiClient.get<{ plans: Array<{ tier: SubscriptionTier; unitAmount: number | null; currency: string; interval: BillingInterval; intervalCount?: number | null; trialPeriodDays: number }> }>("/billing/plans"),

  createPortalSession: () =>
    apiClient.post<{ url: string }>("/billing/portal-session"),

  cancelSubscription: () =>
    apiClient.post("/billing/cancel-subscription"),

  claimCancellationEvent: async (eventId: string) =>
    (await apiClient.post<{ claimed: boolean }>("/billing/cancellation-event/claim", { eventId })).data.claimed,

  getUsage: () => apiClient.get<UsageStatus>("/billing/usage"),
};

export interface CurrencyEconomics {
  currency: string;
  cashCollectedMinor: number | null;
  refundsMinor: number | null;
  aiCostMinor: number | null;
  contributionMinor: number | null;
  cashLessRefundsAndAiCostMinor: number | null;
  stripeFeesMinor: number | null;
  taxMinor: number | null;
}

export interface PlanEconomics {
  plan: string;
  paidActive: number;
  contractedMrrMinor: number | null;
  cashCollectedMinorByCurrency: Record<string, number>;
  aiCostMinor: number | null;
  usdCashLessAiCostMinor: number | null;
  usdRefundsMinor: number | null;
  usdStripeFeesMinor: number | null;
  usdContributionMinor: number | null;
}

export interface SubscriptionEconomicsReport {
  periodStartUtc: string;
  periodEndUtc: string;
  environment: string;
  contractedMrrMinor: number | null;
  contractedArrMinor: number | null;
  paidActive: number | null;
  currencies: CurrencyEconomics[];
  dataFreshnessUtc: string | null;
  warnings: string[];
  trialsStarted: number | null;
  failedPaymentInvoices: number | null;
  recoveredPaymentInvoices: number | null;
  plans: PlanEconomics[] | null;
}

export interface SubscriptionEconomicsDashboard {
  mode: "live" | "test";
  generatedAtUtc: string;
  ledgerCoverageStartUtc: string | null;
  current: SubscriptionEconomicsReport;
  prior: SubscriptionEconomicsReport;
  trend: SubscriptionEconomicsReport[];
}

/** Owner-only aggregate revenue reconciliation. Other users get 404. */
export const billingEconomicsService = {
  getDashboard: (months = 6) =>
    apiClient.get<SubscriptionEconomicsDashboard>("/billing/economics", { params: { months } }),
  backfill: () =>
    apiClient.post<{ subscriptionStates: number; paidInvoices: number; refunds: number }>("/billing/economics/backfill"),
};
