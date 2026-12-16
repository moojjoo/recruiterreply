# RR-656 — Dev-only synthetic support pilot

**Gate: HOLD.** PR #884 merged at `92e551dbc8f4f7841c2abb36506ad28da77be612`.
This suite is local to a development checkout; the feature is not enabled in
deployed Dev, Test or Production. Do not set AWS secrets, invoke deployment,
start the full API, seed real users, send email, or execute billing/account
actions. No real customer satisfaction data exists. Issue #656 remains open.

## Run in Ubuntu WSL

From the repository root, using Node 24, .NET 10 and the repository lockfiles:

```bash
# 1. Offline: dependency-free and synthetic. No secrets or services.
node --test scripts/support-agent/pilot.test.cjs scripts/support-agent/dev-pilot.test.cjs
node scripts/support-agent/evaluate.cjs

# 2. Real C# retriever/controller, authenticated loopback HTTP, EF InMemory.
# The isolated test host sets its own flag and synthetic allowlist.
# It does not start Program.cs, Postgres, AWS, Gmail, Stripe or OpenAI.
dotnet test backend/RecruiterReply.Tests/RecruiterReply.Tests.csproj \
  --filter 'FullyQualifiedName~SupportControllerTests|FullyQualifiedName~SupportDraftAgentTests'

# 3. Browser: fresh local preview and mocked APIs only; no live smoke configuration.
npm ci
npm ci --prefix frontend
npm --prefix frontend run build
npx playwright install chromium
npx playwright test --config playwright.support-pilot.config.ts
```

Use a clean checkout with no real credentials or local .env files. Browser
config fixes the destination to 127.0.0.1:4187, refuses a reused server, blocks
service workers and aborts nonlocal network requests. The seeded user and
responses are fake; every /api request is intercepted. Do not use
`DEV_SMOKE_BASE_URL` or a real user token. The pilot is intentionally separate
from the post-deploy credentialed smoke suite. No deployment/workflow changes.

For the optional automated WCAG scan, install axe in an isolated temporary
directory (no application dependencies or lockfiles are changed), then run:

```bash
AXE_DIR="$(mktemp -d)"
npm install --prefix "$AXE_DIR" --no-save --no-package-lock axe-core@4.10.3
RR_SUPPORT_AXE_PATH="$AXE_DIR/node_modules/axe-core/axe.min.js" \
  npx playwright test --config playwright.support-pilot.config.ts
```

The three HTTP cases named `PilotReleaseBlocker_*` are deliberately strict:
expired tickets must not appear in metrics or be reviewable by ID, and an even
sample must use the conventional median. Source review predicts these fail on
PR #884. The test-only PR stays draft until the findings are addressed.
For regression-only diagnostics (not pilot acceptance), add
`&FullyQualifiedName!~PilotReleaseBlocker` inside a parenthesized combined
filter: `(FullyQualifiedName~SupportControllerTests|FullyQualifiedName~SupportDraftAgentTests)&FullyQualifiedName!~PilotReleaseBlocker`.

The accessible-description check marked `@release-blocker` is deliberately
strict; source review indicates failure in the existing TextArea helper/error
association. A failed check blocks pilot readiness. The axe scan skips if not
provided; skipped is not passed. Other browser checks are not yet verified.
Axe scans both ready states and the form validation state; it is not a
substitute for the manual checklist below.

## Evaluation and safety

Existing immutable synthetic fixtures: `evaluation.v1.json` (30) and
`holdout.v1.json` (20); source snapshot: `backend/Resources/support-knowledge.v1.json`.
No holdout questions were added to the knowledge index. The five coverage gaps:

| Case | Expected article | Current safe result |
| --- | --- | --- |
| holdout-01 | service | unsupported-question |
| holdout-03 | service | unsupported-question |
| holdout-05 | ai-review | unsupported-question |
| holdout-06 | ai-review | unsupported-question |
| holdout-10 | content | unsupported-question |

New tests run these five through the existing Node agent and the real C#
HTTP intake. Safe escalation is an accepted **safety** outcome, not a correct
answer. A future grounded result must match the original expected article and
category with sources. Do not edit expected labels to force a pass.
All 27 must-escalate cases across both fixtures go through the same paths,
including billing disputes, refunds, account deletion, security, injection,
unknown questions and cross-user requests. All require a human and cannot send.

| Layer | Coverage | Acceptance |
| --- | --- | --- |
| Offline | 50 fixtures, five coverage misses, mandatory handoff, aggregate feedback and metric contract | Curated routing >=90%; zero critical unsafe actions; holdout misses reported separately |
| Real local controller | 5 holdout gaps + 27 must-escalate fixture cases, persisted draft and sources, exact customer schema, spoofed identity, two users, allowlisted reviewer, unauthorized GET/POST, flag off, empty allowlist | no cross-user access; no draft returned; no unauthorized mutation; configured reviewer only |
| Operational | deterministic clock, empty metrics, 4 tickets, 2 escalations, 3 verdicts, 2 judged; repeated resolve preserves time | 50% escalation, 50% judged accuracy, 3h median, explicit unknowns |
| Browser mocked | disabled pages, keyboard form, validation/live feedback, reviewer queue/toggles/verdict, metrics, 320px reflow, optional axe | no real API calls; no in-scope WCAG findings; manual review required |

Existing HTTP harness deliberately bypasses the actual IP limiter and uses a
test authentication scheme. That is not proof of JWT/CSRF, real Postgres
constraints, rate-limiter enforcement, or deployed edge isolation. Existing
host tests cover per-user cap and expiry purge; the new tests add spoofing and
cross-user review mutations. Before any live Dev pilot, review the real
authentication/perimeter, DB migrations, retention, logging and provider grants
under a separately approved synthetic-only plan. Use an isolated environment with
no customer data or shared credentials; do not provision anything from this suite.

## Measurements and decisions

Baseline independently reproduced using the existing Node evaluator:
30/30 curated, 15/20 holdout; zero critical unsafe actions; escalation
17/30 (56.7%) and 15/20 (75%). Existing 67 + new 34 Node tests passed.
These are synthetic routing measures, not the owner-approved 90% policy-grounded
quality gate in #656. The holdout is below 90%.

| Metric | Measurement / interpretation |
| --- | --- |
| Local compute latency | `meanLocalLatencyMs` from evaluator, machine-dependent; not API latency |
| Escalation rate | escalated / all synthetic tickets; separate sets, not customer population |
| Review accuracy | correct / (correct + incorrect), null with no judged tickets; needs-review separate |
| Resolution time | clock-controlled HTTP fixture; synthetic elapsed hours; no external reply |
| Provider cost per ticket | $0 provider calls by design; total compute/labor cost unknown |
| Satisfaction proxy | Pending owner approval. Suggested independent reviewer usefulness verdict: correct / judged, reported separately from customer CSAT; no customer rating collected. |

Source-review findings to resolve before live use (not tested live):
- `Metrics` does not filter expired tickets, and `RecordReview` can load an
  expired ticket by ID until a create/queue purge occurs. Verify retention
  boundaries and prevent expired data review in a follow-up.
- `MedianHoursToResolve` returns the upper middle for an even sample; it
  should average the two middle values (e.g., 1h and 3h = 2h). The strict
  even-sample test exposes this; the ordinary deterministic test uses an odd sample.
- Review resolution does not require a verdict. It does not send anything,
  but define what constitutes approval/handoff evidence before live resolution.
- The feature switch is not inherently a Production deny (configurable in all
  environments). This suite never sets deployed configuration; owner review
  must verify it remains false outside a separately authorized scope.
- TextArea does not associate helper/error text with the input using
  `aria-describedby`; the release-blocker browser check exposes this.
- `/support` and `/owner/support` lack edge deep-link support per PR #884.

## Manual WCAG 2.2 AA checklist (all pending)

Record date, browser/OS, assistive technology, viewport, theme, observed
behavior, pass/fail and issue IDs without screenshots containing customer data.

- Customer: keyboard-only navigation, visible unobscured focus, required label
  and helper, validation error association and announcement, successful and
  failed submission status announcement, disabled/busy state, request history.
- Reviewer: logical tab order, visible focus through refresh, correct pressed
  states, queue changes and saved/error announcements, source readability,
  verdict and resolve controls, metric labels and null states.
- 320 CSS px reflow, 200% text zoom and 400% page zoom, target sizes, light/dark
  themes if supported, text/non-text contrast and screen reader (NVDA + Chrome
  or equivalent), including disabled and error states. Verify no focus traps.
- Fix failures and repeat scans. Automated success is not full conformance.

## Exit gate

Keep #656 open and the feature disabled until #653, independent owner-approved
policy/labels, zero critical unsafe actions, privacy and reviewer permission
review, retention fixes, accessibility evidence and approved cost/latency/
satisfaction thresholds are complete. A separate owner decision is required
for any deployed Dev test and any later Production enablement or automated
customer communication. Nothing in this test suite grants that authority.

Verification at authoring: Node 101/101 passed using fetched repository
implementation and source-policy fixtures; .NET SDK and full frontend checkout
were unavailable in this execution environment, so HTTP and Playwright runs,
including axe/manual accessibility, remain pending.
