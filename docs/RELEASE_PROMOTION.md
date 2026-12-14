# Release promotion controls (issue #237)

## Commands
- Dev: implement and merge an issue PR; the existing Build (Dev) workflow deploys the main SHA and automatically reconciles eligible `Dev-Completes` issues after deployment and smoke verification. The optional `dev-acceptance-verified` label triggers a retry for an already verified deployment.
- Prod: GitHub Actions > Promote to Prod > Run workflow with `expected_sha`. Releases go straight from Dev to Production (#800). The workflow runs the [Dev candidate verifier](../.github/scripts/collect-dev-production-candidate.cjs) and refuses promotion unless `expected_sha` is the latest successful Dev deployment, built by the latest `main` build, with passing exact-release Dev acceptance (first attempt) for the same backend digest. Production then requires the ECR digest to equal that accepted digest. To check eligibility without deploying, run Check Dev Candidate for Production.
- Test is no longer a release gate. Promote to Test remains available for manual use only until Test is retired under #831; its infrastructure, data and historical evidence are unchanged.
- Application rollback: GitHub Actions > Roll Back Production Application > Run workflow. Supply a prior successful Production SHA and type `ROLLBACK:<target_sha>` exactly. This restores application artifacts only; it does not run EF migrations or restore the database. The rollback records an explicit Production deployment status for the target SHA so the subsequent restore guard sees the actual deployed release. After validation, run the same workflow with the current release SHA to restore the forward release.
- From a terminal, after explicit Production approval: `gh workflow run promote-prod.yml --repo moojjoo/recruiterreply --ref main -f expected_sha=<sha>`.

## Evidence
The Dev build records a versioned aggregate release manifest containing the source SHA, build run, backend image/digest, and frontend digest alongside the backend and frontend artifacts. The reusable promotion workflow requires and verifies that manifest before any environment mutation, then emits an environment manifest containing the deployed SHA, digests, environment, run URL, and success timestamp after smoke tests. Production eligibility comes from the latest Dev deployment status plus the exact-release acceptance artifact for that SHA and digest. Environment-specific runtime config.js and robots.txt intentionally differ and are not included in the original frontend digest.

Dev completion is automated from the verified merged SHA, required checks, deployment, and smoke evidence. Production remains a separate, explicit promotion and retains its GitHub environment approval gate.

## Changelog and public versions

- For each PR, update the root [changelog](../CHANGELOG.md) under **Unreleased** for a user-visible change, or supply a specific `Changelog: N/A — reason` line in the PR description for internal-only work. The PR verify job reads the current description; if only the description changed after a failure, rerun the failed PR check. Reviewers verify the N/A reason and entry quality. The policy automatically exempts Dependabot PRs that only update recognized npm/NuGet manifests or lockfiles, the .NET tool manifest, or `uses:` action references in workflow files.
- Dev and Test builds remain identified by the commit and artifact digests. Merging a PR, deploying to Dev, or creating a tag is not authorization to deploy to Production.
- Use `vMAJOR.MINOR.PATCH` for public releases: major for breaking public contracts, minor for backward-compatible features, patch for fixes. Consider `v1.0.0` only for a verified Production baseline, with successful sign-in and checkout evidence. Perform checkout validation without changing live payment settings.
- After Production deployment and acceptance, match the deployed commit, frontend and backend digests, and smoke results to the release manifest. Draft a GitHub Release for that exact commit (never whatever happens to be at the tip of `main`). Use GitHub-generated notes as a starting point, cross-check against the changelog, and link the non-sensitive deployment evidence. Publish only after review; exclude internal or sensitive detail. Never move an existing public release tag.
- At release preparation, move the intended entries from Unreleased to a dated version and leave a fresh Unreleased heading. Preparing notes does not publish a release or assert a deployment succeeded.

## Safety limitations / follow-up work
- GitHub Actions artifacts currently have 90-day retention. A permanent immutable manifest and artifact store is required before treating long-term rollback and promotion as guaranteed.
- ECR image tags are mutable unless repository tag immutability is configured. For true immutable promotion, deploy the verified digest (not a mutable SHA tag), or enforce tag immutability.
- Production promotion requires the deployed ECR digest to match the digest accepted on Dev.
- Environment promotions must detect an already-deployed SHA and avoid redundant deployment.
- Dev, Test, and Production reusable promotions serialize on one non-canceling shared-host lock; the expected SHA remains the fail-closed race guard.
- Database rollback needs a separately reviewed migration compatibility and restore procedure. Never automatically roll back a database.
- GitHub Actions tests and a real Dev deployment are required before claiming the feature complete.
- Production promotion performs database migrations; require an explicit separate approval before running it.
- Production application rollback requires a prior successful Production deployment, immutable artifacts, the Production environment approval, and exact SHA confirmation. It must never perform a database migration or database restore.
- Production promotion first performs a read-only migration-history comparison. Pending migrations require an exact `database_authorization` input matching `<production-sha>:sha256:<migration-script-digest>`; no pending migrations skip the database mutation path. Destructive SQL is rejected by the migration gate unless that exact authorization is present, and backups are named with the migration digest.

Do not close issue #237 until these gaps and its acceptance criteria are validated.
