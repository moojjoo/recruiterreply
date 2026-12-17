# RR-831 failed first write rehearsal

**Hold creation.** A first state write can fail after some resources already
exist. There may be no previous state version to inspect. An empty backend
alone cannot establish that creation did nothing.

This standalone exercise starts at the point where the failed writer still
has a synthetic partial record in memory. It tests what a recovery operator
would need to verify before accepting a copy for investigation. It grants no
permission to provision, dispatch, restore, retry or change infrastructure.

## Run locally

Use Linux with Python 3.11 or newer, the Python `cryptography` package and
a writable `/dev/shm`. Run from the repository root.

```bash
python3 -I -B tests/offline/test_isolated_dev_recovery.py
```

Expect nine passing tests. The [fixture](../tests/offline/test_isolated_dev_recovery.py)
generates its own synthetic record and random key. It takes no state input
and uses no cloud credentials, network, Terraform, or deployment code. Only
encrypted fixture data enters a private temporary directory. The suite leaves
no durable archive. Record the commit and test counts only.

## What the rehearsal checks

- Start with a synthetic first serial, one partial resource block and a unique
  marker. Encrypt in memory using AES-256-GCM with a fresh nonce and an
  authenticated run context. Keep the expected SHA-256 receipt separately
  in memory.
- Stage ciphertext in a private directory, sync the file and publish with a
  hard link that cannot overwrite an existing copy. A simulated sync failure
  must leave no published copy. A duplicate capture must preserve the first.
- Clear the source fixture and inspect the copy. Verify owner and file
  permissions, authentication, receipt, lineage, serial and synthetic resource
  shape. Only the serial and resource count are returned.
- Reject missing, symlinked, group-readable, truncated or modified evidence,
  a mismatched key, run or receipt, and validly encrypted unexpected records.
  The synthetic serial and resource count are fixture expectations only.

## Remaining blockers before creation

The existing CI Terraform contract tests invoke this suite. One test spawns
a fresh writer with only a public recipient. It publishes ciphertext to
temporary memory-backed storage and sends a receipt with the AES key wrapped
using RSA-OAEP to the parent over a pipe. The reader waits for writer exit
before decryption. Both processes use the same OS account on one runner.
This fixture uses ephemeral test keys and does not exercise the bootstrap
age recipient, the Terraform failure handler or remote storage. It cannot prove
independent key custody, memory erasure, crash durability, or access control
between principals. Clearing a Python dictionary models loss of input only.
A terminated hosted runner could lose all of its local files.

1. Design and separately approve restricted storage outside the runner,
   independent recovery access, encryption and key recovery, retention, and
   an authenticated receipt bound to the approved run and state destination.
   Keep state and keys out of GitHub logs, summaries and artifacts.
2. Rehearse a failed backend write and lost runner using synthetic data
   on the approved execution path. Verify an authorized independent operator
   can find and validate the exact copy after the writer disappears. Prove
   handling of failures before any copy exists as well as during transfer.
   The current [execution guard](../.github/scripts/isolated_dev.py) has no
   such preservation path. The inspection role only reads existing versions.
3. If a real write fails, freeze further writes, preserve evidence and
   reconcile inventory, ownership, locks and versions under the
   [recovery decisions](ISOLATED_DEV_CREATION.md#recovery-decisions).
   Missing or rejected evidence requires independent inventory and reviewed
   reconciliation. No automatic retry, state replacement or cleanup follows
   from a successful inspection.

## Hosted rehearsal proposal · disabled

The [manual workflow](../.github/workflows/isolated-dev-recovery-rehearsal.yml)
and [helper](../.github/scripts/synthetic_recovery.py) are for #831 synthetic
evidence only. Source approval does not authorize activation, role creation,
an upload, changes to the Terraform workflows or any infrastructure operation.
The existing provisioner and recovery role retain their original permissions.

The writer generates a fixture with one partial resource and a random challenge.
It attempts an unbuffered first write to Linux `/dev/full`. Only the expected
out-of-space error triggers encryption. This exercises a local failure with
the original bytes still available. It cannot establish that Terraform will
emit a usable file on an S3 error or that capture survives runner termination
before upload. Real pilot creation remains blocked on those failure cases,
a separately reviewed integration and independent recovery evidence.

Run the offline contracts from the repository root with Python 3.11+ on Linux.

```bash
python3 -I -B .github/scripts/tests/test_synthetic_recovery.py -v
node --test .github/scripts/tests/terraform-readonly-dev-isolated.test.cjs
```

GitHub and AWS calls are test doubles. With age and age-keygen on PATH the
additional encryption test uses a disposable identity in private temporary
storage. It skips when the tools are absent. The hosted writer pins the
[age v1.4.0 release](https://github.com/FiloSottile/age/releases/tag/v1.4.0)
by archive checksum. Only the independent custodian handles the real identity.

### Workflow identity before activation

The [manual caller](../.github/workflows/isolated-dev-recovery-rehearsal.yml)
pins the [reusable writer](https://github.com/moojjoo/recruiterreply/blob/f9c4e4d0b1cccf585d6473714521bd67bbff658c/.github/workflows/isolated-dev-recovery-writer.yml)
from [PR #913](https://github.com/moojjoo/recruiterreply/pull/913).
The proposed trust must require the following exact
[GitHub job_workflow_ref](https://docs.github.com/en/actions/reference/security/oidc)
using the [AWS claim mapping](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_policies_iam-condition-keys.html).

```text
moojjoo/recruiterreply/.github/workflows/isolated-dev-recovery-writer.yml@f9c4e4d0b1cccf585d6473714521bd67bbff658c
```

The pin identifies the reviewed writer. The dispatch SHA must identify the
current main commit containing the caller. The writer checks the SHA-256 of
the caller checkout's helper before executing it. For helper changes, review
the new writer and checksum together, then update the caller and proposed
trust to the same merged revision under separate approvals. Do not loosen
the trust to a branch or workflow name.

Before granting storage access, verify issuer, audience, repository and owner
IDs, actor, caller, environment and pinned reusable workflow claims. Never
log an OIDC token. The source change alone configures no trust, environment
or activation variables. Keep dispatch disabled pending separate approval.

### Identity-only check under review

The manual caller still uses the two-input writer pinned above. It cannot
select this diagnostic. The proposed reusable workflow requires an explicit
mode. A future caller change must pin the reviewed writer commit and pass
the literal `identity` with no recipient for an identity check. Never count
a skipped job or a green caller alone as proof. Require a successful
`identity-check` job for the approved run and a skipped `synthetic-writer`.

Run the local tests without credentials from the repository root.

```bash
node --test .github/scripts/tests/recovery-identity.test.cjs
node --test .github/scripts/tests/terraform-readonly-dev-isolated.test.cjs
```

The tests use disposable in-memory signing keys and simulated responses.
The hosted job would request a token for the STS audience from GitHub and
check its RS256 signature against [GitHub's public signing keys](https://token.actions.githubusercontent.com/.well-known/jwks).
The [verifier](../.github/scripts/recovery-identity.cjs) checks the issuer,
audience, validity window, environment subject, repository, owner, actor,
event, main ref, caller and reusable workflow revisions, run and first
attempt against [GitHub's OIDC claims](https://docs.github.com/en/actions/reference/security/oidc).
It emits a fixed pass or fail message. Never print tokens, claim payloads
or request headers to diagnose a failure.

Before any separately approved hosted check, verify the protected
environment, current main revision and caller pin. The diagnostic uses
`RR831_IDENTITY_SHA` at repository scope for the caller commit and
`RR831_IDENTITY_WRITER_SHA` and `RR831_IDENTITY_RUN_ID` at environment
scope for the pinned writer commit and the pending run. Verify there are
no shadowing values. Keep all write activation variables absent.

The identity job has no AWS authentication or storage step. Its token can
carry the same audience and workflow identity as a write job. Keep AWS trust
disabled during the diagnostic and until its tokens expire. Withdraw the
diagnostic approvals before separately considering any write access.
Only explicit `write` mode with a recipient hash can enter the write job.
An identity pass alone cannot establish AWS policy enforcement, encrypted
storage, independent recovery or Terraform failure handling.

### Access plan requiring separate review

- Require a dedicated GitHub environment `isolated-dev-recovery-rehearsal`
  restricted to main, owner review, no administrator bypass. Verify it before
  setting any activation variable. Never dispatch to create an environment.
- Review a separate 15-minute writer session in account `178522450316`,
  region `us-east-1`, role `recruiterreply-dev-synthetic-writer`. Require
  OIDC trust limited to the repository and owner IDs, STS audience, main,
  this environment and the exact reviewed workflow identity. Verify actual
  claim availability before any grant. Deny other workflows. The role itself
  must limit writes to synthetic evidence and enforce AES256 and
  [conditional creation](https://docs.aws.amazon.com/AmazonS3/latest/userguide/conditional-writes-enforce.html).
  The job further restricts its session to a single PutObject at
  `s3://recruiterreply-terraform-state-178522450316/rr831-recovery/pilot-synthetic/<run-id>.age`.
  Grant no list, read, overwrite, delete, Terraform state or infrastructure access.
- Require a separately authenticated custodian using
  `recruiterreply-dev-synthetic-reader`. Permit only GetObjectVersion for
  the exact object and version on the authenticated receipt. No trust for
  the writer or GitHub workflow. No other object access, writes or restoration.
- Independently confirm bucket ownership, public access blocks, versioning,
  no existing versions, markers or uploads at the proposed key, and retention
  compatible with at least 30 days and any open investigation. No automatic
  cleanup. Any deletion requires separate approval.

### Future owner window

1. After access review and separate authorization, configure the public age
   recipient as environment variable `RR831_REHEARSAL_RECIPIENT`. Independently
   verify its SHA-256 over the ASCII recipient without a trailing newline.
   Keep `RR831_REHEARSAL_RUN_ID` environment-only. Neither variable should
   exist at repository or organization scope.
2. Set the **repository** variable `RR831_REHEARSAL_SHA` to the approved
   main SHA for this window only. The job guard runs before the environment
   loads. Dispatch from main as the owner with that SHA and recipient digest.
   While environment review is pending, set **environment** variable
   `RR831_REHEARSAL_RUN_ID` to this dispatch ID. Verify the workflow, SHA,
   first attempt, actor and inputs before approving. Any mismatch or missing
   variable must block execution. A skipped job is not evidence.
3. After the writer exits, withdraw activation by clearing the SHA and
   approved run ID. Keep the original authenticated GitHub summary. It contains
   only the run, commit, version ID and ciphertext and proof hashes. Treat
   these as public metadata. Never upload payloads, keys or credentials.
   If the run failed, timed out, lost the receipt or returned an unexpected
   checksum, freeze and reconcile that exact key independently. A failed job
   can still have written an object. Never rerun automatically.
4. On a separate trusted Linux system use the reviewed source and a separate
   read session. Confirm the owner-approved run, SHA and successful writer
   completion in GitHub. Copy the receipt JSON directly from its authenticated
   job summary into a local restricted `receipt.json`. Reject forwarded or
   unverified receipts. Set `SHA` and `RUN` independently from the approved
   record. The custodian supplies a local decrypt command through their own
   key manager. The example uses the placeholder `custodian_decrypt` for that
   command. It must read ciphertext on stdin and emit plaintext only to the pipe.

```bash
set -euo pipefail
helper=.github/scripts/synthetic_recovery.py
python3 -I "$helper" fetch "$SHA" "$RUN" receipt.json |
  custodian_decrypt |
  python3 -I "$helper" verify "$SHA" "$RUN" receipt.json
```

5. Return only the derived proof through an authenticated private channel.
   The reviewer compares SHA-256 of the ASCII proof without a newline with
   `proof_sha256` from the original summary. Record the result, run and SHA.
   A nonzero pipeline exit or mismatched proof fails the rehearsal. Preserve
   all evidence and investigate. A pass grants no permission to launch Dev.
