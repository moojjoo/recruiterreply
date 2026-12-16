"""RR-831 synthetic-only writer and independent version reader. No Terraform operations."""

import argparse
import base64
import errno
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile

REPO = "moojjoo/recruiterreply"
WORKFLOW = ".github/workflows/isolated-dev-recovery-rehearsal.yml"
ACCOUNT = "178522450316"
BUCKET = f"recruiterreply-terraform-state-{ACCOUNT}"
PREFIX = "rr831-recovery/pilot-synthetic/"
ROLE = "recruiterreply-dev-synthetic-writer"
COMMON = ("--bucket", BUCKET, "--expected-bucket-owner", ACCOUNT)


def require(ok):
    if not ok:
        raise ValueError("Synthetic recovery check failed")


def encode(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def command(*args, data=None):
    # Never forward CLI diagnostics, plaintext or credentials to the console.
    result = subprocess.run(args, input=data, capture_output=True, check=False, timeout=60)
    require(result.returncode == 0)
    return result.stdout


def github(path):
    return json.loads(command("gh", "api", "--method", "GET", f"repos/{REPO}/{path}"))


def aws(*args):
    return json.loads(command("aws", "--region", "us-east-1", "--output", "json",
                              "--no-cli-pager", *args))


def context(sha, run):
    require(re.fullmatch("[0-9a-f]{40}", sha) and re.fullmatch("[1-9][0-9]{0,19}", run))
    return {"purpose": "synthetic-first-write-v1", "account": ACCOUNT, "region": "us-east-1",
            "state_key": "recruiterreply/isolated-dev/foundation.tfstate", "bucket": BUCKET,
            "key": f"{PREFIX}{run}.age", "sha": sha, "run": run}


def preflight():
    env = os.environ
    sha, run = env["GITHUB_SHA"], env["GITHUB_RUN_ID"]
    ctx = context(sha, run)
    require(env["GITHUB_REPOSITORY"] == REPO and env["GITHUB_ACTOR_ID"] == "6118065"
            and env["GITHUB_REF"] == "refs/heads/main" and env["GITHUB_RUN_ATTEMPT"] == "1"
            and env["GITHUB_EVENT_NAME"] == "workflow_dispatch"
            and env["GITHUB_WORKFLOW_REF"] == f"{REPO}/{WORKFLOW}@refs/heads/main"
            and sha == env["EXPECTED_SHA"] == env["ENABLED_SHA"] and run == env["APPROVED_RUN"]
            and env["AWS_MAX_ATTEMPTS"] == "1" and not any(k.startswith("AWS_ENDPOINT_URL") for k in env))
    recipient = env["RECIPIENT"]
    require(re.fullmatch("age1(?:[a-z0-9]{58}|pq1[a-z0-9]{1952})", recipient)
            and digest(recipient.encode()) == env["RECIPIENT_SHA256"])
    require(command("git", "rev-parse", "HEAD").decode().strip() == sha == github("commits/main")["sha"])
    return ctx, recipient


def fixture(challenge):
    return {"version": 4, "serial": 1, "resources": [{"type": "fixture_only", "name": "partial"}],
            "challenge": challenge}


def seal(ctx, recipient):
    # Linux /dev/full fails writes with ENOSPC. No state path, backend or caller payload.
    challenge = secrets.token_hex(32)
    partial = fixture(challenge)
    serialized = encode(partial)
    with open("/dev/full", "wb", buffering=0) as backend:
        try:
            backend.write(serialized)
        except OSError as failure:
            if failure.errno != errno.ENOSPC:
                raise
        else:
            raise ValueError("Expected a failed synthetic write")
    envelope = {"context": ctx, "payload": partial, "payload_sha256": digest(serialized)}
    ciphertext = command("age", "-r", recipient, data=encode(envelope))
    require(ciphertext.startswith(b"age-encryption.org/v1\n") and len(ciphertext) < 16384)
    return ciphertext, digest(digest(challenge.encode()).encode())


def checksum(data):
    return base64.b64encode(hashlib.sha256(data).digest()).decode()


def validate_receipt(receipt, ctx):
    require(set(receipt) == {"run", "sha", "version", "cipher_sha256", "proof_sha256"})
    require(receipt["run"] == ctx["run"] and receipt["sha"] == ctx["sha"])
    require(receipt["version"] != "null" and re.fullmatch(r"[a-zA-Z0-9._+/=-]{1,1024}", receipt["version"]))
    for field in ("cipher_sha256", "proof_sha256"):
        require(re.fullmatch("[0-9a-f]{64}", receipt[field]))


def write():
    ctx, recipient = preflight()
    identity = aws("sts", "get-caller-identity")
    require(identity["Account"] == ACCOUNT and identity["Arn"] ==
            f"arn:aws:sts::{ACCOUNT}:assumed-role/{ROLE}/rr831-synthetic-{ctx['run']}")
    ciphertext, proof_hash = seal(ctx, recipient)
    with tempfile.TemporaryDirectory(dir="/dev/shm") as tmp:
        path = Path(tmp, "synthetic.age")
        path.write_bytes(ciphertext)
        result = aws("s3api", "put-object", *COMMON, "--key", ctx["key"], "--body", str(path),
                     "--if-none-match", "*", "--server-side-encryption", "AES256",
                     "--checksum-sha256", checksum(ciphertext))
    require(result["ChecksumSHA256"] == checksum(ciphertext) and result["ServerSideEncryption"] == "AES256")
    receipt = {"run": ctx["run"], "sha": ctx["sha"], "version": result["VersionId"],
               "cipher_sha256": digest(ciphertext), "proof_sha256": proof_hash}
    validate_receipt(receipt, ctx)
    # Only the nonsecret receipt goes to the authenticated run summary.
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        print("### Synthetic recovery receipt", "```json", encode(receipt).decode(), "```",
              sep="\n", file=summary)


def fetch(ctx, receipt):
    validate_receipt(receipt, ctx)
    run = github("actions/runs/" + ctx["run"])
    require(run["path"] == WORKFLOW and run["head_sha"] == ctx["sha"] and run["head_branch"] == "main"
            and run["event"] == "workflow_dispatch" and run["run_attempt"] == 1
            and run["conclusion"] == "success" and run["actor"]["id"] == 6118065)
    identity = aws("sts", "get-caller-identity")
    require(identity["Account"] == ACCOUNT and identity["Arn"].startswith(
        f"arn:aws:sts::{ACCOUNT}:assumed-role/recruiterreply-dev-synthetic-reader/"))
    with tempfile.TemporaryDirectory(dir="/dev/shm") as tmp:
        path = Path(tmp, "synthetic.age")
        result = aws("s3api", "get-object", *COMMON, "--key", ctx["key"],
                     "--version-id=" + receipt["version"], "--checksum-mode", "ENABLED", str(path))
        require(path.stat().st_size < 16384)
        data = path.read_bytes()
    require(result["VersionId"] == receipt["version"] and result["ServerSideEncryption"] == "AES256"
            and result["ChecksumSHA256"] == checksum(data) and digest(data) == receipt["cipher_sha256"])
    return data


def verify(ctx, receipt, plaintext):
    validate_receipt(receipt, ctx)
    challenge = json.loads(plaintext)["payload"]["challenge"]
    require(re.fullmatch("[0-9a-f]{64}", challenge))
    partial = fixture(challenge)
    require(plaintext == encode({"context": ctx, "payload": partial, "payload_sha256": digest(encode(partial))}))
    proof = digest(challenge.encode())
    require(digest(proof.encode()) == receipt["proof_sha256"])
    return proof


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="mode", required=True)
    for mode in ("preflight", "write", "fetch", "verify"):
        sub = modes.add_parser(mode)
        if mode in ("fetch", "verify"):
            sub.add_argument("sha")
            sub.add_argument("run")
            sub.add_argument("receipt", type=Path)
    args = parser.parse_args()
    if args.mode == "preflight":
        preflight()
    elif args.mode == "write":
        write()
    else:
        ctx = context(args.sha, args.run)
        receipt = json.loads(args.receipt.read_bytes())
        if args.mode == "fetch":
            require(not sys.stdout.isatty())
            sys.stdout.buffer.write(fetch(ctx, receipt))
        else:
            print(verify(ctx, receipt, sys.stdin.buffer.read(16384)))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError, RecursionError):
        sys.exit("Synthetic recovery failed. Preserve evidence and reconcile before any new dispatch.")
