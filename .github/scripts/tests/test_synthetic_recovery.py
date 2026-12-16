"""Offline rehearsal contracts. No cloud credentials, live API calls or real state."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import synthetic_recovery as recovery

SHA = "b" * 40
RUN = "1234"
CTX = recovery.context(SHA, RUN)
PUBLIC = "age1" + "x" * 58
CIPHER = b"age-encryption.org/v1\nsynthetic-only"
WRITER = f"arn:aws:sts::{recovery.ACCOUNT}:assumed-role/{recovery.ROLE}/rr831-synthetic-{RUN}"
READER = f"arn:aws:sts::{recovery.ACCOUNT}:assumed-role/recruiterreply-dev-synthetic-reader/test"


class Rehearsal(unittest.TestCase):
    def setUp(self):
        folder = self.enterContext(tempfile.TemporaryDirectory(dir="/dev/shm"))
        self.summary = Path(folder, "summary")
        env = {
            "GITHUB_SHA": SHA, "GITHUB_RUN_ID": RUN, "GITHUB_REPOSITORY": recovery.REPO,
            "GITHUB_ACTOR_ID": "6118065", "GITHUB_EVENT_NAME": "workflow_dispatch",
            "GITHUB_RUN_ATTEMPT": "1", "GITHUB_REF": "refs/heads/main",
            "GITHUB_WORKFLOW_REF": f"{recovery.REPO}/{recovery.WORKFLOW}@refs/heads/main",
            "GITHUB_STEP_SUMMARY": str(self.summary), "EXPECTED_SHA": SHA, "ENABLED_SHA": SHA,
            "APPROVED_RUN": RUN, "RECIPIENT": PUBLIC, "RECIPIENT_SHA256": recovery.digest(PUBLIC.encode()),
            "AWS_MAX_ATTEMPTS": "1",
        }
        self.enterContext(patch.dict(os.environ, env))
        self.cli = self.enterContext(patch.object(recovery, "command", side_effect=self.command))
        self.identity = WRITER
        self.run_info = dict(path=recovery.WORKFLOW, head_sha=SHA, head_branch="main",
                             event="workflow_dispatch", run_attempt=1, conclusion="success", actor={"id": 6118065})
        self.result = dict(VersionId="opaque-version", ServerSideEncryption="AES256",
                           ChecksumSHA256=recovery.checksum(CIPHER))
        self.puts = 0
        self.stored = None

    def command(self, *args, data=None):
        if args == ("git", "rev-parse", "HEAD"):
            return SHA.encode()
        if args[0] == "gh":
            self.assertEqual(args[1:4], ("api", "--method", "GET"))
            if args[-1] == f"repos/{recovery.REPO}/commits/main":
                return recovery.encode({"sha": SHA})
            self.assertEqual(args[-1], f"repos/{recovery.REPO}/actions/runs/{RUN}")
            return recovery.encode(self.run_info)
        if args[0] == "age":
            self.assertEqual(args, ("age", "-r", PUBLIC))
            self.plaintext = data
            return CIPHER
        self.assertEqual(args[:6], ("aws", "--region", "us-east-1", "--output", "json", "--no-cli-pager"))
        if args[6:] == ("sts", "get-caller-identity"):
            return recovery.encode(dict(Account=recovery.ACCOUNT, Arn=self.identity))
        self.assertEqual(args[6], "s3api")
        self.assertEqual(args[8:14], (*recovery.COMMON, "--key", recovery.PREFIX + RUN + ".age"))
        if args[7] == "put-object":
            self.puts += 1
            self.assertEqual(args[14], "--body")
            self.assertEqual(args[16:], ("--if-none-match", "*", "--server-side-encryption", "AES256",
                                         "--checksum-sha256", recovery.checksum(CIPHER)))
            self.assertIsNone(self.stored)
            self.stored = Path(args[15]).read_bytes()
            self.assertEqual(self.stored, CIPHER)
        else:
            self.assertEqual(args[7], "get-object")
            self.assertEqual(args[14:-1], ("--version-id=opaque-version", "--checksum-mode", "ENABLED"))
            Path(args[-1]).write_bytes(self.stored)
        return recovery.encode(self.result)

    def publish(self):
        recovery.write()
        self.identity = READER
        return json.loads(self.summary.read_text().splitlines()[2])

    def test_independent_reader_and_receipt(self):
        receipt = self.publish()
        self.assertEqual(self.puts, 1)
        self.assertEqual(recovery.fetch(CTX, receipt), CIPHER)
        proof = recovery.verify(CTX, receipt, self.plaintext)
        self.assertEqual(recovery.digest(proof.encode()), receipt["proof_sha256"])
        for hidden in (proof, PUBLIC, json.loads(self.plaintext)["payload"]["challenge"], "age-encryption.org"):
            self.assertNotIn(hidden, self.summary.read_text())

    def test_activation_rejected_before_credentials(self):
        for key, value in (("APPROVED_RUN", ""), ("ENABLED_SHA", ""), ("EXPECTED_SHA", "a"*40),
                           ("GITHUB_ACTOR_ID", "1"), ("GITHUB_EVENT_NAME", "push"), ("GITHUB_RUN_ATTEMPT", "2"),
                           ("GITHUB_REF", "refs/heads/other"), ("GITHUB_WORKFLOW_REF", "other"),
                           ("RECIPIENT", "age-plugin-anything"), ("RECIPIENT_SHA256", "wrong"),
                           ("AWS_MAX_ATTEMPTS", "2"), ("AWS_ENDPOINT_URL_S3", "override")):
            with self.subTest(key=key), patch.dict(os.environ, {key: value}), self.assertRaises(ValueError):
                recovery.write()
        self.cli.assert_not_called()
        with patch.object(recovery, "github", return_value={"sha": "a"*40}), self.assertRaises(ValueError):
            recovery.write()
        self.assertEqual(self.puts, 0)

    def test_wrong_writer_and_failed_seal_cannot_publish(self):
        self.identity = READER
        with self.assertRaises(ValueError):
            recovery.write()
        self.identity = WRITER
        with patch.object(recovery, "seal", side_effect=OSError), self.assertRaises(OSError):
            recovery.write()
        self.assertEqual(self.puts, 0)
        self.assertFalse(self.summary.exists())

    def test_only_expected_first_write_failure_can_publish(self):
        with patch("builtins.open") as backend:
            write = backend.return_value.__enter__.return_value.write
            with self.assertRaises(ValueError):
                recovery.write()
            backend.assert_called_once_with("/dev/full", "wb", buffering=0)
            write.side_effect = PermissionError()
            with self.assertRaises(PermissionError):
                recovery.write()
        self.assertEqual(self.puts, 0)
        self.assertFalse(self.summary.exists())

    def test_ambiguous_write_no_retry_or_receipt(self):
        for bad in ({"VersionId": "null"}, {"ChecksumSHA256": "bad"}, {"ServerSideEncryption": "wrong"}):
            self.puts, self.stored = 0, None
            with patch.dict(self.result, bad), self.assertRaises(ValueError):
                recovery.write()
            self.assertEqual(self.puts, 1)
            self.assertFalse(self.summary.exists())

    def test_reject_replay_or_unfinished_writer(self):
        receipt = self.publish()
        for bad in ({"conclusion": None}, {"conclusion": "failure"}, {"run_attempt": 2},
                    {"head_sha": "a"*40}, {"path": "another"}, {"actor": {"id": 2}}):
            with patch.dict(self.run_info, bad), self.assertRaises(ValueError):
                recovery.fetch(CTX, receipt)
        for bad in ({"run": "1"}, {"sha": "a"*40}, {"version": "null"}, {"key": "another"}):
            with self.assertRaises(ValueError):
                recovery.fetch(CTX, receipt | bad)
        self.identity = WRITER
        with self.assertRaises(ValueError):
            recovery.fetch(CTX, receipt)

    def test_version_and_payload_tampering(self):
        receipt = self.publish()
        for bad in ({"VersionId": "another"}, {"ChecksumSHA256": "wrong"}, {"ServerSideEncryption": ""}):
            with patch.dict(self.result, bad), self.assertRaises(ValueError):
                recovery.fetch(CTX, receipt)
        self.stored += b"modified"
        with self.assertRaises(ValueError):
            recovery.fetch(CTX, receipt)
        for field, value in (("context", CTX | {"run": "1"}), ("payload_sha256", "0"*64)):
            changed = json.loads(self.plaintext) | {field: value}
            with self.assertRaises(ValueError):
                recovery.verify(CTX, receipt, recovery.encode(changed))
        with self.assertRaises(ValueError):
            recovery.verify(CTX, receipt | {"proof_sha256": "0"*64}, self.plaintext)


@unittest.skipUnless(shutil.which("age-keygen") and shutil.which("age"), "requires age for local round trip")
class AgeRoundTrip(unittest.TestCase):
    def test_ephemeral_recipient(self):
        with tempfile.TemporaryDirectory(dir="/dev/shm") as folder:
            identity = str(Path(folder, "temporary-test-identity"))
            subprocess.run(["age-keygen", "-o", identity], capture_output=True, check=True)
            recipient = subprocess.check_output(["age-keygen", "-y", identity]).decode().strip()
            ciphertext, expected = recovery.seal(CTX, recipient)
            plaintext = subprocess.run(["age", "-d", "-i", identity], input=ciphertext,
                                       capture_output=True, check=True).stdout
            receipt = dict(run=RUN, sha=SHA, version="test", cipher_sha256=recovery.digest(ciphertext),
                           proof_sha256=expected)
            proof = recovery.verify(CTX, receipt, plaintext)
            self.assertEqual(recovery.digest(proof.encode()), expected)


if __name__ == "__main__":
    unittest.main()
