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
| Contribution margin | Recognized revenue less refunds, Stripe fees, AI cost, and defined variable costs. If any component is unavailable, the result is unknown. |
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

## Current gaps

- AI cost: `usage_records` stores feature counts only, not model, tokens or cost, so AI cost and margin by plan are reported as unknown (`AI_COST_DATA_UNAVAILABLE`). Capturing per-call token usage with a versioned price table is the next slice.
- Refunds are not yet attributed to a plan (shown under "unknown plan").
- Activation, NRR, ARPPU, CAC and recognized revenue are defined above but not computed yet.

## Remaining delivery slices

1. Model/token cost capture and a versioned cost table, then AI cost and margin by plan.
2. Refund-to-plan attribution through the refunded invoice.
3. Activation, NRR, ARPPU and CAC once their sources exist.
4. Owner validation of figures against the Stripe Dashboard.

GA4 stays production-host-only, consent-aware, and non-authoritative for revenue. Analytics and reports must not contain payment credentials, raw webhook payloads, customer content, or full payment identifiers.
