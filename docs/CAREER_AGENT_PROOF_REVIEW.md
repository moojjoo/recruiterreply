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
