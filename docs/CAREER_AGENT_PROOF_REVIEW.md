# Career Agent: application proof review (#793)

The first slice is a local policy with synthetic tests. No route, production or Dev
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

Before a deployed Dev pilot: build the profile screen on the API below, and then
connect candidate preferences and secure document intake, source-linked job
matches, editable truthful drafts, and a review queue. Bind real approval to the exact reviewed packet and destination.
Show status and a manual handoff where direct submission is not authorized.

## Server flag, entitlement and candidate profile

`/api/career-agent/profile` stores what a candidate agrees to give Career Agent.
There is no screen for it yet.

Two separate checks guard it, and both fail closed:

| Setting | Default | Effect |
| --- | --- | --- |
| `CareerAgent:Enabled` | `false` | While off, every action answers 404 to signed-in users and 401 to others. |
| `CareerAgent:PilotUserIds` | empty | Comma-separated user ids of consenting pilot users. Use ids, never names or email addresses. |

Turning the flag on gives nobody access by itself. No plan includes Career Agent:
its `PlanLimits` entry is 0 on every tier until a package is approved.

| Action | Needs | Result |
| --- | --- | --- |
| `GET` | flag | The caller's own profile, findings and entitlement |
| `PUT` | flag, entitlement, current consent version | Replaces the caller's profile |
| `DELETE` | flag | Withdraws consent and permanently deletes the caller's profile |

Reading and deleting do not need an entitlement, so someone who leaves the pilot
can still remove their data. Turning the flag off also hides `DELETE`, so before
ending a pilot, let people delete their data or purge `career_agent_profiles`.
Deleting an account deletes its profile. Database backups keep deleted rows until
they expire.

**Consent version 1** covers storing contact details, work history and
qualifications, and checking them for problems, so the candidate can prepare
applications. It does not cover sending data to an AI provider or employer,
reading email, or submitting anything. Any of those needs a new version, and the
feature that does it must check that the stored version is current. The screen
must show this scope before it sends `acceptedConsentVersion`.

Job preferences (work mode, salary, employment type) stay in `/api/career-profile`,
which the recruiter inbox also uses. They are not copied here, and deleting a
Career Agent profile leaves them in place.

Findings tell the candidate what to fix. Blocking ones must be resolved before any
future submission step; that step must enforce this on the server.

| Finding | Blocking | Raised when |
| --- | --- | --- |
| `contact-review` | yes | No email, never confirmed, changed since, or confirmed over 180 days ago |
| `employment-dates` | yes | Dates are missing, malformed, reversed or in the future |
| `employment-details` | yes | Dates have no employer or title |
| `claim-evidence` | yes | A qualification is unconfirmed or has no evidence |
| `employment-gap` | no | A gap of six months or more has not been acknowledged; no reason is asked for or stored |
