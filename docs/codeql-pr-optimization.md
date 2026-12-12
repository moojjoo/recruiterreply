# CodeQL pull-request scanning

The CodeQL workflow analyzes **both** C# and JavaScript/TypeScript on every pull request to `main` and every push to `main`. No manual build is configured (`build-mode: none`).

## Why both languages always run

Issue #354 skipped one language on frontend-only and backend-only pull requests. That conflicts with the CodeQL `code_scanning` merge-protection rule in the `MainProtection` ruleset: GitHub expects a result for every configuration present on `main`. When one is missing, CodeQL reports a neutral "1 configuration not found" result and GitHub blocks the merge with "Code scanning is still expecting 1 result". Issue #844 restored both analyses.

Do not skip a language by path again while that rule is active. The C# analysis takes about two minutes and runs in parallel with the JavaScript/TypeScript analysis.

## Required checks

- Keep the CodeQL `code_scanning` merge-protection rule in the repository ruleset.
- `CodeQL required gate` runs with `if: always()` and succeeds only when both analyses succeed. Use this stable name if the ruleset requires a CodeQL status check.
- Do not enable a `code_quality` ruleset rule unless a separate CodeQL Code Quality workflow is configured; the security workflow's SARIF upload does not satisfy that different result type.

## Runtime measurement

Each analysis job reports its elapsed seconds in the GitHub Actions job summary.
