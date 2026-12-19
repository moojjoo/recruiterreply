#!/usr/bin/env python3
"""RecruiterReply EC2 backend-image retention. Dry-run by default.

Policy-based apply removes digest references only with complete rollback
evidence; otherwise it falls back to a preview. Apply can also require a
preview digest to prevent stale approval.
"""
import argparse
import base64
from datetime import datetime, timedelta, timezone
import fcntl
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import time

DEFAULT_REPO = "178522450316.dkr.ecr.us-east-1.amazonaws.com/recruiterreply-backend"
LOCK = "/tmp/recruiterreply-docker-deploy.lock"
POLICY_LIMITS = {"dev": 10, "test": 5, "prod": 4}
# No local age window: ECR holds release history and rollback pulls from it.
# Images with unknown or future timestamps still stay (fail closed).
LOCAL_RETENTION_DAYS = 0
LOCAL_RELEASE_FLOOR = 3  # Current/in-flight release plus up to two fallbacks.
FULL_SHA = re.compile(r"[a-f0-9]{40}")


def docker(*args):
    return subprocess.check_output(["docker", *args], text=True).strip()


def inspect_images():
    ids = list(dict.fromkeys(docker("image", "ls", "-aq", "--no-trunc").splitlines()))
    return json.loads(docker("image", "inspect", *ids)) if ids else []


def referenced_images():
    ids = docker("ps", "-aq", "--no-trunc").splitlines()
    return {c["Image"] for c in json.loads(docker("inspect", *ids))} if ids else set()


def disk_metrics():
    usage = subprocess.check_output(["df", "-Pk", "/"], text=True).splitlines()[-1].split()
    return {
        "root_total_kb": int(usage[1]),
        "root_used_kb": int(usage[2]),
        "root_available_kb": int(usage[3]),
        "root_used_percent": int(usage[4].rstrip("%")),
        "docker_system_df": docker("system", "df"),
    }


def plan(images, referenced, repo, keep):
    backend = [i for i in images if any(t.startswith(repo + ":") for t in (i.get("RepoTags") or []))]
    backend.sort(key=lambda i: (i["Created"], i["Id"]), reverse=True)
    pinned = [i for i in backend if i["Id"] in referenced]
    available = [i for i in backend if i["Id"] not in referenced]
    retained = available[:max(0, keep - len(pinned))]
    return backend, pinned, retained, available[len(retained):]


def load_policy(path):
    try:
        policy = json.loads(pathlib.Path(path).read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise ValueError(f"cannot read retention policy: {error}") from error
    if not isinstance(policy, dict) or set(policy) != set(POLICY_LIMITS):
        raise ValueError("retention policy must contain exactly dev, test, and prod")
    for environment, limit in POLICY_LIMITS.items():
        values = policy[environment]
        if not isinstance(values, list) or not values:
            raise ValueError(f"retention policy {environment} history must be a non-empty list")
        if len(values) > limit:
            raise ValueError(f"retention policy {environment} exceeds limit {limit}")
        if len(values) != len(set(values)) or any(
                not isinstance(value, str) or len(value) != 40
                or any(character not in "0123456789abcdef" for character in value)
                for value in values):
            raise ValueError(f"retention policy {environment} contains invalid commit SHAs")
    return policy


def created_before(image, cutoff):
    created = image.get("Created")
    if not isinstance(created, str):
        return False
    try:
        stamp = datetime.fromisoformat(created.replace("Z", "+00:00"))
        return stamp.tzinfo is not None and stamp < cutoff
    except (ValueError, OverflowError):
        return False


def target_digests(image, repo):
    # containerd can repeat a digest reference in both Docker fields.
    refs = set(image.get("RepoTags") or []) | set(image.get("RepoDigests") or [])
    return sorted(ref for ref in refs if ref.startswith(repo + "@")
                  and re.fullmatch(r"sha256:[a-f0-9]{64}", ref[len(repo) + 1:]))


def evidence_complete(evidence, policy, repo):
    expected = {f"{env}:{sha}" for env, shas in policy.items() for sha in shas[:LOCAL_RELEASE_FLOOR]}
    return bool(evidence and evidence.get("repository") == repo and evidence.get("gaps") == []
                and set(evidence.get("digests", {})) == expected
                and all(re.fullmatch(r"sha256:[a-f0-9]{64}", d)
                        for d in evidence["digests"].values()))


def plan_with_policy(images, referenced, repo, policy, *, now=None, evidence=None):
    cutoff = (now if now is not None else datetime.now(timezone.utc)) - timedelta(
        days=LOCAL_RETENTION_DAYS)
    backend = [i for i in images if target_tags(i, repo) or target_digests(i, repo)]
    verified = evidence_complete(evidence, policy, repo)
    rollback_refs = {f"{repo}@{d}" for d in evidence["digests"].values()} if verified else set()

    def protected(image):
        tags = target_tags(image, repo)
        digests = target_digests(image, repo)
        refs = set(image.get("RepoTags") or []) | set(image.get("RepoDigests") or [])
        # Unknown namespaces, multiple digests and operator aliases stay local.
        if refs != set(tags + digests) or len(digests) > 1:
            return True
        if not verified and (digests or evidence is not None):
            return True
        return (bool(rollback_refs.intersection(digests)) or bool(rollback_tags.intersection(tags))
                or any(not FULL_SHA.fullmatch(tag[len(repo) + 1:]) for tag in tags)
                or not created_before(image, cutoff))

    backend.sort(key=lambda i: (str(i.get("Created") or ""), i["Id"]), reverse=True)
    pinned = [i for i in backend if i["Id"] in referenced]
    rollback_tags = {f"{repo}:{sha}" for values in policy.values()
                     for sha in values[:LOCAL_RELEASE_FLOOR]}
    retained = [i for i in backend if i["Id"] not in referenced and protected(i)]
    protected_ids = {i["Id"] for i in pinned + retained}
    candidates = [i for i in backend if i["Id"] not in protected_ids]
    return backend, pinned, retained, candidates


def plan_digest(repo, policy, pinned, retained, candidates, evidence=None):
    def image_state(images):
        return sorted(
            ({"id": image["Id"], "tags": sorted(image.get("RepoTags") or []),
              "digests": sorted(image.get("RepoDigests") or []), "created": image.get("Created")} for image in images),
            key=lambda image: (image["id"], image["tags"]),
        )

    payload = {"repository": repo, "policy": policy, "evidence": evidence,
               "pinned": image_state(pinned),
               "retained": image_state(retained),
               "candidates": image_state(candidates)}
    if policy is not None:
        payload["local_policy"] = {
            "retention_days": LOCAL_RETENTION_DAYS,
            "release_floor": LOCAL_RELEASE_FLOOR,
            "protect_non_sha_tags": True,
        }
    return hashlib.sha256(json.dumps(payload, sort_keys=True).encode()).hexdigest()


def target_tags(image, repo):
    return sorted(t for t in (image.get("RepoTags") or []) if t.startswith(repo + ":"))


def remove_candidates(candidates, repo):
    """Remove each candidate by its exact backend tags and digest references.

    References are rechecked immediately before each removal. An image whose
    tags, digests or container use changed since planning is skipped.
    """
    removed_refs = []
    skipped = []
    failures = []
    for image in candidates:
        image_id = image["Id"]
        if image_id in referenced_images():
            skipped.append({"image": image_id, "reason": "newly_referenced"})
            continue
        try:
            current = json.loads(docker("image", "inspect", image_id))[0]
        except subprocess.CalledProcessError:
            skipped.append({"image": image_id, "reason": "missing"})
            continue
        if (set(current.get("RepoTags") or []) != set(image.get("RepoTags") or [])
                or set(current.get("RepoDigests") or []) != set(image.get("RepoDigests") or [])):
            skipped.append({"image": image_id, "reason": "references_changed"})
            continue
        for ref in target_tags(current, repo) + target_digests(current, repo):
            if image_id in referenced_images():
                skipped.append({"image": image_id, "reason": "newly_referenced"})
                break
            result = subprocess.run(["docker", "image", "rm", ref], text=True, capture_output=True)
            if result.returncode:
                failures.append({"image": image_id, "ref": ref, "error": result.stderr.strip()})
                break
            removed_refs.append(ref)
    return removed_refs, skipped, failures


def acquire(lock, wait_seconds):
    deadline = time.monotonic() + wait_seconds
    while True:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return True
        except BlockingIOError:
            if time.monotonic() >= deadline:
                return False
            time.sleep(5)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=DEFAULT_REPO)
    parser.add_argument("--keep", type=int, default=10)
    parser.add_argument("--policy-file")
    parser.add_argument("--preview-evidence-b64")
    parser.add_argument("--expected-plan-digest")
    parser.add_argument("--apply", action="store_true")
    parser.add_argument("--lock-wait", type=int, default=0,
                        help="seconds to wait for the shared deployment lock")
    args = parser.parse_args()
    if args.keep < 1 or not args.repo or ":" in args.repo:
        parser.error("--keep must be >= 1 and --repo must be an untagged repository")
    if not 0 <= args.lock_wait <= 900:
        parser.error("--lock-wait must be between 0 and 900 seconds")
    evidence = None
    if args.preview_evidence_b64 is not None:
        if not args.policy_file:
            parser.error("digest evidence requires a policy")
        evidence = json.loads(base64.b64decode(args.preview_evidence_b64, validate=True))
        if not isinstance(evidence, dict):
            parser.error("invalid evidence")
    if args.apply and args.policy_file and evidence is None:
        parser.error("policy apply requires rollback evidence")
    # Every Docker Compose mutation and every cleanup holds this host-level lock.
    with open(LOCK, "a+") as lock:
        if not acquire(lock, args.lock_wait):
            print("ERROR: deployment/cleanup lock busy; aborting", file=sys.stderr)
            return 2
        before = disk_metrics()
        images = inspect_images()
        policy = None
        if args.policy_file:
            try:
                policy = load_policy(args.policy_file)
            except ValueError as error:
                print(f"ERROR: {error}", file=sys.stderr)
                return 2
            backend, pinned, retained, candidates = plan_with_policy(
                images, referenced_images(), args.repo, policy, evidence=evidence)
        else:
            backend, pinned, retained, candidates = plan(
                images, referenced_images(), args.repo, args.keep)
        digest = plan_digest(args.repo, policy, pinned, retained, candidates, evidence)
        # The legacy count-based plan only understands tags.
        if args.apply and policy is None and any(target_digests(i, args.repo) for i in images):
            print("ERROR: digest inventory requires the policy-based plan", file=sys.stderr)
            return 2
        if args.expected_plan_digest and args.expected_plan_digest != digest:
            print("ERROR: current cleanup plan does not match the approved preview digest",
                  file=sys.stderr)
            return 2
        verified = evidence_complete(evidence, policy, args.repo) if policy else False
        apply_refused = None
        if args.apply and policy is not None and not verified:
            # Never delete on partial evidence. Report a preview so the caller
            # can tell the run removed nothing and why.
            apply_refused = "rollback evidence incomplete"
            args.apply = False
        print(f"Backend images: {len(backend)}")
        print(f"Protected container images: {len(pinned)}")
        print(f"Retained policy images: {len(retained)}")
        print(f"Cleanup candidates: {len(candidates)}")
        print("PLAN", json.dumps({"repository": args.repo, "policy": policy,
            "plan_digest": digest, "protected_images": len(pinned),
            "retained_images": len(pinned) + len(retained),
            "candidate_images": len(candidates)}, sort_keys=True))
        if not args.apply:
            print("PREVIEW ONLY — nothing deleted.")
            after = disk_metrics()
            # Print the structured summary before optional detail so SSM output
            # limits cannot hide the safety result on a host with many images.
            print("SUMMARY", json.dumps({"mode": "preview", "repository": args.repo,
                "apply_refused": apply_refused,
                "rollback_verified": verified,
                "rollback_evidence": evidence,
                "digest_only": sum(not target_tags(i, args.repo) for i in backend),
                "backend_images": len(backend), "protected_images": len(pinned),
                "retained_images": len(pinned) + len(retained), "candidate_images": len(candidates),
                "policy": policy, "plan_digest": digest,
                "before": before, "after": after}, sort_keys=True))
            for image in candidates:
                print("CANDIDATE", image["Id"], *target_tags(image, args.repo),
                      *target_digests(image, args.repo))
            return 0
        # Apply re-checks references immediately before each removal.
        removed, skipped, failures = remove_candidates(candidates, args.repo)
        after = disk_metrics()
        # Keep the summary compact and first: SSM truncates long output.
        summary = {"mode": "apply", "repository": args.repo, "policy": policy,
            "plan_digest": digest, "rollback_verified": verified,
            "candidate_images": len(candidates), "removed_refs": len(removed),
            "skipped": skipped, "failures": failures,
            "before": {k: v for k, v in before.items() if k != "docker_system_df"},
            "after": {k: v for k, v in after.items() if k != "docker_system_df"}}
        print("SUMMARY", json.dumps(summary, sort_keys=True))
        for ref in removed:
            print("REMOVED", ref)
        if failures:
            print(f"ERROR: {len(failures)} image removal(s) failed", file=sys.stderr)
            return 1
        print("Cleanup finished.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
