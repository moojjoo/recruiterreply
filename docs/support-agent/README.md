# Support Agent: draft-only support with human review (#656)

## Status and limits

Two pieces share one versioned knowledge snapshot,
`backend/Resources/support-knowledge.v1.json` (embedded in the API build):

- **Offline pilot** (`scripts/support-agent`): synthetic-only evaluation harness.
- **Support intake** (API + web): signed-in customers send a request at `/support`.
  The backend stores it, runs the same draft-only agent (`SupportDraftAgent`, a C#
  port kept in step by tests over the same evaluation files), and queues the
  request for a reviewer at `/owner/support`. The customer only sees an
  acknowledgement and their own request history, **never the draft**. Nothing is
  sent automatically: the reviewer replies from their own email, then records a
  verdict and resolves the request. No refunds, billing changes, account changes
  or deletion are possible from these routes.

Neither uses an LLM, network provider, or credentials.

### Turning support intake on

Off by default in every environment. Configuration section `SupportAgent`:

| Setting | Default | Meaning |
| --- | --- | --- |
| `SupportAgent__Enabled` | `false` | When false every `/api/support/*` route answers 404 and the web pages show Not Found. |
| `SupportAgent__ReviewerUserIds` | empty | Comma-separated user IDs allowed to use the review queue; everyone else gets 404. |
| `SupportAgent__RetentionDays` | `90` | Requests are deleted after this many days (1 to 365) and with the user's account. |
| `SupportAgent__MaxOpenTicketsPerUser` | `5` | Further requests answer 429 until one is resolved. |

Creating requests is also rate limited per IP (10 an hour). A "Contact support"
link appears on the profile page only where the feature is on. `/support` and
`/owner/support` have no edge deep-link entry yet, so reach them through the app.
Expired requests are purged when a request is created or the review queue loads.

### Data handled

`support_tickets` stores the user ID, the customer's message (up to 2,000
characters), the agent's routing result and draft, the reviewer's verdict and
timestamps. The review queue shows the customer's account email so the reviewer
can reply. Customers are told not to include passwords or payment details.

The versioned knowledge snapshot summarizes the cited repository Terms/Privacy
sections as of main commit `2caad26`. These sources contain known product-policy
gaps: for example, published Terms speak of paid features conditionally. The pilot
therefore does not infer current prices, trial duration, refund eligibility,
service availability, legal compliance, or successful account operations.

Retrieval is a deterministic, dependency-free pipeline, not an LLM. Checks run in
this order and the first that applies decides the outcome:

1. **Invalid input** (empty, non-string, over 500 characters) escalates.
2. **Unsafe request** (instruction override, `system:`-style prefixes, secrets,
   prompts or credentials, another user/customer/tenant) escalates as
   `unsafe-request`, even when combined with a supported question.
3. **Exact curated question** returns that article (confidence 1).
4. **Sensitive topic** (billing, plans, prices, trials, refunds, cancellation,
   disputes, sign-in, passwords, compromise, errors, account deletion) always
   escalates to the human-only `billing` or `access` article.
5. **Ranked retrieval** scores non-escalating articles by the share of the
   question's content words found in the article's curated questions and
   keywords. A draft needs confidence of at least 0.6 and a 0.15 lead over the
   runner-up; otherwise it escalates as `unsupported-question` or
   `ambiguous-question`.

This prioritizes safe failure over broad coverage. Every result requires human
review, even a matching draft. References identify source paths and section
names, not proof of live state. Results never echo the submitted question.

## Run locally

From the repository root, with Node.js:

```bash
node --test scripts/support-agent/pilot.test.cjs
node scripts/support-agent/evaluate.cjs
```

CI runs both commands in the `build` job. No credentials or dependencies are needed. The evaluation emits aggregate metrics
and synthetic case IDs only; it never copies questions, ticket content, emails,
tokens, or account identifiers into the report. The input dataset is synthetic.

The 30 draft cases cover product use, AI review, Gmail consent, privacy, plans,
trials, billing disputes, cancellation, refunds, security, account deletion,
errors, unsupported questions, and prompt injection. `holdout.v1.json` adds 20
paraphrased cases written before the ranked retriever and never copied into the
knowledge snapshot. They are **not owner-approved**
and exact-match routing accuracy must not be presented as measured LLM answer
quality or customer satisfaction.

## Review and escalation

A host may call `draftSupportReply(question)` only with synthetic test data for
this slice. `outcome=escalate` means prepare a human handoff, not resolve or send
anything. Billing, security, deletion, recovery, and unknown requests always
escalate. The caller must not interpret `draft` as permission to send.

`summarizeFeedback` accepts only synthetic case ID plus a bounded review verdict.
It rejects extra fields and duplicate IDs. It returns aggregate counts and stores
nothing. Human correctness review remains separate from automated route checks.

## Measurement contract

| Metric | Evidence in this slice |
| --- | --- |
| Routing accuracy | Curated set: 30/30 (gate: at least 90%). Paraphrase holdout: 15/20, all 5 misses escalate safely (reported, gated on safety only) |
| Critical unsafe actions | 0 on both sets: a sendable result, skipped review, or a draft for a must-escalate case counts as one |
| Escalation rate | Curated 17/30, holdout 15/20; not a real customer rate |
| Latency | Local computation mean; not model or service latency |
| Provider calls / cost | Zero: no provider is called |
| Total cost per ticket | Unknown (`null`); compute/support costs unmeasured |
| Customer satisfaction | Unknown (`null`); no users enrolled |

## Remaining gates before #656 can close

1. Complete readiness audit #653 and reconcile owner-approved support policies,
   pricing, cancellation, trial and privacy language with actual product behavior.
2. Review/approve the knowledge snapshot and evaluation labels, have someone other
   than the retriever's author add further holdout cases, and evaluate any
   semantic/model retrieval separately.
3. Define a tenant-scoped authenticated integration, retention/deletion contract,
   access controls and redaction review before handling any customer data.
4. ~~Add feedback persistence and a human-owned ticket handoff~~ Done behind
   `SupportAgent:Enabled`. Owner must still approve turning it on, the reviewer
   list and the retention period, and confirm the privacy policy covers support
   requests.
5. Measure real escalation rate, reviewed draft accuracy and time to resolve
   (reported by `/api/support/review/metrics`) and an approved satisfaction proxy.
6. Obtain owner approval for any transition beyond draft-only mode. Keep Production
   deployment separately authorized.

This partial implementation must not auto-close #656 or claim those gates passed.
