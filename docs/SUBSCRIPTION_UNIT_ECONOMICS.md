# Subscription unit economics contract

This document defines the reporting contract for issue #655. Stripe-authoritative billing facts and application-authoritative usage facts remain separate from consented GA4 analytics. Dev, Test, and Production data must never be combined. Reporting windows are half-open UTC intervals: `[start, end)`.

## Metric definitions

| Metric | Definition and source |
| --- | --- |
| Contracted MRR | Sum of normalized monthly recurring contract value for paid subscriptions active at period end. Divide annual contract value by 12; invoice cash is not MRR. Exclude trials, free, canceled, incomplete, and zero-value contracts. |
| Contracted ARR | Contracted MRR multiplied by 12. |
| Paid active | Distinct paid subscriptions active at period end from latest durable subscription state; never infer from a checkout redirect or invoice count. |
| Trials | Distinct subscriptions entering trial during the period from verified lifecycle event time. |
| Activation | Eligible trial accounts completing the versioned activation event within its window, divided by eligible trial accounts. GA4 is directional only because consent excludes part of the population. |
| Trial-to-paid | Trials whose first positive paid subscription invoice occurs in the conversion window, divided by eligible ended trials. Exclude trial and zero-dollar invoices. |
| Logo churn | Paid subscriptions ending in the period divided by paid subscriptions active at period start. |
| NRR | Opening recurring revenue plus expansion, less contraction and churn, divided by opening recurring revenue for the same cohort and currency. Do not use invoice collections. |
| ARPPU | Recognized subscription revenue divided by distinct paid accounts in the same period and currency. |
| Refunds | Verified Stripe refund amount created in the period, separately by currency. |
| Failed-payment recovery | Failed subscription invoices later paid in the recovery window, divided by eligible failed subscription invoices, joined by invoice ID. |
| AI cost/customer | Attributed model cost divided by eligible active customers, segmented by plan and currency, using model/token usage and a versioned price table. |
| Contribution margin | Reported on a cash basis: cash collected less tax included in those payments, refunds, Stripe processing fees, and AI cost. Annual prepayments count when collected. Refunds are subtracted gross of any tax they return, which slightly understates margin. If any component is unknown, the result is unknown. A recognized-revenue version needs revenue deferral and is not built. |
| CAC | Eligible acquisition spend divided by newly acquired paying customers under a documented attribution window. |

Cash collected is separate from contracted MRR/ARR. Different currencies are never summed without an explicit, versioned foreign-exchange policy.

## Source of truth and ledger

Stripe is the source of truth for revenue. Every signed Stripe webhook the app handles is reduced to one row in `stripe_billing_events` (migration `20261214200000_AddStripeBillingEvents`, additive). A row holds the Stripe event ID, event type, Stripe mode (`livemode`), the Stripe event's own creation time in UTC (`occurred_at`), the fact type, the Stripe object ID, the subscription ID, subscription status, plan, currency, amount, and normalized monthly contract value. It holds no customer ID, email, payment method, or raw payload.

| Stripe event | Ledger fact | Changes entitlements? |
| --- | --- | --- |
| `customer.subscription.created` / `.updated` / `.deleted` | `subscription_state` (deleted is recorded as `canceled`) | updated and deleted do; created does not |
| `invoice.paid` (positive, paid, subscription invoice only) | `invoice_paid` | no |
| `invoice.payment_failed` (subscription invoice) | `invoice_payment_failed` | no |
| `refund.created` (not failed or canceled) | `refund` | no |
| `checkout.session.completed` | none: checkout completion is not revenue | yes |

Deduplication and ordering:

- The event ID is the primary key, so a retried or concurrent delivery is stored once.
- `invoice_paid` and `refund` are also unique by Stripe object ID, so the same invoice under two event IDs, or from a backfill, counts once.
- A row is written only after the entitlement change succeeds. If that fails, the webhook returns an error, Stripe retries, and the retry records the fact.
- Reports order subscription state by Stripe occurrence time, not delivery time, so a late `active` update cannot undo a later cancellation.

Contract value: monthly prices count at face value and annual prices are divided by 12. If a subscription has a discount or an unsupported interval, its value is unknown (`CONTRACT_VALUE_INCOMPLETE`) rather than overstated. Paid active means Stripe status `active` or `past_due`. Trials and other states carry no contract value.

## Owner dashboard

`GET /api/billing/economics?months=6` (2–24 months) returns the current month to date, the prior month, a monthly trend, the ledger coverage start, and data freshness (latest Stripe occurrence time). `POST /api/billing/economics/backfill` records current Stripe state for every subscription plus all paid subscription invoices and refunds, so history before the ledger existed is covered. It is safe to repeat. The frontend page is `/owner/revenue`.

Access: only user IDs listed in `Billing:ReportOwnerUserIds` (comma-separated, set in the environment's AWS secret). Everyone else gets 404. Responses are aggregates only. The report uses the Stripe mode of `Stripe:SecretKey`, so a Dev database never reports live data and the reverse.

Truthfulness rules: a period that starts before the ledger's coverage carries `LEDGER_COVERAGE_PARTIAL` and keeps unknown values unknown. Once covered, an empty sum is a true zero. Unknown values show as "Unknown" in the UI, never as 0.

## Calculator behavior

The deterministic calculator filters one environment; deduplicates webhook and invoice/refund IDs; orders lifecycle state by occurrence time; keeps cash separate from recurring value; reports currencies separately; refuses to sum MRR across currencies (`CONTRACT_MULTIPLE_CURRENCIES`); counts trials started, failed subscription invoices and how many were paid by period end; and breaks paid active, MRR and cash down by plan.

The cash subtotal (cash less refunds less AI cost) is not contribution margin. Contribution margin stays unknown until recognized revenue, Stripe fees, and defined variable costs exist.

## AI cost capture

Every OpenAI call records its billed tokens in `ai_usage_costs` (migration `20261214210000_AddAiUsageCosts`, additive): UTC time, user ID, the user's plan at call time, feature, model, input and output tokens, cost in micro-USD and the price-table version. No prompt, response or user content is stored. Recording never blocks or fails the feature.

- Attribution: a request middleware attributes calls to the signed-in user; the Gmail pipeline attributes calls to the mailbox owner. Calls without a user are recorded as plan `unknown`.
- Prices: `AiModelPrices` holds a versioned table (`openai-2026-12-14`: gpt-4.1-mini $0.40 input / $1.60 output per 1M tokens, standard uncached). Override per model with `AiCost:Prices:{model}:InputUsdPerMillion` / `:OutputUsdPerMillion` and set `AiCost:PriceVersion`. A model with no price stores a null cost, and its month shows `AI_COST_DATA_INCOMPLETE`. Cached-input discounts are not applied, so cost can be slightly overstated.
- Reporting: costs are summed per UTC month and plan, then rounded to cents. The month in which capture began is left out, so it shows as unknown instead of understated. Free-plan AI cost is shown as its own plan.
- Per plan, the report shows AI cost and `usdCashLessAiCostMinor` (USD cash collected less AI cost). That is a gross figure before refunds and Stripe fees, not contribution margin.

## Stripe fees, tax and refunds by plan

- On each paid invoice the app looks up its invoice payments and reads the Stripe processing fee from the charge's balance transaction (`fee_minor`). Tax included in the invoice comes from `total_taxes` (`tax_minor`). Both columns are additive (migration `20261215180000_AddStripeBillingFeesAndTax`).
- Each refund is linked to its subscription through the refunded payment intent's invoice, so refunds now count against the right plan.
- If a lookup fails, the value stays unknown and the month shows `STRIPE_FEE_DATA_INCOMPLETE` or `TAX_DATA_INCOMPLETE` until a later delivery or the owner's "Sync history from Stripe" fills it. Known values are never overwritten.
- Stripe Billing and Stripe Tax usage fees are billed separately and not in balance transactions, so they are not included yet.

## Current gaps

- Stripe Billing and Stripe Tax usage fees, and any other variable costs, are not in contribution.
- Activation, NRR, ARPPU, CAC and recognized revenue are defined above but not computed yet.
- Owner validation of figures against the Stripe Dashboard and OpenAI usage.

## Remaining delivery slices

1. Stripe Billing and Tax usage fees, from Stripe's monthly fee invoices.
2. Activation, NRR, ARPPU and CAC once their sources exist.
3. Owner validation of figures.

GA4 stays production-host-only, consent-aware, and non-authoritative for revenue. Analytics and reports must not contain payment credentials, raw webhook payloads, customer content, or full payment identifiers.
