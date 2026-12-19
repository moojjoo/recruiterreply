# v1.0.0 hosted Checkout verification plan (Dev) — #931

Planning and preparation for #931 under #653. This document grants no approval to change live Stripe, Test, Production, workflows or infrastructure. Keep credentials, signing secrets, full Stripe identifiers and customer data out of GitHub.

- Prepared: 2026-12-19 UTC, read-only, against `origin/main` `32ddde91`.
- Prior evidence reused: #653 billing row (Dev source `1b14245a`), [PR #692](https://github.com/moojjoo/recruiterreply/pull/692) test-clock evidence, [BILLING_DEV_VALIDATION.md](BILLING_DEV_VALIDATION.md), [STRIPE_WEBHOOK_SANDBOX_RUNBOOK.md](STRIPE_WEBHOOK_SANDBOX_RUNBOOK.md).

## 1. Initial sandbox isolation evidence (read-only, 2026-12-19)

| Check | Result |
| --- | --- |
| Stripe account used | `RecruiterReply-Dev` (`acct_1UPU…`), `livemode=false`. The other connected account is live and was not queried. |
| Webhook endpoints | Exactly one: `we_1UUH…`, enabled, `livemode=false`, API `2025-04-30.basil`, URL `https://api-dev.recruiterreply.com/api/billing/webhook`. |
| Enabled events | `checkout.session.completed`, `customer.subscription.updated`, `customer.subscription.deleted`, `invoice.paid` (4). See gap G1. |
| Products | Professional `prod_VVHr…`, RecruiterPro `prod_VVI1…`, both test mode, tax code `txcd_10103001`. |
| Approved prices (issue 544 metadata, tax-inclusive, USD) | Professional $24/mo `price_…LO7Y5mEI`, $229/yr `price_…5TH1GUr7`; Recruiter Pro $49/mo `price_…OYcyMWmx`, $469/yr `price_…XGK5orp2`. The authenticated Dev catalog test asserts these amounts, so Dev config maps to them. |
| Legacy active prices | Professional $19/mo and RecruiterPro $149/mo (no metadata) are still active. They are not served by the catalog. See gap G6. |
| Most recent Checkout Session | The `1b14245a` session: Professional, `status=expired`, `payment_status=unpaid`, no subscription. Success URL `https://dev.recruiterreply.com/dashboard?checkout=success`, cancel URL `…/pricing?checkout=cancelled`, automatic tax on, billing address required. |
| Subscriptions in the sandbox | `GET /v1/subscriptions?status=all` returned 0. Test-clock subscriptions are not included in that list. |

The initial inventory was read-only. See G1 for the separately authorized Dev update.

## 2. Account preconditions

### Dedicated account: `dev-smoke@…`

| Precondition | Status | How it was confirmed |
| --- | --- | --- |
| No Stripe customer in the Dev sandbox | **No email match** | `GET /v1/customers?email=…` and `customers/search email~"dev-smoke"` both returned 0. |
| No Stripe subscription | **Open** | No email match. Verify the signed-in mapping and absence of an active subscription before proceeding. |
| App row is `subscription_tier='free'`, no Stripe IDs | **Open** | This needs the safe DB read below and a signed-in `GET /api/billing/usage`. Neither ran here. |
| Can sign in to Dev | **Open** | The credentials are in GitHub Dev environment secrets. The owner or a protected workflow must sign in. |

Important: Dev sets `Usage__QuotaExemptEmails=${DEV_SMOKE_EMAIL_DEV}` (#855). The dev-smoke account therefore **skips quota enforcement** on every tier. `GET /api/billing/usage` still reports tier-based `limit` values, so compare those values. Do not try to prove the upgrade by exhausting quotas. See gap G3.

Safe pre-read. Run it read-only on the Dev database through the approved Dev host access. It returns no identifiers:

```sql
SELECT subscription_tier,
       subscription_status,
       stripe_customer_id IS NOT NULL      AS has_customer,
       stripe_subscription_id IS NOT NULL  AS has_subscription,
       subscription_cancel_at_period_end,
       subscription_current_period_end
FROM users
WHERE lower(email) = lower(:dev_smoke_email);
```

Expected before the run: `free`, status `NULL` or `canceled`, `has_customer=false`, `has_subscription=false`. After cleanup expect `has_customer=true` with the retained sandbox customer and no active subscription. If `has_customer=true` with no Stripe customer, the app replaces the stale customer during Checkout (`EnsureStripeCustomerAsync`), which is acceptable. If `has_subscription=true` or the tier is not `free`, **stop** and report.

### Control account

Default: the existing authenticated Playwright QA user (the `PLAYWRIGHT_*` Dev secrets). It never starts Checkout. Record its `subscriptionTier` and `usage[].limit` from `GET /api/billing/usage` before and after the run (or the same safe SQL keyed by its email). The owner can choose a different Dev user. Either way, the control must not be dev-smoke and must not have a Stripe subscription.

## 3. Code path traced (`origin/main` `32ddde91`)

| Step | Implementation | Unit / integration coverage |
| --- | --- | --- |
| Checkout creation | `POST /api/billing/checkout-session` (`[Authorize]`) → `BillingService.CreateCheckoutSessionAsync`. Rejects an unknown tier or interval. Rejects when the tier is not free **and** a subscription ID exists. | `CreateCheckoutSessionAsync_WithInvalidTier/Interval_Throws`, `_WithExistingSubscription_RejectsDuplicateSubscription`, `_WithUnknownUser_Throws`; controller 200/400/500 tests |
| Customer | `EnsureStripeCustomerAsync` reuses or validates the stored customer, or creates one with `metadata.userId`. | `_WithoutExistingCustomer_Creates…`, `_WithExistingCustomer_ValidatesAndReuses…`, `_WithStaleCustomer_CreatesReplacement…` |
| Price/plan mapping | `Stripe:PriceId:{Professional\|RecruiterPro}[:Year]` (monthly falls back to `:Monthly`). `ResolveTierFromPriceId` maps back. | `_UsesConfiguredPriceForTierAndInterval` (4-plan theory), `GetPlanCatalogAsync_*`; Dev `tests/e2e/authenticated/billing.spec.ts` |
| Session options | `mode=subscription`, `payment_method_collection=always`, 7-day trial, missing PM → cancel, automatic tax, billing address required, `client_reference_id=userId`, `metadata{userId,tier}`. Success URL `/dashboard?checkout=success`, cancel URL `/pricing?checkout=cancelled`. | Same theory (#692) |
| Webhook ingress | `POST /api/billing/webhook` (`[AllowAnonymous]`). `PrivateApiOriginAuthMiddleware.IsStripeWebhook` exempts only that exact POST route from the private-origin header. | `IsStripeWebhook_OnlyAllowsExactPostRoute` |
| Signature | `EventUtility.ConstructEvent` (default 300 s tolerance, API-version check). `StripeException` → 400. A missing secret → 500. | `HandleWebhookAsync_WithBadSignature_…`, `_WithMismatchedApiVersion_…`, `_WithoutConfiguredSecret_Throws`, `Webhook_OnStripeException_Returns400` |
| Mode isolation | `EnsureEventMatchesConfiguredMode`: the event `livemode` must match the key prefix. | `_WithEventFromOtherStripeMode_IsRejectedWithoutChanges`, `_FromConfiguredStripeMode_IsProcessed`, `ConfiguredLivemode_FollowsTheSecretKeyMode` |
| Upgrade (`checkout.session.completed`) | User found by `client_reference_id`. Tier comes from `metadata.tier`. The current subscription is fetched, and an ended subscription is ignored. The handler sets the customer ID, subscription ID, tier, status, period end and cancel-at-period-end. | `_CheckoutCompleted_WithSubscriptionId_…`, `_WithoutSubscriptionId_…`, `_WithMissingClientReferenceId_IsNoOp`, `_WithUnknownUser_IsNoOp`, `_CheckoutResentAfterCancellation_DoesNotRestoreThePlan` |
| DB mapping | `users.subscription_tier/status`, `stripe_customer_id` (unique index), `stripe_subscription_id`, `subscription_current_period_end`, `subscription_cancel_at_period_end`. Updates and deletions are matched by `stripe_customer_id`. | `UserRepositoryTests`, Postgres integration tests |
| Idempotency | Immediate unchanged-state replays should converge (see G4 for stale events). `stripe_paid_invoices` `ON CONFLICT (stripe_invoice_id)`. `stripe_billing_events` keyed by event ID plus partial unique `(fact_type, object_id)` for invoice_paid and refund only. Cancellation claim uses one conditional UPDATE. | `BillingWebhookPostgresTests.DuplicateAndConcurrentDeliveriesAreCountedOnce`, `StripeBillingLedgerPostgresTests.*` (need `BILLING_TEST_DATABASE_URL`) |
| Limits | `PlanLimits`: Free 3/3/1/0, Professional 200/200/50/500, Recruiter Pro 500/500/100/5000 (analyze/reply/compare/auto-triage). These depend on **tier only**, not status. | `UsageService` tests |

### Entitlement transitions

| Transition | App behaviour | Evidence so far | Gap |
| --- | --- | --- | --- |
| Trial start (Checkout) | The paid tier is granted at once while `trialing`, with $0 due. | #653 session shape; local signed event (#653). The hosted flow is **unproven**. | This run. |
| Renewal | `invoice.paid` → paid-invoice row only. `subscription.updated` refreshes status and period end. The tier is unchanged. | #692 clock: $24 renewal, signed webhook row, duplicate idempotent. The customers had **no app mapping**. | Mapped-user renewal (clock on the dev-smoke customer, or accept the unit test plus #692). |
| Failed payment | `invoice.payment_failed` is ledger-only and now subscribed in Dev, delivery unverified. `subscription.updated` → `past_due`/`unpaid` status. **The tier and limits are kept** until `customer.subscription.deleted`. | #692 declined/open renewal and recovery, unmapped. | G2: confirm the Dev retry setting ends in cancel, not "leave unpaid". A mapped-user check is optional. |
| Cancellation | Portal or `POST /cancel-subscription` → `cancel_at_period_end`. Access stays until `deleted` → `free` plus a one-time cancellation event. | Unit and Postgres tests; #692 period-end cancellation, unmapped. | A mapped-user cancel is covered in cleanup (§5). |
| Refund | `refund.created` is ledger-only and now subscribed in Dev, delivery unverified. Entitlement is never changed (by design). | #692 full $24 test refund. | Verify delivery after G1. Access after a refund is a product decision (G2). |
| Upgrade Pro → Recruiter Pro | `UpgradeToRecruiterProAsync` updates the price. `subscription.updated` → `recruiter_pro`. | Unit tests. | G4 (stale checkout replay). |

## 4. Verification procedure (for the owner or a protected workflow)

Record for each step: UTC time, environment, step, pass or fail, truncated IDs only (`evt_1Ab…`, `cs_test_…`), and the HTTP status. Never record raw payloads, card data, emails or full IDs.

0. **Preflight.** Confirm the Dev build SHA serving `api-dev` (the #653 candidate). Run `node scripts/stripe/reconcile-webhook.mjs --environment dev --endpoint-id we_REDACTED` in check mode with the actual sandbox endpoint ID. This requires authorized AWS access to read the Dev backend secret in process via Secrets Manager. The script validates a test key. Never log secrets or paste raw output. Require all seven events listed in G1 and the initial inventory. Record the control and dev-smoke baselines (§2). Confirm that the Stripe Dashboard toggle shows **Sandbox / test mode** for `RecruiterReply-Dev`.
1. **Start Checkout.** Sign in as dev-smoke and open `/pricing`. Choose **Professional, Monthly**. The browser must redirect to `checkout.stripe.com` with a `cs_test_` session. Verify that the page shows $24/month, a 7-day trial and $0 due today.
2. **Pay with a test card.** Card `4242 4242 4242 4242`, any future expiry, any CVC, a US billing address (for example ZIP `28202`). Submit. Expect a redirect to `https://dev.recruiterreply.com/dashboard?checkout=success`.
3. **Webhook delivery.** In Stripe Dashboard (test) → Workbench → Webhooks → `we_1UUH…` → Events, confirm `checkout.session.completed` for this session returned **2xx**. Check `customer.subscription.updated` if present, and verify delivery of `customer.subscription.created` and `invoice.paid` ($0 trial invoice: the app ignores it because `amount_paid=0`). Record the truncated event IDs.
4. **Safe DB read.** Rerun the §2 SQL adding `stripe_customer_id = :checkout_customer AS customer_matches` and `stripe_subscription_id = :checkout_subscription AS subscription_matches` to the SELECT list. Bind the completed session’s IDs privately with parameter logging off. Require exactly one row and both matches true. Expect `professional`, `trialing`, `has_customer=true`, `has_subscription=true`, `cancel_at_period_end=false`, and a period end about 7 days out. Baseline ledger check after deliveries settle (counts only): `SELECT event_type, count(*) FROM stripe_billing_events WHERE occurred_at > :run_start GROUP BY 1;`
5. **App comparison.** `GET /api/billing/usage` → `subscriptionTier=professional`, limits 200/200/50/500. Confirm Professional in Profile. The Dashboard success toast only confirms the redirect and cannot establish entitlement. Quota exhaustion is not meaningful for dev-smoke (G3).
6. **Persistence.** Sign out (hosted logout), sign back in and repeat step 5. Expect no change.
7. **Control unchanged.** Repeat the control baseline. Its tier and limits must be identical.
8. **Duplicate delivery.** Use Dashboard resend for the step 3 event. Expect 2xx, identical §2 SQL results and unchanged step 4 ledger counts in a quiet window. Investigate concurrent traffic before drawing conclusions. `StripeBillingFactMapper` emits no checkout fact, so event ID uniqueness alone proves nothing.
9. **Invalid signature.** Generate a fresh UUID with `uuidgen` and verify it matches no user with a read-only existence check. Never use a real account ID. POST a synthetic test-mode `checkout.session.completed` JSON event to the exact Dev webhook URL in §1 with that UUID as the session's `client_reference_id`, the endpoint API version, JSON content type and an invalid `Stripe-Signature` (current timestamp and deliberately wrong signature). Require HTTP 400 attributable to signature validation and unchanged account reads. A 2xx fails even though an unknown user is a no-op. A 403 may originate at the edge or WAF and proves nothing about signature validation.
10. **Cancel and clean up** as in §5. Record the final state.

Pass only when preflight, steps 1–9 and cleanup all match. On failure apply §5 only to verified new test data. Any mismatch is a fail: stop, do not retry against other accounts, and record the blocker and owner in #653.

## 5. Cleanup plan

First verify sandbox, account and exact subscription created by this run. Never cancel or refund a pre-existing subscription. Skip cleanup if preflight failed before creation. If ownership is uncertain, stop and escalate to the billing owner.

1. Sign in as dev-smoke → Profile → Cancel (cancel at period end), or use the portal. Expect `cancel_at_period_end=true` with access retained. This covers the mapped cancellation request.
2. In the Stripe test Dashboard, cancel the dev-smoke subscription **immediately** without proration or an invoice. Expect `customer.subscription.deleted` 2xx → SQL shows `free`, `canceled`, `has_subscription=false`. Limits return to 3/3/1/0. This covers mapped cancellation to Free.
3. Leave the test-mode Stripe customer in place (it is reused on the next run, and the app validates it). Do **not** delete app rows. The Dev ledger rows are test-mode facts (`livemode=false`) and stay for #655 reconciliation.
4. The trial charges nothing, so no refund is needed. If the subscription somehow converted to paid, issue a full test-mode refund and record it.
5. Confirm that the control account is unchanged and the Dev sandbox has no active dev-smoke subscription.

## 6. Gaps and follow-ups

- **G1 — Dev event configuration resolved, delivery pending.** On 2026-12-19 the owner approved adding only `customer.subscription.created`, `invoice.payment_failed` and `refund.created` to the four above. Independent review passed before the change. The Dev operator verified the configured account, test key, single enabled sandbox endpoint, exact URL, API version and four-event baseline, then updated only the event list. Two GETs confirmed all seven with unchanged URL, version and enabled test status. Live Stripe was untouched. Verify signed deliveries and ledger facts under #655. If necessary, separately authorize reverting just the event list to the initial four after checking for intervening changes.
- **G2 — Failed payment keeps paid limits.** Limits depend only on `subscription_tier`. `past_due` and `unpaid` keep the paid tier until Stripe deletes the subscription. Confirm in the Dev and live Billing settings that failed retries end in **cancel** (the owner must check the Dashboard; the API does not expose this). Refunds also do not revoke access. Product owner decision.
- **G3 — dev-smoke is quota-exempt in Dev.** Enforcement differences between tiers cannot be shown with this account. Compare the reported limits instead, or use the control or another non-exempt account for an enforcement check.
- **G4 — Stale checkout replay can downgrade Recruiter Pro.** `checkout.session.completed` takes the tier from session metadata. A late redelivery of the original Professional session after an upgrade would set `professional` until the next subscription update. Suggested fix: derive the tier from the fetched subscription price (`ResolveTierFromPriceId`), falling back to metadata. It has no test today. **v1 risk owned by the billing owner.** Failed deliveries can retry for days and incorrect limits can persist for a full billing period. Require disposition and a regression test for replay after a price upgrade before accepting this risk. No code change here.
- **G5 — No automated hosted-Checkout test.** Mocked `tests/e2e/pricing-billing.spec.ts` and the read-only Dev catalog test exist. The hosted flow and mapped entitlement depend on this manual run.
- **G6 — Legacy active prices** ($19 Professional, $149 RecruiterPro monthly) remain active in Dev. A subscription on them leaves the existing tier unchanged because price resolution returns null. Archive them only with owner approval.
- **G7 — Non-zero tax reversal** remains unproven (#692, $0 tax).
- Analytics: GA4 purchase and lifecycle events → #516. Revenue and reconciliation ledger → #655.
