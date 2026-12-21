"""Offline contracts. Every external call in the creation path is replaced."""
import json
import os
import sys
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import isolated_dev as pilot

SHA = "a" * 40
DATE = "2026-01-01T00:00:00Z"
NOW = pilot.timestamp(DATE)
ENV = {
    "RESCUE_RECIPIENT": "age1" + "a" * 58,
    "GITHUB_RUN_ATTEMPT": "1", "GITHUB_REPOSITORY": pilot.REPO, "GITHUB_RUN_ID": "123",
    "GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_ACTOR_ID": str(pilot.OWNER),
    "EXPECTED_SHA": SHA, "GITHUB_SHA": SHA, "ENABLED_SHA": SHA, "GITHUB_REF": "refs/heads/main",
    "REVIEW_RUN_ID": "456", "STATE_VERSION": "abc123",
}


def comment(body):
    return {"user": {"id": pilot.OWNER, "type": "User"}, "body": body,
            "created_at": DATE, "updated_at": DATE}


@unittest.skipUnless(shutil.which("age") and shutil.which("age-keygen"), "requires age tools")
class EncryptionTests(unittest.TestCase):
    def test_round_trip(self):
        with tempfile.TemporaryDirectory(dir="/dev/shm") as folder:
            identity = Path(folder, "key")
            subprocess.run(["age-keygen", "-o", identity], capture_output=True, check=True)
            recipient = subprocess.check_output(["age-keygen", "-y", identity]).decode().strip()
            source = Path(folder, "errored.tfstate")
            source.write_bytes(b"synthetic emergency state")
            captured = Path(folder, "capture")

            def upload(operation, *args):
                self.assertEqual(operation, "put-object")
                captured.write_bytes(Path(args[args.index("--body") + 1]).read_bytes())
                return dict(VersionId="1", ServerSideEncryption="AES256",
                            ChecksumSHA256=args[args.index("--checksum-sha256") + 1])

            with patch.dict(os.environ, ENV | {"RESCUE_RECIPIENT": recipient}), patch.object(
                    pilot, "rescue_api", side_effect=upload):
                pilot.preserve(source, pilot.RESCUE_PREFIX)
            source.unlink()
            record = json.loads(subprocess.check_output(["age", "-d", "-i", identity, captured]))
            self.assertEqual(pilot.base64.b64decode(record["content"]), b"synthetic emergency state")
            self.assertEqual(record["prefix"], pilot.RESCUE_PREFIX)


class ExecutionTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.dict(os.environ, ENV, clear=True))
        self.enterContext(patch.object(pilot.time, "time", return_value=NOW))
        self.external = self.enterContext(patch.object(pilot, "run", side_effect=self.simulate))
        self.api = self.enterContext(patch.object(pilot, "github", side_effect=self.github))
        self.work = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(patch.object(pilot, "ROOT", self.work))
        self.emergency = self.work / "errored.tfstate"
        self.writes = []
        self.receipt = {}
        self.fail_execution = False
        self.review = dict(path=pilot.AUDIT, event="workflow_dispatch", head_branch="main",
                           head_sha=SHA, conclusion="success", run_attempt=1, created_at=DATE)
        self.job = dict(name="isolated-dev-pilot-plan", conclusion="success",
                        steps=[dict(name=pilot.CHECK, conclusion="success")])
        self.addresses = ["aws_iam_role.host[0]"] + [f"fixture{i}" for i in range(20)]
        self.boundary = f"arn:aws:iam::{pilot.ACCOUNT}:policy/recruiterreply-dev-isolated-host-boundary"
        self.current = dict(KeyCount=0, IsTruncated=False)
        self.history = dict(IsTruncated=False)

    def github(self, path):
        return {"commits/main": {"sha": SHA}, "actions/runs/456": self.review,
                "actions/runs/456/jobs": {"jobs": [self.job]}}[path]

    def simulate(self, cmd, action, *args, **options):
        if cmd == "age":
            self.assertEqual((action, *args), ("-r", ENV["RESCUE_RECIPIENT"]))
            record = json.loads(options["stdin"])
            self.assertEqual(record["backend"], f"s3://{pilot.BUCKET}/{pilot.KEY}")
            self.assertEqual((record["run"], record["sha"]), ("123", SHA))
            self.expected_content = pilot.base64.b64decode(record["content"])
            return b"age-encryption.org/v1\nsynthetic"
        if cmd == "git":
            return SHA.encode()
        if cmd == "aws":
            if args[0] == "put-object":
                self.assertEqual(args[args.index("--bucket")+1], pilot.RESCUE_BUCKET)
                self.assertEqual(args[args.index("--region")+1], "us-east-2")
                self.assertEqual(args[args.index("--expected-bucket-owner")+1], pilot.ACCOUNT)
                self.assertEqual(args[args.index("--if-none-match")+1], "*")
                self.assertEqual(args[args.index("--server-side-encryption")+1], "AES256")
                body = Path(args[args.index("--body")+1]).read_bytes()
                checksum = pilot.base64.b64encode(pilot.hashlib.sha256(body).digest()).decode()
                self.assertEqual(args[args.index("--checksum-sha256")+1], checksum)
                self.assertEqual(body, b"age-encryption.org/v1\nsynthetic")
                self.writes.append((args[args.index("--key")+1], self.expected_content))
                if self.fail_execution == "upload" and len(self.writes) == 2:
                    raise RuntimeError("private diagnostic")
                return json.dumps(dict(VersionId="version", ServerSideEncryption="AES256",
                                       ChecksumSHA256=checksum) | self.receipt)
            if args[0] == "list-objects-v2":
                return json.dumps(self.current)
            if args[0] == "list-object-versions":
                return json.dumps(self.history)
            if args[0] == "get-object":
                Path(args[-1]).write_text(json.dumps(dict(version=4, serial=7, lineage="private", resources=[])))
                return json.dumps({"VersionId": "abc123"})
        if cmd == "terraform":
            if action == "apply" and self.fail_execution:
                if self.fail_execution != "ordinary":
                    self.emergency.write_bytes(b"private state")
                raise RuntimeError("operation failed")
            if action == "plan":
                self.assertIn("-lock=true", args)
                self.assertIn("-var-file=pilot.tfvars", args)
                self.assertEqual(options["code"], 2)
                Path(args[-1].split("=", 1)[1]).write_bytes(b"private plan")
            elif action == "state":
                return "\n".join(self.addresses).encode()
            elif action == "show":
                return json.dumps({"resource_changes": [
                    {"address": name, "change": {"after": {"permissions_boundary": self.boundary}}}
                    for name in self.addresses
                ]}).encode()
            elif action not in ("init", "apply"):
                self.fail(action)
            return b""
        if cmd == "jq":
            self.assertIn("review/check-plan.jq", args)
            self.assertIn("remote", args)
            self.assertIn(b"resource_changes", options["stdin"])
            return b"21 creates"
        self.fail(cmd)

    @patch("builtins.print")
    def test_emergency_state_is_saved_once_and_execution_stays_failed(self, output):
        self.fail_execution = True
        with patch.object(pilot, "approval", return_value=True), self.assertRaisesRegex(
                RuntimeError, "Emergency state preserved"):
            pilot.create(self.work)
        self.assertEqual(self.writes, [(f"pilot/probes/123-{SHA}.age", b"RR-831 recovery readiness"),
                                       (f"pilot/incidents/123-{SHA}.age", b"private state")])
        self.assertFalse(self.emergency.exists())
        self.assertNotIn("private", str(output.call_args_list))
        self.assertEqual([c.args[1] for c in self.external.call_args_list if c.args[0] == "terraform"],
                         ["init", "plan", "show", "apply"])

    @patch("builtins.print")
    def test_failed_rescue_retains_local_copy_and_suppresses_diagnostics(self, _):
        self.fail_execution = "upload"
        with patch.object(pilot, "approval", return_value=True), self.assertRaisesRegex(
                RuntimeError, "CRITICAL") as error:
            pilot.create(self.work)
        self.assertTrue(error.exception.__suppress_context__)
        self.assertNotIn("private", str(error.exception))
        self.assertEqual(self.emergency.read_bytes(), b"private state")

    @patch("builtins.print")
    def test_ordinary_failure_only_writes_probe(self, _):
        self.fail_execution = "ordinary"
        with patch.object(pilot, "approval", return_value=True), self.assertRaisesRegex(
                RuntimeError, "operation failed"):
            pilot.create(self.work)
        self.assertEqual(len(self.writes), 1)

    @patch("builtins.print")
    def test_invalid_probe_blocks_execution(self, _):
        for bad in [dict(VersionId="null"), dict(VersionId=""), dict(ChecksumSHA256="bad"),
                    dict(ServerSideEncryption=None)]:
            with patch.dict(self.receipt, bad), patch.object(pilot, "approval", return_value=True), self.assertRaisesRegex(
                    RuntimeError, "Unverified"):
                pilot.create(self.work)
        self.assertFalse(any(c.args[:2] == ("terraform", "apply") for c in self.external.call_args_list))

    def test_rescue_freeze_and_unsafe_files(self):
        for bad in [dict(Versions=[{}]), dict(DeleteMarkers=[{}]), dict(IsTruncated=True)]:
            with patch.dict(self.history, bad), self.assertRaisesRegex(RuntimeError, "Prior rescue"):
                pilot.check_rescue(self.work)
        self.emergency.symlink_to(self.work / "missing")
        with self.assertRaisesRegex(RuntimeError, "Existing local"):
            pilot.check_rescue(self.work)
        with self.assertRaisesRegex(RuntimeError, "Unsafe"):
            pilot.preserve(self.emergency, pilot.RESCUE_PREFIX)
        self.assertFalse(self.writes)

    def test_dispatch_and_audit_evidence(self):
        pilot.preflight("provision")
        for key, bad in [("GITHUB_REF", "refs/heads/test"), ("GITHUB_ACTOR_ID", "1"),
                         ("GITHUB_RUN_ATTEMPT", "2"), ("ENABLED_SHA", ""), ("GITHUB_SHA", "b" * 40),
                         ("REVIEW_RUN_ID", "../1"), ("GITHUB_EVENT_NAME", "pull_request")]:
            with patch.dict(os.environ, {key: bad}), self.assertRaises(RuntimeError):
                pilot.preflight("provision")
        for key, bad in [("head_sha", "b" * 40), ("run_attempt", 2), ("conclusion", "skipped"),
                         ("created_at", "2025-01-01T00:00:00Z"), ("path", "another.yml")]:
            with patch.dict(self.review, {key: bad}), self.assertRaises(RuntimeError):
                pilot.preflight("provision")
        self.job["steps"][0]["conclusion"] = "skipped"
        with self.assertRaises(RuntimeError):
            pilot.preflight("provision")

    def test_issue_approval(self):
        c = comment("exact")
        self.assertTrue(pilot.decision([c], "exact", NOW, NOW))
        for bad in [dict(body="other"), dict(updated_at="edited"), dict(user={"id": 1}),
                    dict(created_at="2025-12-31T23:59:59Z")]:
            self.assertFalse(pilot.decision([c | bad], "exact", NOW, NOW))
        with self.assertRaises(RuntimeError):
            pilot.decision([c, comment("/cancel-dev-pilot 831")], "exact", NOW, NOW)
        with self.assertRaises(RuntimeError):
            pilot.decision([c], "exact", NOW, NOW + pilot.WINDOW)

    def test_no_existing_state(self):
        self.history["Versions"] = [{"Key": pilot.KEY + ".tflock", "IsLatest": False}]
        pilot.unused()
        for data, bad in [(self.current, {"KeyCount": 1}), (self.history, {"IsTruncated": True}),
                          (self.history, {"Versions": [{"Key": pilot.KEY, "IsLatest": False}]}),
                          (self.history, {"DeleteMarkers": [{"Key": pilot.KEY}]})]:
            with patch.dict(data, bad), self.assertRaises(RuntimeError):
                pilot.unused()

    def test_inspect_one_version(self):
        pilot.preflight("recover")
        self.assertNotIn("private", pilot.inspect_version(self.work))
        self.assertIn("--version-id=abc123", self.external.call_args.args)
        with patch.dict(os.environ, STATE_VERSION="null"), self.assertRaises(RuntimeError):
            pilot.preflight("recover")
        with patch.dict(os.environ, STATE_VERSION="other"), self.assertRaises(RuntimeError):
            pilot.inspect_version(self.work)

    def test_no_execution_without_independent_boundary(self):
        self.boundary = "wrong"
        with self.assertRaisesRegex(RuntimeError, "boundary"):
            pilot.create(self.work)

    @patch("builtins.print")
    def test_no_execution_after_tamper_or_withdrawal(self, _):
        def tamper(*args):
            (self.work / "pilot.tfplan").write_bytes(b"changed")
            return True
        for response in (tamper, [True, False]):
            with patch.object(pilot, "approval", side_effect=response), self.assertRaises(RuntimeError):
                pilot.create(self.work)
        self.assertFalse(any(call.args[:2] == ("terraform", "apply") for call in self.external.call_args_list))

    @patch("builtins.print")
    def test_single_saved_plan_only(self, output):
        with patch.object(pilot, "approval", return_value=True) as approval:
            pilot.create(self.work)
        self.assertEqual(approval.call_count, 2)
        self.assertIn(f"/create-dev-pilot 831 123 {SHA}", approval.call_args.args[0])
        self.assertNotIn("private", str(output.call_args))
        calls = [c.args for c in self.external.call_args_list if c.args[:2] == ("terraform", "apply")]
        self.assertEqual(calls, [("terraform", "apply", "-input=false", "-lock=true",
                                  "-lock-timeout=0s", str(self.work / "pilot.tfplan"))])


if __name__ == "__main__":
    unittest.main()
