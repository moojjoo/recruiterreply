# Terraform global reconciliation (#939)

Goal: a reviewed `infra/aws/terraform/global` plan whose only Production change
is the security headers policy (#653), so #930 can apply it. This record keeps
classifications and decisions only. It holds no raw plan or state output.

Evidence: owner-run read-only refresh-only and targeted plans (Terraform 1.14.3,
AWS provider 6.60.0 lock) on 2026-12-19, plus read-only Cognito reads.

## Classification

### 1. Dependency expansion (configuration changes)

| Symptom | Cause | Fix |
| --- | --- | --- |
| Production certificate validation records planned for replacement | Frontend counts/for_each keyed off `aws_s3_bucket.this`, so any bucket change deferred the Route 53 zone read | Keyed off `local.buckets` (input map) |
| `Invalid index` in bucket policy document | Orphaned Test bucket instances indexed into the policy | Same rekey |
| Production distribution origin, OAC, error TTL, comment, bucket policy diffs | Config never matched live | Aligned to live: origin `prod-frontend-s3-origin`, OAC `recruiterreply-prod-oac`, error TTL 60, live comment, live policy sid/`StringEquals` |
| Certificate and viewer-request function swap | Live certificate `fe08ab70…` and `recruiterreply-prod-route53-router` attached outside the global module on 2026-12-15 | Pinned with validated `prod_viewer_certificate_arn` / `prod_viewer_request_function_arn` |

Earlier preview before the certificate lookup guard and final edits showed the Production
distribution changing `default_cache_behavior[0].response_headers_policy_id`,
plus re-adding the `Application`, `Environment` and `ManagedBy` tags, plus creating
`aws_cloudfront_response_headers_policy.prod_security[0]`. The module-managed
certificate (`35900f57…`) and `spa_router` stay managed but unattached.

### 2. Missing audit inputs (fixed here)

`.github/config/terraform-audit-global.json` omitted live Dev settings, so the
full plan deleted them. Added, matching live values read on 2026-12-19:

- `private_environment_application_managed_login_domains.dev` =
  `app-auth-dev.recruiterreply.com` (managed login v2, ACTIVE)
- `private_environment_application_managed_login_certificate_arns.dev` = the
  live ACM certificate `61c56203…`
- `cognito_bff_managed_login_branding_environments` = `["dev"]` (branding exists live)
- `cognito_bff_supported_identity_providers.dev` = `["COGNITO", "Google"]`
  (live; #831 keeps the Dev Google provider)

Left off: passwordless email OTP. Live first factors are password only.
`test_reviewed_manifest_preserves_live_dev_managed_login_and_google` makes these
inputs required.

### 3. Ownership conflict with Test (owned by #831)

Targeting the Production distribution pulls in `module.private_edge_function`
through `var.private_edge_function_arns`. The plan then also includes:

- destroying orphaned `module.private_edge_function["test"]`. Its
  `aws_lambda_function.edge` has `prevent_destroy`, so the plan fails with
  "Instance cannot be destroyed"
- deleting the Test OAC, the Test edge role and policy, and
  `private_edge_runtime_state["test"]` (the oauth replay table)
- updating the Dev edge Lambda. The state `source_code_hash` comes from an older
  package, but live already runs the current code, so the update only publishes
  an identical new version

This change does not touch Test. #831 decides how Test is retired (state
removal or a reviewed destroy) before #930.

### 4. Actual drift (owner decisions; not hidden in config)

| Resource | Live vs config | Decision needed |
| --- | --- | --- |
| Dev application user pool (changed 2026-11-29 outside the global module) | Password minimum 6 vs 14; email `COGNITO_DEFAULT` vs `DEVELOPER`/SES; no auto-verified attributes vs `email` | Restore Terraform values (recommended) or adopt live |
| Testers pools (dev, test) | Email MFA message edited live | Adopt live text or revert |
| `aws_iam_role.terraform_audit` | Inline policy differs | Review diff; restore or codify |
| `module.github_oidc` `github_actions` | Inline policy and assume-role policy differ | Review trust scope before any apply |
| `github_actions_deploy` policy | Differs | Review; restore or codify |
| Production `www` A/AAAA records | Differ | Confirm the intended target, then codify |
| CloudFront function | `key_value_store_associations` and tags differ | Codify or revert |

**Blocked.** These are partial observations from earlier previews. No complete,
independently verified plan exists for this revision. Do not apply any preview.
A merge of #831 cannot establish live state or remove these conflicts.

## Ownership and release gates

1. Compare the global root in `infra/aws/terraform/global` with the separate
   `infra/aws/rout53/route53.tf` declarations for the distribution, certificate,
   router, OAC, bucket policy and www records. Verify the backend key, workspace,
   exact revision, provider lock, account, region, effective inputs and actual
   state owner for each resource privately. Freeze both writers until there is
   one confirmed owner per object. A declaration alone cannot prove ownership.
   Any transfer needs a verified recoverable backup, separate review of exact
   addresses, owner authorization and a recovery plan.
2. The private audit collector reads the attached certificate via CloudFront.
   Terraform checks the supplied viewer certificate against the
   reviewed ARN digest. A mismatch blocks planning, even for a valid new cert.
   Confirm live attachment, both aliases and renewal status. Never update the
   digest merely to pass the guard. Check the router code and associations.
3. Keep Test intact under #831. Resolve dependency expansion and reconcile
   Dev package drift, tags and other differences separately. Revert this patch
   before application if it selects a wrong resource. Never apply the old drift.
4. Generate fresh full and scoped saved plans with reviewed inputs. Inspect
   private plan JSON for errors, incomplete checks, drift, deferred actions,
   output changes and unknown values. Reject all except necessary computed
   fields of the new policy and its generated attachment ID. Require exactly
   one policy creation and one in-place Production default cache behavior
   attachment. Reject tag changes, deletes, replacements, Dev or Test changes,
   Lambda publishes and any unrelated difference. Check origins, aliases,
   OAC, TLS, routing, error handling and cache behavior remain identical.
5. Require independent review and separate #930 owner approval for that exact
   saved plan. Regenerate and repeat review after any input, state, source or
   live change. Verify both public hosts and SPA routes against #930 including
   HSTS, nosniff, frame denial and referrer policy. Check Dev remains healthy.
6. On failure stop and preserve evidence. Separately review and authorize an
   attachment-only rollback to the recorded prior policy setting. Leave the
   policy resource intact. Verify TLS, headers, routing and health again.
