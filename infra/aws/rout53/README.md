# Production ownership handoff (#954)

**Hold all writes.** This local root requires an existing state. Never initialize a new environment from it. The global S3 state already tracks the same eight objects. Seven removed blocks with destroy disabled propose to forget their local bindings. Importing them again would create a second problem.

| Production objects | Owner following the proposed handoff |
| --- | --- |
| CloudFront distribution and origin access control | Global frontend |
| Origin bucket, policy, public access block and ownership controls | Global frontend |
| Apex and www validation CNAMEs used for certificate renewal | Global frontend |
| Serving ACM certificate, validation waiter and viewer function | This root |
| Hosted zone and both API A records | This root |

Keep both ACM certificates and verify both sets of validation requirements against live DNS. Verify the attached certificate and viewer function against the distribution. Stop if the global configuration would switch either attachment. Keep frontend alias creation disabled in this root.

## Review procedure

1. Freeze both writers. Verify account, region, workspace, operator state path, lineage, serial and current S3 version. Independently restore fresh encrypted backups, compare bytes and list addresses offline. Verify recovery access separately from the operator machine. Stop on any mismatch or concurrent write.
2. Use locked providers and Terraform 1.7 or later for removed blocks. Use the rehearsed CLI version 1.14.3 for plan JSON review. Supply the existing shared API address as api_target_ipv4. Set prod_cloudfront_distribution_id and prod_frontend_bucket_name from verified global Production identities and compare to existing local outputs. Remove obsolete create_cloudfront_distribution and cloudfront_tls_min_protocol_version inputs. Leave create_frontend_records false.
3. Generate fresh full plans with refresh for both roots using reviewed inputs and isolated copies for rehearsal. Never target a subset. Keep binary plans and terraform show -json output in restricted temporary memory storage. Treat all files as secrets. Run the following from this directory with private file paths.

```bash
python3 -B -m unittest discover -s review
python3 -B review/check_handoff.py "$LOCAL_PLAN_JSON" "$GLOBAL_PLAN_JSON"
```

4. Require eight exact forget actions locally, six retained managed instances, stable outputs and no AWS operations, drift or unresolved checks in either plan. The helper compares plan actions, IDs and validation record content. Independently verify provenance, completeness, live attachments, unique ownership across all states and absence of unrelated changes. A successful check grants no authority.
5. Obtain independent review and explicit owner authorization for the exact saved local plan after rechecking freshness. The global root requires no apply for this handoff. Afterwards verify the eight bindings exist only globally, both full plans are clean and TLS, redirects, routing, origin access and both APIs still work. Securely dispose of temporary files.

Before execution discard plans and revert this proposal to withdraw. After a partial write freeze both roots, preserve fresh snapshots, compare lineage and serial, and separately review recovery of affected bindings and matching configuration. Never overwrite intervening writes.

The initial local rehearsal reported certificate and function drift. The global preview failed on protected Test infrastructure. Resolve both before proceeding. Environment isolation, Test retirement and Production headers are separate operations.

## Test session encryption hold

Until #831 retires the external Test session table, require both existing Test KMS bindings in the global plan. The checker rejects a missing binding, a new key, a disabled key or an alias pointing elsewhere. Independently compare the live table encryption ARN to the alias target and verify key status before any operation. A Terraform postcondition can run after creation if state is missing. Never rely on it alone. A missing binding requires investigation and separate recovery review. Revisit this check with the approved retirement change.
