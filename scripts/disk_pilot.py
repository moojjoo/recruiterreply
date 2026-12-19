#!/usr/bin/env python3
"""Preview or execute one independently signed local backend image removal."""
import argparse
import fcntl
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

sys.dont_write_bytecode = True

from retention_evidence import DIGEST, github, require, resolve

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("prune", HERE / "recruiterreply-image-prune.py")
prune = importlib.util.module_from_spec(spec)
spec.loader.exec_module(prune)
REPO = prune.DEFAULT_REPO
SIGNERS = Path("/etc/recruiterreply/disk-pilot-allowed-signers")
RECEIPTS = Path("/var/lib/recruiterreply/disk-pilot")
TTL = 900


def checksum(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def release_history():
    policy = json.loads(subprocess.check_output(["node", HERE / "pilot-history.cjs"], timeout=180))
    require(set(policy) == set(prune.POLICY_LIMITS) and all(policy.values()), "incomplete history")
    evidence = resolve(policy, REPO)
    require(prune.evidence_complete(evidence, policy, REPO), "unverified rollback releases")
    return policy, evidence


def check_idle(revision):
    require(json.loads(github("commits/main"))["sha"] == revision, "main changed")
    # A standalone maintenance window excludes all active Actions jobs, including
    # pending promotions and rebuilds. A busy repository must retry later.
    for status in ("in_progress", "queued", "waiting", "pending", "requested"):
        runs = json.loads(github(f"actions/runs?status={status}&per_page=1"))
        require(runs["total_count"] == 0, "Actions activity detected")


class MissingImage(ValueError):
    """ECR explicitly confirmed that this exact image is absent."""


def manifest(digest):
    require(DIGEST.fullmatch(digest), "invalid image digest")
    response = json.loads(subprocess.check_output([
        "aws", "ecr", "batch-get-image", "--region", REPO.split(".")[3],
        "--registry-id", REPO.split(".")[0], "--repository-name", "recruiterreply-backend",
        "--image-ids", "imageDigest=" + digest, "--output", "json"], timeout=30))
    if not response["images"] and len(response["failures"]) == 1:
        failure = response["failures"][0]
        if failure["failureCode"] == "ImageNotFound" and failure["imageId"]["imageDigest"] == digest:
            raise MissingImage("image no longer available")
    require(not response["failures"] and len(response["images"]) == 1, "recovery image unavailable")
    image = response["images"][0]
    raw = image["imageManifest"]
    require(image["imageId"]["imageDigest"] == digest
            and "sha256:" + hashlib.sha256(raw.encode()).hexdigest() == digest,
            "ECR digest mismatch")
    return json.loads(raw)


def identities(digest, platform):
    chain = {digest}
    record = manifest(digest)
    if "manifests" in record:
        matches = [entry["digest"] for entry in record["manifests"]
                   if entry["platform"]["os"] == platform["os"]
                   and entry["platform"]["architecture"] == platform["architecture"]]
        require(len(matches) == 1, "ambiguous platform")
        chain.add(matches[0])
        record = manifest(matches[0])
    config = record["config"]["digest"]
    require(DIGEST.fullmatch(config), "invalid image identity")
    return chain | {config}


def containers():
    ids = prune.docker("ps", "-aq", "--no-trunc").splitlines()
    require(ids, "no containers found")
    rows = json.loads(prune.docker("container", "inspect", *ids))
    result = {}
    for row in rows:
        state = row["State"]
        health = state.get("Health", {}).get("Status")
        require(state["Status"] in ("running", "exited", "created")
                and health in (None, "healthy"), "unstable container")
        result[row["Name"]] = [row["Id"], row["Image"], state["Status"], health,
                               row["RestartCount"], state["StartedAt"]]
    require(result.get("/recruiterreply-postgres", [])[2:4] == ["running", "healthy"],
            "database unhealthy")
    require(len(result) == len(ids), "incomplete container inventory")
    return result


def inventory(images):
    return {image["Id"]: [sorted(image.get("RepoTags") or []),
                          sorted(image.get("RepoDigests") or []), image["Created"]]
            for image in images}


def select(images, services, policy, evidence, protected, platform):
    used = {row[1] for row in services.values()}
    _, pinned, retained, candidates = prune.plan_with_policy(
        images, used, REPO, policy, evidence=evidence)
    fingerprint = prune.plan_digest(REPO, policy, pinned, retained, candidates, evidence)
    for image in reversed(candidates):
        refs = prune.target_digests(image, REPO)
        if len(refs) != 1 or prune.target_tags(image, REPO) or image["Id"] in protected:
            continue
        if image["Os"] != platform["os"] or image["Architecture"] != platform["architecture"]:
            continue
        try:
            chain = identities(refs[0].split("@")[1], platform)
        except MissingImage:
            continue
        require(image["Id"] in chain, "recovery identity mismatch")
        if chain.isdisjoint(protected | used):
            return fingerprint, image, refs[0]
    raise ValueError("no eligible digest-only image")


def capacity(path, budget):
    usage = shutil.disk_usage(path)
    # df excludes reserved blocks from the denominator and rounds upward.
    usable = usage.used + usage.free
    required = usage.used + budget - (usable * 79 // 100)
    return {"free_bytes": usage.free, "shortfall_bytes": max(0, required),
            "available_inodes": os.statvfs(path).f_favail}


def snapshot(request):
    path = Path(request["path"]).resolve(strict=True)
    root = Path(prune.docker("info", "--format", "{{.DockerRootDir}}"))
    require(path.is_dir() and root.is_dir(), "invalid host paths")
    require(root.stat().st_dev == path.stat().st_dev, "different filesystems")
    revision = subprocess.check_output(["git", "-C", HERE, "rev-parse", "HEAD"], text=True).strip()
    require(not subprocess.check_output(["git", "-C", HERE, "status", "--porcelain"]),
            "use a clean reviewed checkout")
    check_idle(revision)
    policy, evidence = release_history()
    services = containers()
    images = prune.inspect_images()
    platform = request["platform"]
    protected = set(evidence["digests"].values()) | {request["dev_digest"]}
    protected_ids = set()
    for digest in sorted(protected):
        protected_ids.update(identities(digest, platform))
    fingerprint, image, ref = select(images, services, policy, evidence, protected_ids, platform)
    state = inventory(images)
    require(len(state) == len(images), "ambiguous inventory")
    require(sum(ref in tags or ref in digests for tags, digests, _ in state.values()) == 1,
            "duplicate digest")
    plan = {"request": request, "revision": revision, "host": Path("/etc/machine-id").read_text().strip(),
            "engine": prune.docker("info", "--format", "{{.ID}}"), "repository": REPO,
            "plan_digest": fingerprint, "inventory": state, "services": services,
            "image": image["Id"], "reference": ref, "mount": path.stat().st_dev,
            "rollback": evidence, "policy": policy}
    require(plan["host"] and plan["engine"], "missing host identity")
    return plan, state


def validate(request):
    require(type(request["issued"]) is int and 0 <= time.time() - request["issued"] < TTL,
            "expired or future pilot")
    require(type(request["peak_bytes"]) is int and request["peak_bytes"] > 0
            and type(request["reserve_bytes"]) is int and request["reserve_bytes"] > 0,
            "missing peak or reserve budget")
    require(request["platform"]["os"] == "linux"
            and request["platform"]["architecture"] in ("amd64", "arm64"), "invalid platform")
    require(isinstance(request["budget_basis"], str) and request["budget_basis"].strip(),
            "missing layer budget evidence")
    require(DIGEST.fullmatch(request["dev_digest"]), "invalid Dev digest")
    require(Path(request["path"]).is_absolute(), "absolute deployment path required")


def execute(plan, state):
    request = plan["request"]
    require(release_history() == (plan["policy"], plan["rollback"]), "release history changed")
    check_idle(plan["revision"])
    require(inventory(prune.inspect_images()) == state and containers() == plan["services"],
            "inventory or services changed")
    budget = request["peak_bytes"] + request["reserve_bytes"]
    before = capacity(request["path"], budget)
    require(before["shortfall_bytes"] > 0, "sufficient capacity already available")
    validate(request)
    # Consume approval before Docker runs. Even a timeout requires a new review.
    with (RECEIPTS / checksum(plan)).open("x") as receipt:
        receipt.write(plan["reference"] + "\n")
        receipt.flush()
        os.fsync(receipt.fileno())
    directory = os.open(RECEIPTS, os.O_DIRECTORY)
    try:
        os.fsync(directory)
    finally:
        os.close(directory)
    print(json.dumps({"attempt": plan["reference"], "before": before}), flush=True)
    prune.docker("image", "rm", "--no-prune", plan["reference"])
    after = capacity(request["path"], budget)
    print(json.dumps({"after": after, "net_free_bytes": after["free_bytes"] - before["free_bytes"]}),
          flush=True)
    state = state.copy()
    del state[plan["image"]]
    require(inventory(prune.inspect_images()) == state and containers() == plan["services"],
            "unexpected post-removal state; reconcile before retry")
    require(after["free_bytes"] > before["free_bytes"], "no measurable benefit; stop")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("request", type=Path, help="budget request or signed preview JSON")
    parser.add_argument("--signature", type=Path, help="detached owner signature enables one removal")
    args = parser.parse_args()
    # Never combine a local filesystem/lock with a remote Docker daemon.
    os.environ.pop("DOCKER_CONTEXT", None)
    os.environ["DOCKER_HOST"] = "unix:///var/run/docker.sock"
    raw = args.request.read_bytes()
    document = json.loads(raw)
    if args.signature:
        subprocess.run(["ssh-keygen", "-Y", "verify", "-f", SIGNERS, "-I", "moojjoo",
                        "-n", "recruiterreply-disk-pilot", "-s", args.signature],
                       input=raw, check=True, stdout=sys.stderr)
        request = document["request"]
    else:
        request = document
    validate(request)
    with open(prune.LOCK, "a+") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        plan, state = snapshot(request)
        if args.signature:
            require(plan == document, "approved plan changed")
            execute(plan, state)
        else:
            validate(request)
            budget = request["peak_bytes"] + request["reserve_bytes"]
            print(json.dumps(capacity(request["path"], budget)), file=sys.stderr)
            print(json.dumps(plan, sort_keys=True))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError) as error:
        print("Pilot stopped:", str(error) if type(error) is ValueError else type(error).__name__, file=sys.stderr)
        sys.exit(2)
