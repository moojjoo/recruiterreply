# Career Agent: application proof review (#793)

This first slice is a local policy with synthetic tests. No route, production or Dev
flag, database, billing, account connection, application submission, or real
candidate document is introduced.

The candidate review should show which résumé or application claims are supported,
what needs correction, and what the candidate confirmed. Before generating a final
packet, flag unconfirmed contact details, incomplete employment dates, unverified
claims and gaps in dated job history. Let the candidate acknowledge an actual gap
without supplying a reason. Never penalize a gap in a match score.

A later authorized Dev slice should add an off-by-default server flag and a separate
server-side entitlement check before any upload or persistence. The application
review step should bind approval to the exact employer, job and packet revision;
changing any of them expires that approval. An unverified claim is removed or
corrected rather than invented. Submission status must remain unverified without
confirmation. A clean local review alone never authorizes a submission.

Jobscan already offers review-before-submission and Huntr already flags missing
qualifications. The hypothesis to validate is more specific: people will prefer
an application review that traces each claim back to candidate-confirmed evidence
and catches packet changes after review. Do not market this as a world-first.

Run: node --test frontend/src/utils/applicationProofReview.test.mjs

## Local review-screen preview

Run from the repository root after installing the root and frontend dependencies:

```bash
npm --prefix frontend run dev -- --host 127.0.0.1 --port 4182 --strictPort
# In a second terminal:
node tests/e2e/career-agent-preview.local.mjs
```

Open http://127.0.0.1:4182/career-agent-preview from that computer.
This route exists only in the local Vite development build and uses
fictional examples. There is no auth, API, persistence, analytics, payment, job
discovery, or submission in the preview. Changing the selected job or any
review field invalidates the sample review. An employment gap only requires
acknowledgment; no explanation is requested and it does not affect match rank.

Before a deployed Dev pilot: implement a default-off server feature flag and
server-side entitlement, and then connect candidate preferences and secure
document intake, source-linked job matches, editable truthful drafts, and a
review queue. Bind real approval to the exact reviewed packet and destination.
Show status and a manual handoff where direct submission is not authorized.
