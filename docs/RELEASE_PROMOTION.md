# Release promotion controls (issue #237)

## Commands
- **Dev** — Merge the authorized issue PR. The build deploys the `main` SHA, runs smoke checks and dispatches exact-release authenticated acceptance. The acceptance run waits for the build to finish.
- Prod: GitHub Actions > Promote to Prod > Run workflow with `expected_sha`. Releases go straight from Dev to Production (#800). The workflow runs the [Dev candidate verifier](../.github/scripts/collect-dev-production-candidate.cjs) and refuses promotion unless `expected_sha` is the latest successful Dev deployment, built by the latest `main` build, with passing exact-release Dev acceptance (first attempt) for the same backend digest. Production then requires the ECR digest to equal that accepted digest. To check eligibility without deploying, run Check Dev Candidate for Production.
- Test is retired (#831): Promote to Test and its smoke check were removed. Remaining Test infrastructure and data are removed only with separate owner approval; historical Test evidence is kept.
- Application rollback: GitHub Actions > Roll Back Production Application > Run workflow. Supply a prior successful Production SHA and type `ROLLBACK:<target_sha>` exactly. This restores application artifacts only; it does not run EF migrations or restore the database. The rollback records an explicit Production deployment status for the target SHA so the subsequent restore guard sees the actual deployed release. After validation, run the same workflow with the current release SHA to restore the forward release.
- From a terminal, after explicit Production approval: `gh workflow run promote-prod.yml --repo moojjoo/recruiterreply --ref main -f expected_sha=<sha>`.

## Evidence
The Dev build records a versioned aggregate release manifest containing the source SHA, build run, backend image/digest, and frontend digest alongside the backend and frontend artifacts. The reusable promotion workflow requires and verifies that manifest before any environment mutation, then emits an environment manifest containing the deployed SHA, digests, environment, run URL, and success timestamp after smoke tests. Production eligibility comes from the latest Dev deployment status plus the exact-release acceptance artifact for that SHA and digest. Environment-specific runtime config.js and robots.txt intentionally differ and are not included in the original frontend digest.

For each new Dev deployment, `dispatch-lower-acceptance.yml` explicitly dispatches reconciliation on `main` with the build run ID, returned acceptance run ID and deployed SHA. A separate read-only job waits for that acceptance run. After success, the writer checks both run IDs and the current `main` SHA against the merged PR, required checks, build, deployment, smoke results and exact-release acceptance evidence. An eligible `Dev-Completes` issue can close once any required manual checks are complete. The owner can retry for that same current SHA by applying `dev-acceptance-verified` to the issue. Issues for superseded releases stay open for manual review. See [Dev issue completion](DEVELOPMENT_WORKFLOW.md#dev-issue-completion).

Production remains a separate, explicit promotion and retains its GitHub environment approval gate.

## Changelog and public versions

- For each PR, update the root [changelog](../CHANGELOG.md) under **Unreleased** for a user-visible change, or supply a specific `Changelog: N/A — reason` line in the PR description for internal-only work. The PR verify job reads the current description; if only the description changed after a failure, rerun the failed PR check. Reviewers verify the N/A reason and entry quality. The policy automatically exempts Dependabot PRs that only update recognized npm/NuGet manifests or lockfiles, the .NET tool manifest, or `uses:` action references in workflow files.
- Dev builds remain identified by the commit and artifact digests. Merging a PR, deploying to Dev, or creating a tag is not authorization to deploy to Production.
- Use `vMAJOR.MINOR.PATCH` for public releases: major for breaking public contracts, minor for backward-compatible features, patch for fixes. Consider `v1.0.0` only for a verified Production baseline, with successful sign-in and checkout evidence. Perform checkout validation without changing live payment settings.
- After Production deployment and acceptance, match the deployed commit, frontend and backend digests, and smoke results to the release manifest. Draft a GitHub Release for that exact commit (never whatever happens to be at the tip of `main`). Use GitHub-generated notes as a starting point, cross-check against the changelog, and link the non-sensitive deployment evidence. Publish only after review; exclude internal or sensitive detail. Never move an existing public release tag.
- At release preparation, move the intended entries from Unreleased to a dated version and leave a fresh Unreleased heading. Preparing notes does not publish a release or assert a deployment succeeded.

### Prepare a public release

Use Node 24, GitHub CLI authenticated to this repository, full Git history and fetched tags. Work on a clean branch based on current main. The following operator command reads the aggregate build manifest and the successful Production smoke manifest directly from the specified GitHub runs. Use the original build run for the deployed artifacts. Run IDs are the numbers at the end of the Actions run URLs.

```bash
git fetch origin main --tags
node scripts/public-release.mjs "$DEPLOYED_SHA" "$BUILD_RUN_ID" "$PROD_RUN_ID" --output /tmp/rr-changelog.md
diff -u CHANGELOG.md /tmp/rr-changelog.md
```

1. Preview requires Actions and contents read access. It prints proposed notes and writes the dated changelog to a new file only. It never promotes a build. Compare the Production run, GitHub-generated notes and changelog with the approved release. Confirm the current Production deployment still matches the supplied evidence. For the first baseline, record successful sign-in and checkout under #653 before approving v1.0.0.
2. Subsequent versions use first-parent commits after the last published stable tag through the deployed SHA. A breaking footer or `!` wins over `feat`, then `fix` or `perf`. Internal chores, builds, tests, refactors, CI, style and docs alone skip release. Review ambiguous subjects (including squash titles and dependency bumps) and record the rationale in the release issue. Repeat with `--override none|patch|minor|major` using one reviewed value. Overrides cannot lower a recognized change. Keep newer Unreleased entries above older ones. Edited or reordered entries require reconciliation before retrying.
3. After acceptance and owner approval, repeat the preview command without `--output`, adding `--draft "vX.Y.Z@$DEPLOYED_SHA"` with the reviewed version. This requires contents write access. The only remote change is a draft for the exact commit. Keep the first HTML comment intact. It binds the version to the SHA, build run and frontend digest. Review public wording, evidence link and exact target before manual publication. Submit the dated changelog via the normal PR process, preserving subsequent additions.
4. On failure, check existing drafts and tags before retrying. A matching draft is left untouched. Resolve conflicts manually without moving tags. If artifacts have expired or smoke checks failed, stop and obtain fresh verified evidence. A rollback uses the existing rollback procedure above. Do not create another version for the restored build.

The footer matches the embedded build identity against the deployed frontend manifest and published release metadata. The backend caches the public GitHub catalog for ten minutes and retries outages after two minutes. Reload after refresh. Missing evidence displays an unavailable state, while a verified build without a matching public release displays Unreleased. Dev shows the short SHA. No GitHub credentials are required by the running application.

For offline verification run `node --test scripts/public-release.test.mjs` and the backend tests. For the browser fixture, export `GITHUB_SHA=$(git rev-parse HEAD)` and `GITHUB_RUN_ID=123` in a temporary shell before both `npm --prefix frontend run build` and `npx playwright test tests/e2e/build-version.spec.ts`.

## Safety limitations / follow-up work
- GitHub Actions artifacts currently have 90-day retention. A permanent immutable manifest and artifact store is required before treating long-term rollback and promotion as guaranteed.
- ECR image tags are mutable unless repository tag immutability is configured. For true immutable promotion, deploy the verified digest (not a mutable SHA tag), or enforce tag immutability.
- Production promotion requires the deployed ECR digest to match the digest accepted on Dev.
- Environment promotions must detect an already-deployed SHA and avoid redundant deployment.
- Dev and Production reusable promotions serialize on one non-canceling shared-host lock; the expected SHA remains the fail-closed race guard.
- Database rollback needs a separately reviewed migration compatibility and restore procedure. Never automatically roll back a database.
- GitHub Actions tests and a real Dev deployment are required before claiming the feature complete.
- Production promotion performs database migrations; require an explicit separate approval before running it.
- Production application rollback requires a prior successful Production deployment, immutable artifacts, the Production environment approval, and exact SHA confirmation. It must never perform a database migration or database restore.
- Production promotion first performs a read-only migration-history comparison. Pending migrations require an exact `database_authorization` input matching `<production-sha>:sha256:<migration-script-digest>`; no pending migrations skip the database mutation path. Destructive SQL is rejected by the migration gate unless that exact authorization is present, and backups are named with the migration digest.

Do not close issue #237 until these gaps and its acceptance criteria are validated.
