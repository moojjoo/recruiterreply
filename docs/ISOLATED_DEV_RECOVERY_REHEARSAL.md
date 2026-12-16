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
