"""RR-954. Verify two pinned Test objects and optionally copy to the isolated archive."""

import argparse
from datetime import datetime, timezone
from email.utils import parsedate_to_datetime
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from tempfile import NamedTemporaryFile

REGION = "us-east-1"
ROLE = "RecruiterReplyTestArchiveCopy"
TARGETS = {"daily": "test/2026-12-14/daily.dump", "final": "test/2026-12-15/final.dump"}
DATES = {"daily": "14", "final": "15"}
BLOCKS = {"BlockPublicAcls", "BlockPublicPolicy", "IgnorePublicAcls", "RestrictPublicBuckets"}


class Stop(Exception):
    """Messages must never contain AWS output or private inputs."""


def require(ok, message):
    if not ok:
        raise Stop(message)


def digest(value):
    return sha256(value.encode("utf-8")).hexdigest()


def aws(operation, **params):
    # No user-supplied endpoint, shell interpolation, automatic retries or raw logs.
    service = "sts" if operation == "get-caller-identity" else "s3api"
    # Keep private keys out of process arguments and disk-backed temp files.
    with NamedTemporaryFile(mode="w", dir="/dev/shm") as request:
        json.dump(params, request)
        request.flush()
        result = subprocess.run(
            ["aws", service, operation, "--region", REGION, "--no-paginate", "--output", "json",
             "--cli-input-json", "file://" + request.name],
            text=True, capture_output=True, timeout=90, check=False,
            env={**os.environ, "AWS_MAX_ATTEMPTS": "1", "AWS_PAGER": "",
                 "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS": "true", "AWS_CLI_AUTO_PROMPT": "off"},
        )
    if result.returncode:
        if (operation == "get-bucket-lifecycle-configuration"
                and "(NoSuchLifecycleConfiguration)" in result.stderr):
            return None
        raise Stop(f"{operation} failed. Inspect versions before any retry.")
    return json.loads(result.stdout or "{}")


def configuration(path, expected):
    data = path.read_bytes()
    require(sha256(data).hexdigest() == expected, "Review bundle digest changed")
    config = json.loads(data)
    manifest = path.with_name("test-retention-metadata.json").read_bytes()
    require(sha256(manifest).hexdigest() == config["manifest_sha256"], "Metadata changed")
    pins = json.loads(manifest)
    require(len(pins) == 2 and len({p["ChecksumCRC64NVME"] for p in pins}) == 2,
            "Need two distinct backups")
    return config, {p["day"]: p for p in pins}


class Archive:
    def __init__(self, config, pins, call=aws):
        self.call = call
        self.account = config["account_id"]
        require(re.fullmatch("[0-9]{12}", self.account), "Invalid account")
        self.source = f"recruiterreply-postgres-backups-{self.account}"
        self.bucket = f"recruiterreply-test-archive-{self.account}"
        require(digest(self.account + "\n" + self.source) == config["source_identity_sha256"],
                "Wrong source identity")
        self.policy = config["archive_policy"]
        require(self.policy.get("Statement"), "Missing reviewed policy")
        self.keys = config["source_keys"]
        self.pins = pins
        require(set(self.keys) == set(TARGETS) and set(pins) == set(DATES.values()), "Wrong scope")
        for name, key in self.keys.items():
            pin = pins[DATES[name]]
            require(re.fullmatch(r"test/[A-Za-z0-9_./-]+\.dump", key)
                    and not set(key.split("/")) & {"", ".", ".."}
                    and digest(key) == pin["keySha256"]
                    and pin["LastModified"].startswith("2026-12-" + DATES[name] + "T")
                    and pin["ContentLength"] == 50533 and pin["ServerSideEncryption"] == "AES256",
                    "Invalid source binding")

    def s3(self, operation, source=False, **params):
        return self.call(operation, Bucket=self.source if source else self.bucket,
                         ExpectedBucketOwner=self.account, **params)

    def guards(self):
        caller = self.call("get-caller-identity")
        require(caller["Account"] == self.account and caller["Arn"].startswith(
            f"arn:aws:sts::{self.account}:assumed-role/{ROLE}/"), "Wrong archive operator")
        for source in (True, False):
            location = self.s3("get-bucket-location", source)["LocationConstraint"]
            require(location in (None, REGION), "Wrong bucket region")
        require(not self.s3("get-bucket-versioning", True).get("Status"), "Source versioning changed")
        lifecycle = self.s3("get-bucket-lifecycle-configuration", True)
        require(lifecycle and len(lifecycle["Rules"]) == 1, "Unexpected source lifecycle")
        rule = lifecycle["Rules"][0]
        require({k: v for k, v in rule.items() if k != "ID"} == {
            "Expiration": {"Days": 30}, "Filter": {"Prefix": ""}, "Status": "Enabled"},
            "Source lifecycle changed")
        require(self.s3("get-bucket-lifecycle-configuration") is None, "Archive lifecycle present")
        require(self.s3("get-bucket-versioning").get("Status") == "Enabled", "Versioning required")
        public = self.s3("get-public-access-block")["PublicAccessBlockConfiguration"]
        require(all(public.get(k) is True for k in BLOCKS), "Public access controls missing")
        ownership = self.s3("get-bucket-ownership-controls")["OwnershipControls"]["Rules"]
        require(ownership == [{"ObjectOwnership": "BucketOwnerEnforced"}], "ACLs enabled")
        rules = self.s3("get-bucket-encryption")["ServerSideEncryptionConfiguration"]["Rules"]
        require(len(rules) == 1 and rules[0]["ApplyServerSideEncryptionByDefault"]["SSEAlgorithm"]
                == "AES256", "Unexpected encryption")
        require(json.loads(self.s3("get-bucket-policy")["Policy"]) == self.policy, "Policy drift")

    def head(self, name, version=None):
        pin = self.pins[DATES[name]]
        source = version is None
        params = {"Key": self.keys[name]} if source else {"Key": TARGETS[name], "VersionId": version}
        h = self.s3("head-object", source, ChecksumMode="ENABLED", **params)
        require(all(h[k] == pin[k] for k in ("ContentLength", "ChecksumCRC64NVME",
                                             "ServerSideEncryption"))
                and h.get("ChecksumType") == "FULL_OBJECT", "Content or encryption mismatch")
        if source:
            expires = parsedate_to_datetime(pin["expiration"])
            require(not h.get("VersionId") and h["ETag"] == pin["ETag"]
                    and h["LastModified"] == pin["LastModified"]
                    and h["Expiration"].split('"')[1] == pin["expiration"]
                    and datetime.now(timezone.utc) < expires, "Source changed or expired")
        else:
            require(h["VersionId"] == version and "Expiration" not in h, "Version or expiry drift")

    def verify(self, versions):
        self.guards()
        for name in TARGETS:
            self.head(name)
        listing = self.s3("list-object-versions")
        rows = listing.get("Versions", [])
        require(listing["IsTruncated"] is False and not listing.get("DeleteMarkers")
                and len(rows) == len(versions) and all(v["IsLatest"] for v in rows)
                and {v["Key"]: v["VersionId"] for v in rows}
                == {TARGETS[n]: v for n, v in versions.items()}, "Unexpected archive versions")
        for name, version in versions.items():
            require(version and version != "null", "Unversioned object")
            self.head(name, version)

    def run(self, versions, apply=False):
        self.verify(versions)
        if not apply:
            return
        for name, target in TARGETS.items():
            if name in versions:
                continue
            pin = self.pins[DATES[name]]
            response = self.s3(
                "copy-object", Key=target, CopySource=self.source + "/" + self.keys[name],
                ExpectedSourceBucketOwner=self.account, CopySourceIfMatch=pin["ETag"],
                IfNoneMatch="*", ChecksumAlgorithm="CRC64NVME", ServerSideEncryption="AES256",
                MetadataDirective="REPLACE", TaggingDirective="REPLACE",
            )
            require(response["CopyObjectResult"]["ChecksumCRC64NVME"] == pin["ChecksumCRC64NVME"]
                    and response["ServerSideEncryption"] == "AES256", "Copy mismatch")
            versions[name] = response["VersionId"]
            self.verify(versions)
            print(f"{name} verified. Record the version ID privately from S3.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("--reviewed-sha256", required=True)
    parser.add_argument("--copy-approved", action="store_true",
                        help="Requires separate owner authorization for this exact bundle")
    args = parser.parse_args()
    try:
        config, pins = configuration(args.bundle, args.reviewed_sha256)
        Archive(config, pins).run(config["verified_versions"], args.copy_approved)
    except Stop as error:
        sys.exit(str(error))
    except Exception:
        sys.exit("Unverified archive state. Stop and inspect versions privately before any retry.")
    print("Archive checks passed." if args.copy_approved else "Read-only checks passed. No copy requested.")


if __name__ == "__main__":
    main()
