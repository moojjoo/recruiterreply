"""RR-831 protected, single-use pilot creation and read-only state inspection."""

import argparse
import base64
import stat
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time

REPO = "moojjoo/recruiterreply"
OWNER = 6118065
ACCOUNT = "178522450316"
BUCKET = f"recruiterreply-terraform-state-{ACCOUNT}"
PREFIX = "recruiterreply/isolated-dev/"
KEY = PREFIX + "foundation.tfstate"
ROOT = Path(__file__).resolve().parents[2] / "infra/aws/terraform/envs/dev-isolated"
AUDIT = ".github/workflows/terraform-readonly-dev-pilot.yml"
CHECK = "Verify empty isolated state and complete 21-create pilot"
WINDOW = 600


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def run(*args, stdin=None, code=0):
    # Keep command output private, including errors that may embed plan/state values.
    result = subprocess.run(args, cwd=ROOT, input=stdin, capture_output=True, check=False)
    require(result.returncode == code, f"{args[0]} operation failed. Stop and reconcile before retrying.")
    return result.stdout


def github(path):
    return json.loads(run("gh", "api", "--method", "GET", f"repos/{REPO}/{path}"))


def timestamp(value):
    return int(datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp())


def verify_review(review_id, sha):
    require(re.fullmatch(r"[1-9][0-9]{0,19}", review_id), "Invalid review run ID")
    path = f"actions/runs/{review_id}"
    review = github(path)
    require(review["path"] == AUDIT and review["event"] == "workflow_dispatch"
            and review["head_branch"] == "main" and review["head_sha"] == sha
            and review["conclusion"] == "success" and review["run_attempt"] == 1
            and 0 <= time.time() - timestamp(review["created_at"]) <= 86400,
            "Expected a successful protected pilot review of this main SHA within 24 hours")
    jobs = github(path + "/jobs")["jobs"]
    require(len(jobs) == 1 and jobs[0]["name"] == "isolated-dev-pilot-plan"
            and jobs[0]["conclusion"] == "success" and any(
                step["name"] == CHECK and step["conclusion"] == "success" for step in jobs[0]["steps"]
            ), "The exact create-only review step must have passed")


def preflight(mode):
    env = os.environ
    sha = env["EXPECTED_SHA"]
    require(env["GITHUB_REPOSITORY"] == REPO and env["GITHUB_EVENT_NAME"] == "workflow_dispatch"
            and env["GITHUB_REF"] == "refs/heads/main" and env["GITHUB_RUN_ATTEMPT"] == "1"
            and env["GITHUB_ACTOR_ID"] == str(OWNER) and re.fullmatch("[a-f0-9]{40}", sha)
            and sha == env["GITHUB_SHA"] == env["ENABLED_SHA"]
            and run("git", "rev-parse", "HEAD").decode().strip() == sha,
            "Expected first owner dispatch of the explicitly enabled main commit")
    require(github("commits/main")["sha"] == sha, "Main changed. Start a new review.")
    if mode == "provision":
        verify_review(env["REVIEW_RUN_ID"], sha)
    else:
        version = env["STATE_VERSION"]
        require(version != "null" and re.fullmatch(r"[a-zA-Z0-9._+/=-]{1,1024}", version),
                "An explicit version ID is required")


def s3(operation, *args):
    return json.loads(run("aws", "s3api", operation, "--region", "us-east-1",
                          "--expected-bucket-owner", ACCOUNT, "--bucket", BUCKET,
                          "--output", "json", "--no-paginate", *args))


def unused():
    current = s3("list-objects-v2", "--prefix", PREFIX, "--max-keys", "1")
    require(current.get("KeyCount") == 0 and current.get("IsTruncated") is False,
            "Found live state, lock or other object under the pilot prefix")
    history = s3("list-object-versions", "--prefix", PREFIX)
    # Native locking in a versioned bucket leaves noncurrent lock versions.
    require(history.get("IsTruncated") is False and all(
        item["Key"] == KEY + ".tflock" and (group == "DeleteMarkers" or not item["IsLatest"])
        for group in ("Versions", "DeleteMarkers") for item in history.get(group, [])
    ), "Historical state or incomplete inventory. Recovery review required.")


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def inspect_version(work):
    version = os.environ["STATE_VERSION"]
    file = work / "state"
    result = s3("get-object", "--key", KEY, "--version-id=" + version, str(file))
    require(result["VersionId"] == version, "Different state version returned")
    state = json.loads(file.read_bytes())
    require(state.get("version") == 4 and type(state.get("serial")) is int
            and state["serial"] >= 0 and isinstance(state.get("resources"), list)
            and state.get("lineage"), "Invalid state metadata")
    return (f"Inspection only. State serial {state['serial']}, {len(state['resources'])} resource blocks. "
            f"Version content SHA-256 {digest(file)}. No restoration performed.")


def decision(comments, command, start, now):
    require(start <= now < start + WINDOW, "Approval expired")
    # Approve only an original owner comment. Any later owner revocation wins.
    for comment in comments:
        if comment["user"]["id"] != OWNER or timestamp(comment["created_at"]) < start:
            continue
        if comment["body"].strip() == "/cancel-dev-pilot 831":
            raise RuntimeError("Owner cancelled this creation window")
    return any(c["user"]["id"] == OWNER and c["user"]["type"] == "User"
               and c["created_at"] == c["updated_at"] and start <= timestamp(c["created_at"]) <= now
               and c["body"] == command for c in comments)


def approval(command, start):
    since = datetime.fromtimestamp(start - 1, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    comments = github(f"issues/831/comments?since={since}&per_page=100")
    require(len(comments) < 100, "Approval history incomplete")
    return decision(comments, command, start, time.time())


RESCUE_BUCKET = f"recruiterreply-dev-rescue-{ACCOUNT}"
RESCUE_PREFIX = "pilot/incidents/"


def rescue_api(operation, *args):
    return json.loads(run("aws", "s3api", operation, "--region", "us-east-2",
                          "--bucket", RESCUE_BUCKET, "--expected-bucket-owner", ACCOUNT,
                          "--output", "json", "--no-paginate", *args))


def preserve(path, prefix):
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_size > 0,
            "Unsafe or empty recovery file")
    recipient = os.environ["RESCUE_RECIPIENT"]
    envelope = json.dumps({
        "run": os.environ["GITHUB_RUN_ID"], "sha": os.environ["EXPECTED_SHA"],
        "backend": f"s3://{BUCKET}/{KEY}", "prefix": prefix,
        "content": base64.b64encode(path.read_bytes()).decode(),
    }).encode()
    encrypted = run("age", "-r", recipient, stdin=envelope)
    require(encrypted.startswith(b"age-encryption.org/v1\n"), "Encryption failed")
    checksum = base64.b64encode(hashlib.sha256(encrypted).digest()).decode()
    key = f"{prefix}{os.environ['GITHUB_RUN_ID']}-{os.environ['EXPECTED_SHA']}.age"
    with tempfile.NamedTemporaryFile(dir="/dev/shm") as body:
        body.write(encrypted)
        body.flush()
        receipt = rescue_api("put-object", "--key", key, "--body", body.name,
                             "--if-none-match", "*", "--server-side-encryption", "AES256",
                             "--checksum-sha256", checksum)
    require(receipt.get("VersionId") and receipt["VersionId"] != "null"
            and receipt.get("ServerSideEncryption") == "AES256"
            and receipt.get("ChecksumSHA256") == checksum, "Unverified rescue write")


def check_rescue(work):
    require(not os.path.lexists(ROOT / "errored.tfstate"), "Existing local state. Freeze and reconcile.")
    history = rescue_api("list-object-versions", "--prefix", RESCUE_PREFIX, "--max-keys", "1")
    require(history.get("IsTruncated") is False and not history.get("Versions")
            and not history.get("DeleteMarkers"), "Prior rescue incident. Freeze and reconcile.")
    probe = work / "probe"
    probe.write_bytes(b"RR-831 recovery readiness")
    preserve(probe, "pilot/probes/")


def create(work):
    unused()
    run("terraform", "init", "-input=false", "-migrate-state=false", "-lockfile=readonly",
        "-backend-config=workspace_key_prefix=recruiterreply/isolated-dev/workspaces")
    plan = work / "pilot.tfplan"
    run("terraform", "plan", "-input=false", "-lock=true", "-lock-timeout=0s",
        "-detailed-exitcode", "-var-file=pilot.tfvars", "-out=" + str(plan), code=2)
    raw = run("terraform", "show", "-json", str(plan))
    evidence = run("jq", "-ser", "--arg", "mode", "remote", "-f", "review/check-plan.jq",
                   stdin=raw).decode()
    resources = {r["address"]: r["change"]["after"] for r in json.loads(raw)["resource_changes"]}
    boundary = f"arn:aws:iam::{ACCOUNT}:policy/recruiterreply-dev-isolated-host-boundary"
    require(resources["aws_iam_role.host[0]"].get("permissions_boundary") == boundary,
            "Expected the independently controlled host permissions boundary")
    unused()
    sha = os.environ["EXPECTED_SHA"]
    checksum = digest(plan)
    recipient = os.environ.get("RESCUE_RECIPIENT", "")
    require(re.fullmatch("age1(?:[a-z0-9]{58}|pq1[a-z0-9]{1952})", recipient),
            "Missing or invalid emergency age recipient")
    fingerprint = hashlib.sha256(recipient.encode()).hexdigest()
    start = int(time.time())
    command = (f"/create-dev-pilot 831 {os.environ['GITHUB_RUN_ID']} {sha} {checksum} "
               f"{ACCOUNT} us-east-1 {KEY} 21-creates USD19.58/month+usage rescue={fingerprint} expires={start + WINDOW}")
    print(evidence, "Review the plan scope and costs. Only the owner may approve on issue #831:",
          command, sep="\n", flush=True)
    while not approval(command, start):
        time.sleep(15)
    check_rescue(work)
    preflight("provision")
    unused()
    require(approval(command, start) and digest(plan) == checksum, "Plan or approval changed")
    # No retries, no regenerated plan and no provisioner-selected CLI arguments.
    try:
        run("terraform", "apply", "-input=false", "-lock=true", "-lock-timeout=0s", str(plan))
    finally:
        emergency = ROOT / "errored.tfstate"
        if os.path.lexists(emergency):
            try:
                preserve(emergency, RESCUE_PREFIX)
            except Exception:
                raise RuntimeError("CRITICAL: Rescue unconfirmed. Freeze all runs and reconcile inventory.") from None
            emergency.unlink()
            raise RuntimeError("Emergency state preserved. Freeze all runs and reconcile inventory.") from None
    require(set(run("terraform", "state", "list").decode().splitlines()) == set(resources),
            "State addresses differ from the reviewed plan. Freeze and reconcile.")
    return f"Created pilot from approved plan {checksum}. Verify inventory before any further work."


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=["provision", "recover"])
    parser.add_argument("--preflight", action="store_true")
    args = parser.parse_args()
    preflight(args.mode)
    if args.preflight:
        return
    identity = json.loads(run("aws", "sts", "get-caller-identity", "--output", "json"))
    expected = (f"arn:aws:sts::{ACCOUNT}:assumed-role/recruiterreply-dev-isolated-{args.mode}/"
                f"rr831-{args.mode}-{os.environ['GITHUB_RUN_ID']}")
    require(identity["Account"] == ACCOUNT and identity["Arn"] == expected, "Wrong AWS identity")
    require(not any(k.startswith(("TF_CLI_ARGS", "TF_VAR_", "TF_LOG", "AWS_ENDPOINT_URL"))
                    for k in os.environ), "Unexpected execution overrides")
    os.umask(0o077)
    os.environ.update(TF_WORKSPACE="default", TF_IN_AUTOMATION="1")
    with tempfile.TemporaryDirectory(dir="/dev/shm") as folder:
        work = Path(folder)
        summary = create(work) if args.mode == "provision" else inspect_version(work)
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as stream:
        print(summary, file=stream)


if __name__ == "__main__":
    main()
