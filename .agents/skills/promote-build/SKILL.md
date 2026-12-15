---
name: promote-build
description: Promote a commit SHA already built by the Build (Dev) workflow to prod, without a rebuild. Use when the user says "promote to prod", "ship this SHA", "deploy the build that's on dev", or runs /promote-build.
---

# promote-build

This repo is trunk-based: `main` is the only long-lived branch. Feature/fix work
happens on short-lived branches, merged into `main` via PR. Every merge to `main`
runs `.github/workflows/build.yml`, which builds the backend image (tagged
`recruiterreply-backend:<sha>` in ECR) and the frontend bundle (uploaded to
`s3://recruiterreply-build-artifacts-<account-id>/frontend/<sha>/`) exactly once,
then auto-deploys that same SHA to the `dev` AWS environment.

Promoting to prod means pointing the *same* image and bundle at Production —
never rebuilding. That's done via `.github/workflows/promote.yml` (a reusable
workflow), triggered through `promote-prod.yml`.

## Steps

Releases go straight from Dev to Production (#800). Test is retired (#831).
Production resolves from `dev`.

1. Refresh `origin/main`, then inspect the latest successful `dev` deployment.
   Use the latest status for each deployment as authoritative, exactly as the
   workflow does. Ignore a deployment whose latest status is not `success`.
2. Record the expected 40-character deployment SHA. Confirm a completed,
   successful "Build (Dev)" run exists for that exact SHA and that it is the
   latest `main` build, and report both the SHA and build URL. Confirm passing
   exact-release Dev acceptance exists for it (Check Dev Candidate for Production
   reports ELIGIBLE). If anything is missing, stop; do not dispatch or guess.
3. Promoting to production is a separate, deliberate action. Only once the user explicitly
   authorizes Production ("ship it", "promote to
   prod"), state clearly that the next action deploys Production, and run:
   `gh workflow run promote-prod.yml --ref main -f expected_sha=<expected-sha>`
   The workflow verifies the exact Dev candidate itself and fails before promotion
   if it differs from `expected_sha` or its acceptance evidence is missing, stale
   or mismatched. `--ref main` selects the branch containing the workflow; it does
   not select the promoted artifact SHA. Approve the protected `prod` environment
   only when the authenticated owner can approve and the same explicit Production
   authorization covers the pending run.
4. Retrieve the promotion run and verify its source resolution before treating it
   as successful. After completion, confirm the new successful `prod`
   deployment records the expected Dev SHA. A different SHA is a release race:
   report it clearly and do not claim the expected release was promoted.

   If the Production preflight reports pending migrations, stop and review the
   generated SQL and its SHA-256 digest. Resume only with the separately approved
   `database_authorization` input in the exact form
   `<production-sha>:sha256:<migration-script-digest>`. A Production release with
   no pending migrations skips database mutation; never infer database approval
   from ordinary Production release approval.
5. Report the run URL and final result.

## Notes

- There is no PR, branch merge, or new commit involved in promotion. The required
  `expected_sha` input is a fail-closed race guard, not an override: the wrapper
  workflow selects the latest successful deployment from the preceding environment
  and proceeds only when its SHA exactly matches the approved expectation.
- Promoting the same SHA to Production twice reuses the exact same artifacts; it
  does not rebuild anything.
- `promote.yml` refuses to run if the ECR image or the S3 frontend artifact for
  that SHA doesn't exist — that failure means the SHA was never built (or was
  built before this artifact-promotion pipeline existed).
- The `dev` branch still exists but is no longer used for anything in this flow.
  Feature/fix branches merge straight into `main`; don't route them through `dev`.
