## Implementation evidence
Describe the implementation, commits, tests and verification workflow links. Do not claim a check passed without evidence.

## Pull request title
Use `RR-<linked-issue>: <summary>` with the repository issue number and no zero padding, for example `RR-544: Optimize RecruiterReply pricing`. This is a PR-title convention, not a Conventional Commit message.

## Acceptance criteria
Replace the example with concrete pre-merge criteria for this PR. Automation verifies CI, CodeQL, deployment, smoke and authenticated acceptance directly.

- [ ] The implementation meets the stated scope and the evidence covers its failure paths.

Add a separate `## Post-merge validation` checklist only for required manual tasks. Unchecked tasks keep the issue open.

## Changelog
For user-facing changes, add a short entry under Unreleased in `CHANGELOG.md`. For internal-only work, replace this guidance with a line like `Changelog: N/A — Updates the contributor setup instructions only.` Do not include secrets, user data, or nonpublic incident details.

## Dev feature check
For a new or changed user-facing feature, name the test added or updated in `tests/e2e/dev-authenticated.spec.ts`. Otherwise, say why none is needed.

## Issue linking
Use `Refs #123` for partial implementation. Only the final PR that fully satisfies an issue may include `Dev-Completes: #123`.
The body marker remains required; the `RR-123` title prefix does not replace issue linking.

## Closure approval
After authenticated acceptance succeeds, the reconciler verifies the current `main` SHA, release evidence, PR checks, checklists and project membership. After manual validation, the owner can apply `dev-acceptance-verified` to the issue to retry the same checks for current `main` only. Issues for superseded releases stay open for manual review.
