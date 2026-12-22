import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import preserve_test_backups as tool


class TestArchive(unittest.TestCase):
    def setUp(self):
        self.account = "123456789012"
        self.keys = {"daily": "test/db/daily.dump", "final": "test/archive/final.dump"}
        self.pins = {
            day: dict(day=day, keySha256=tool.digest(self.keys[name]),
                      LastModified=f"2026-12-{day}T02:00:00+00:00", ContentLength=50533,
                      ETag=f'"example{day}"', ChecksumCRC64NVME=f"example{day}",
                      ServerSideEncryption="AES256", expiration="Thu, 14 Jan 2099 00:00:00 GMT")
            for name, day in tool.DATES.items()
        }
        self.policy = {"Statement": [{"Effect": "Deny"}]}
        self.config = dict(account_id=self.account, archive_policy=self.policy, source_keys=self.keys,
                           source_identity_sha256=tool.digest(
                               self.account + "\nrecruiterreply-postgres-backups-" + self.account))
        self.versions = {}
        self.copies = []
        self.overrides = {}
        self.archive = tool.Archive(self.config, self.pins, self.call)

    def call(self, operation, **args):
        source = args.get("Bucket") == self.archive.source
        if operation != "get-caller-identity":
            self.assertEqual(args["ExpectedBucketOwner"], self.account)
        if (operation, source) in self.overrides:
            return self.overrides[operation, source]
        if operation == "head-object":
            if source:
                name = next(n for n, k in self.keys.items() if k == args["Key"])
                pin = self.pins[tool.DATES[name]]
                return dict(pin, Expiration=f'expiry-date="{pin["expiration"]}"',
                            ChecksumType="FULL_OBJECT")
            name = next(n for n, k in tool.TARGETS.items() if k == args["Key"])
            self.assertEqual(args["VersionId"], self.versions[name])
            return dict(self.pins[tool.DATES[name]], VersionId=self.versions[name],
                        ChecksumType="FULL_OBJECT")
        if operation == "copy-object":
            name = next(n for n, k in tool.TARGETS.items() if k == args["Key"])
            self.assertNotIn(name, self.versions)
            self.assertEqual(args["Bucket"], self.archive.bucket)
            pin = self.pins[tool.DATES[name]]
            self.assertEqual(args["CopySource"], self.archive.source + "/" + self.keys[name])
            self.assertEqual(args["ExpectedSourceBucketOwner"], self.account)
            self.assertEqual(args["CopySourceIfMatch"], pin["ETag"])
            self.assertEqual(args["IfNoneMatch"], "*")
            self.assertEqual(args["MetadataDirective"], "REPLACE")
            self.assertEqual(args["TaggingDirective"], "REPLACE")
            self.assertEqual(args["ServerSideEncryption"], "AES256")
            self.assertEqual(args["ChecksumAlgorithm"], "CRC64NVME")
            self.copies.append(name)
            self.versions[name] = name + "-v1"
            return dict(CopyObjectResult=pin, VersionId=self.versions[name],
                        ServerSideEncryption="AES256")
        return {
            "get-caller-identity": dict(Account=self.account,
                Arn=f"arn:aws:sts::{self.account}:assumed-role/{tool.ROLE}/test"),
            "get-bucket-location": dict(LocationConstraint=None),
            "get-bucket-versioning": {} if source else dict(Status="Enabled"),
            "get-bucket-lifecycle-configuration": dict(Rules=[
                dict(ID="test", Expiration=dict(Days=30), Filter=dict(Prefix=""), Status="Enabled")
            ]) if source else None,
            "get-public-access-block": dict(PublicAccessBlockConfiguration=dict.fromkeys(tool.BLOCKS, True)),
            "get-bucket-ownership-controls": dict(OwnershipControls=dict(Rules=[
                dict(ObjectOwnership="BucketOwnerEnforced")])),
            "get-bucket-encryption": dict(ServerSideEncryptionConfiguration=dict(Rules=[
                dict(ApplyServerSideEncryptionByDefault=dict(SSEAlgorithm="AES256"))])),
            "get-bucket-policy": dict(Policy=json.dumps(self.policy)),
            "list-object-versions": dict(IsTruncated=False, Versions=[
                dict(Key=tool.TARGETS[n], VersionId=v, IsLatest=True) for n, v in self.versions.items()]),
        }[operation]

    def test_read_only_then_exact_two(self):
        self.archive.run({})
        self.assertFalse(self.copies)
        self.archive.run({}, apply=True)
        self.assertEqual(self.copies, ["daily", "final"])

    def test_partial_resume_requires_explicit_version(self):
        self.versions["daily"] = "daily-v1"
        for expected in ({}, {"daily": "wrong"}):
            with self.assertRaises(tool.Stop):
                self.archive.run(expected, apply=True)
        self.archive.run(dict(self.versions), apply=True)
        self.assertEqual(self.copies, ["final"])

    def test_reject_drift_before_writing(self):
        for operation, source, value in [
            ("get-caller-identity", False, dict(Account=self.account, Arn="other")),
            ("get-bucket-location", True, dict(LocationConstraint="us-west-2")),
            ("get-bucket-versioning", True, dict(Status="Enabled")),
            ("get-bucket-versioning", False, {}),
            ("get-bucket-lifecycle-configuration", False, dict(Rules=[])),
            ("get-bucket-lifecycle-configuration", True, None),
            ("get-bucket-policy", False, dict(Policy="{}")),
            ("get-public-access-block", False, dict(PublicAccessBlockConfiguration={})),
            ("list-object-versions", False, dict(IsTruncated=True)),
            ("list-object-versions", False, dict(IsTruncated=False, DeleteMarkers=[{}])),
            ("head-object", True, dict(ContentLength=0)),
            ("head-object", True, dict(self.pins["14"], ChecksumType="FULL_OBJECT", ETag="drift")),
        ]:
            with self.subTest(operation=operation, source=source), self.assertRaises(tool.Stop):
                self.overrides = {(operation, source): value}
                self.archive.run({}, apply=True)
        self.assertFalse(self.copies)

    def test_bad_first_readback_halts_second_write(self):
        self.overrides["head-object", False] = dict(self.pins["14"], ChecksumCRC64NVME="corrupt")
        with self.assertRaises(tool.Stop):
            self.archive.run({}, apply=True)
        self.assertEqual(self.copies, ["daily"])

    def test_wrong_scope_or_swapped_sources(self):
        for key in ["prod/db.dump", "test/../prod/db.dump", self.keys["final"]]:
            config = dict(self.config, source_keys=dict(self.keys, daily=key))
            with self.assertRaises(tool.Stop):
                tool.Archive(config, self.pins, self.call)

    def test_manifest_and_config_bound(self):
        with TemporaryDirectory() as d:
            path = Path(d) / "bundle.json"
            manifest = path.with_name("test-retention-metadata.json")
            manifest.write_text(json.dumps(list(self.pins.values())))
            path.write_text(json.dumps(dict(self.config, manifest_sha256=tool.digest(manifest.read_text()))))
            expected = tool.digest(path.read_text())
            self.assertEqual(tool.configuration(path, expected)[1], self.pins)
            with self.assertRaises(tool.Stop):
                tool.configuration(path, "other")
            manifest.write_text("[]")
            with self.assertRaises(tool.Stop):
                tool.configuration(path, expected)

    def test_network_failure_never_treated_as_missing_lifecycle(self):
        with patch("subprocess.run") as run:
            run.return_value.returncode = 1
            run.return_value.stderr = "AccessDenied"
            with self.assertRaises(tool.Stop):
                tool.aws("get-bucket-lifecycle-configuration")
            run.return_value.stderr = "An error occurred (NoSuchLifecycleConfiguration)"
            self.assertIsNone(tool.aws("get-bucket-lifecycle-configuration"))
