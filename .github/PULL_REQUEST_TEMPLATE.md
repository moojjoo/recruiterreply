## Implementation evidence
Describe the implementation, commits, tests and verification workflow links. Do not claim a check passed without evidence.

## Pull request title
Use `RR-<linked-issue>: <summary>` with the repository issue number and no zero padding, for example `RR-544: Optimize RecruiterReply pricing`. This is a PR-title convention, not a Conventional Commit message.

## Acceptance criteria
- [ ] All issue acceptance criteria implemented and verified
- [ ] CI, CodeQL and applicable security checks pass on current SHA
- [ ] Dev deployment and smoke tests verified on the final merged SHA

## Changelog
For user-facing changes, add a short entry under Unreleased in `CHANGELOG.md`. For internal-only work, replace this guidance with a line like `Changelog: N/A — Updates the contributor setup instructions only.` Do not include secrets, user data, or nonpublic incident details.

## Dev feature check
For a new or changed user-facing feature, name the test added or updated in `tests/e2e/dev-authenticated.spec.ts`. Otherwise, say why none is needed.

## Issue linking
Use `Refs #123` for partial implementation. Only the final PR that fully satisfies an issue may include `Dev-Completes: #123`.
The body marker remains required; the `RR-123` title prefix does not replace issue linking.

## Closure approval
The trusted post-Dev-deployment reconciler closes eligible issues after final PR checks, deployed SHA, smoke verification and project membership checks pass. The optional `dev-acceptance-verified` label can trigger a retry for product acceptance, but is not required for routine Dev completion.
