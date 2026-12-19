"""Resolve EC2 rollback evidence on the Actions runner. Only read APIs are used."""
import base64
import gzip
import hashlib
from pathlib import Path
import io
import json
import os
import re
import subprocess
import sys
import zipfile

REPOSITORY = "moojjoo/recruiterreply"
WORKFLOWS = {
    "dev": {"build.yml"},
    "test": {"promote-test.yml", "rollback-test.yml"},
    "prod": {"promote-prod.yml", "rollback-prod.yml"},
}
DIGEST = re.compile(r"sha256:[0-9a-f]{64}")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def github(path):
    return subprocess.check_output(["gh", "api", f"repos/{REPOSITORY}/{path}"], timeout=30)


def manifest_digest(env, sha, artifact):
    origin = artifact["workflow_run"]
    run_id = int(origin["id"])
    run = json.loads(github(f"actions/runs/{run_id}"))
    require(run["id"] == run_id and run["repository"]["full_name"] == REPOSITORY
            and run["head_repository"]["id"] == run["repository"]["id"]
            and run["head_branch"] == "main" and run["conclusion"] == "success"
            and run["event"] in ("push", "workflow_dispatch")
            and run["path"] in {f".github/workflows/{name}" for name in WORKFLOWS[env]}
            and (env != "dev" or run["head_sha"] == sha), "untrusted promotion run")
    require(not artifact["expired"] and artifact["size_in_bytes"] <= 65536, "artifact unavailable")
    data = github(f"actions/artifacts/{int(artifact['id'])}/zip")
    require("sha256:" + hashlib.sha256(data).hexdigest() == artifact["digest"], "archive digest mismatch")
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        require(archive.namelist() == ["release-manifest.json"]
                and archive.infolist()[0].file_size <= 16384, "unexpected archive contents")
        record = json.loads(archive.read("release-manifest.json"))
    # Older Test and Production manifests identify the run by URL only.
    require(record["schema_version"] == 1 and record["status"] == "success"
            and record["environment"] == env and record["sha"] == sha
            and record["run_url"] == f"https://github.com/{REPOSITORY}/actions/runs/{run_id}"
            and record.get("run_id", run_id) == run_id
            and record.get("run_attempt", 1) == run["run_attempt"]
            and DIGEST.fullmatch(record["backend_digest"]), "manifest identity mismatch")
    return record["backend_digest"]


def release_digest(env, sha, in_flight=None):
    name = f"release-manifest-{env}-{sha}"
    listing = json.loads(github(f"actions/artifacts?name={name}&per_page=100"))
    items = listing["artifacts"]
    require(len(items) == listing["total_count"] and all(a["name"] == name for a in items),
            "missing or incomplete release history")
    digests = {manifest_digest(env, sha, artifact) for artifact in items}
    if in_flight:
        digests.add(in_flight)
    require(digests, "no verified release manifest")
    require(len(digests) == 1, "conflicting release manifests")
    return digests.pop()


def resolve(policy, repo, current=None):
    require(re.fullmatch(r"[0-9]{12}\.dkr\.ecr\.[a-z0-9-]+\.amazonaws\.com/recruiterreply-backend", repo),
            "invalid backend repository")
    releases = [(env, sha) for env in WORKFLOWS for sha in policy[env][:3]]
    require(all(re.fullmatch("[0-9a-f]{40}", sha) for _, sha in releases), "invalid release SHA")
    if current:
        env, sha, digest = current
        require(policy[env][0] == sha and DIGEST.fullmatch(digest), "invalid in-flight release")
    tags = sorted({sha for _, sha in releases})
    evidence = {"repository": repo, "digests": {}, "gaps": []}
    try:
        details = json.loads(subprocess.check_output([
            "aws", "ecr", "describe-images", "--registry-id", repo.split(".")[0],
            "--region", repo.split(".")[3], "--repository-name", "recruiterreply-backend",
            "--image-ids", *[f"imageTag={sha}" for sha in tags], "--output", "json"
        ], timeout=30))["imageDetails"]
        for env, sha in releases:
            # The current release has passed digest verification but its manifest
            # is uploaded only after this preview. Never infer a digest from a tag.
            in_flight = current[2] if current and (env, sha) == current[:2] else None
            digest = release_digest(env, sha, in_flight)
            matches = {row["imageDigest"] for row in details if sha in row.get("imageTags", [])}
            require(matches == {digest}, f"{env} {sha}: ECR disagrees with release evidence")
            evidence["digests"][f"{env}:{sha}"] = digest
    except (KeyError, TypeError, ValueError, OSError, subprocess.SubprocessError, zipfile.BadZipFile) as error:
        # Missing evidence must not break an otherwise healthy deployment or
        # produce a partial list of candidates. Never echo API bodies or tokens.
        reason = str(error) if type(error) is ValueError else type(error).__name__
        evidence["gaps"].append(f"rollback evidence incomplete: {reason}")
        print("::warning::" + evidence["gaps"][0], file=sys.stderr)
    return evidence


APPLY_LOCK_WAIT_SECONDS = 600


def preview_commands(policy, repo, current=None, apply=False):
    """Build the SSM commands. apply=True removes only with complete evidence."""
    evidence = resolve(policy, repo, current)
    mode = f"--apply --lock-wait {APPLY_LOCK_WAIT_SECONDS} " if apply else ""

    def encode(data):
        return base64.b64encode(data).decode("ascii")

    # Stream the reviewed helper over stdin. No host installation or deployment
    # is needed, even when the disk preflight blocks a new backend release.
    helper = Path(__file__).with_name("recruiterreply-image-prune.py").read_bytes()
    return {"commands": [
        "set -eu",
        'POLICY=$(mktemp /tmp/recruiterreply-image-retention.XXXXXX)',
        """trap 'rm -f -- "$POLICY"' EXIT""",
        f'printf %s {encode(json.dumps(policy).encode())} | base64 -d > "$POLICY"',
        f'printf %s {encode(gzip.compress(helper))} | base64 -d | gzip -d | '
        f'python3 - --repo {repo} --policy-file "$POLICY" {mode}'
        f'--preview-evidence-b64 {encode(json.dumps(evidence).encode())}',
    ]}


if __name__ == "__main__":
    policy = json.loads(base64.b64decode(os.environ["RETENTION_POLICY_B64"], validate=True))
    arguments = sys.argv[1:]
    apply = arguments[:1] == ["--apply"]
    arguments = arguments[1:] if apply else arguments
    print(json.dumps(preview_commands(policy, arguments[0], tuple(arguments[1:]) or None, apply)))
