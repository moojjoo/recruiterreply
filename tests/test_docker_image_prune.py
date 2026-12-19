"""Unit tests for the image retention selection algorithm (no Docker required)."""
import importlib.util
import base64
import hashlib
import io
import json
import zipfile
from datetime import datetime, timezone
import pathlib
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

SCRIPT = pathlib.Path(__file__).resolve().parents[1] / "scripts" / "recruiterreply-image-prune.py"
spec = importlib.util.spec_from_file_location("image_prune", SCRIPT)
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class RetentionTests(unittest.TestCase):
    def image(self, n, tags=None):
        return {"Id": f"sha256:{n:064x}", "Created": f"2026-10-{n:02d}T00:00:00Z",
                "RepoTags": tags if tags is not None else [f"example/backend:{n}"]}

    def test_retains_ten_and_protects_active(self):
        images = [self.image(n) for n in range(1, 16)]
        active = {images[0]["Id"], images[1]["Id"]}
        backend, pinned, rollback, candidates = module.plan(images, active, "example/backend", 10)
        self.assertEqual((len(backend), len(pinned), len(rollback), len(candidates)), (15, 2, 8, 5))
        self.assertFalse(active.intersection(i["Id"] for i in candidates))

    def test_over_ten_protected_keeps_all(self):
        images = [self.image(n) for n in range(1, 16)]
        _, pinned, rollback, candidates = module.plan(images, {i["Id"] for i in images[:12]}, "example/backend", 10)
        self.assertEqual((len(pinned), len(rollback), len(candidates)), (12, 0, 3))

    def test_only_target_repository(self):
        images = [self.image(1, ["postgres:16"]), self.image(2, ["example/backend:2", "another:latest"])]
        backend, _, _, candidates = module.plan(images, set(), "example/backend", 10)
        self.assertEqual(len(backend), 1)
        self.assertEqual(len(candidates), 0)

    def test_stopped_container_reference_is_protected(self):
        images = [self.image(n) for n in range(1, 12)]
        stopped = {images[0]["Id"]}
        _, pinned, _, candidates = module.plan(images, stopped, "example/backend", 10)
        self.assertEqual([i["Id"] for i in pinned], [images[0]["Id"]])
        self.assertNotIn(images[0]["Id"], {i["Id"] for i in candidates})

    def test_target_tags_preserve_unrelated_tag(self):
        image = self.image(1, ["example/backend:old", "postgres:preserve"])
        self.assertEqual(module.target_tags(image, "example/backend"), ["example/backend:old"])

    def test_policy_retains_union_of_environment_shas(self):
        shared = "a" * 40
        test_sha = "b" * 40
        prod_sha = "c" * 40
        images = [
            self.image(1, [f"example/backend:{shared}"]),
            self.image(2, [f"example/backend:{test_sha}"]),
            self.image(3, [f"example/backend:{prod_sha}"]),
            self.image(4, ["example/backend:old"]),
        ]
        policy = {"dev": [shared], "test": [shared, test_sha], "prod": [prod_sha]}
        _, pinned, retained, candidates = module.plan_with_policy(
            images, {images[3]["Id"]}, "example/backend", policy)
        self.assertEqual(len(pinned), 1)
        self.assertEqual({image["Id"] for image in retained},
                         {images[0]["Id"], images[1]["Id"], images[2]["Id"]})
        self.assertEqual(candidates, [])

    def test_local_window_and_rollback_floor_on_shared_host(self):
        ids = [f"{n:040x}" for n in range(1, 12)]
        policy = {"dev": ids[0:4], "test": ids[4:5], "prod": ids[5:6]}
        images = [self.image(n, [f"example/backend:{sha}"]) for n, sha in enumerate(ids, 1)]
        images[6]["Created"] = "2026-12-10T00:00:00.000000001Z"  # Future timestamp.
        images[7]["Created"] = "2026-12-09T23:59:59Z"
        images[8]["Created"] = "unknown"
        images[9]["RepoTags"].append("example/backend:rollback-manual")
        del images[10]["Created"]
        now = datetime(2026, 12, 10, tzinfo=timezone.utc)
        _, pinned, retained, candidates = module.plan_with_policy(
            images, {images[7]["Id"]}, "example/backend", policy, now=now)
        self.assertEqual([i["Id"] for i in pinned], [images[7]["Id"]])
        self.assertEqual({i["Id"] for i in candidates}, {images[3]["Id"]})
        self.assertTrue({images[n]["Id"] for n in [0, 1, 2, 4, 5, 6, 8, 9, 10]}
                        .issubset(i["Id"] for i in retained))
        _, _, _, unpinned_candidates = module.plan_with_policy(
            images, set(), "example/backend", policy, now=now)
        self.assertEqual({i["Id"] for i in unpinned_candidates},
                         {images[3]["Id"], images[7]["Id"]})

    def test_local_plan_digest_changes_when_image_ages_out(self):
        policy = {k: ["a" * 40] for k in ("dev", "test", "prod")}
        image = {"Id": "sha256:1", "Created": "2026-12-10T12:00:00Z",
                 "RepoTags": ["example/backend:" + "b" * 40]}
        def digest(day):
            _, pinned, retained, candidates = module.plan_with_policy(
                [image], set(), "example/backend", policy,
                now=datetime(2026, 12, day, tzinfo=timezone.utc))
            return module.plan_digest("example/backend", policy, pinned, retained, candidates)
        self.assertNotEqual(digest(10), digest(11))

    def test_load_policy_rejects_excess_history(self):
        import json
        invalid = {"dev": [f"{number:040x}" for number in range(11)],
                   "test": ["b" * 40], "prod": ["c" * 40]}
        with tempfile.NamedTemporaryFile("w", encoding="utf-8") as policy_file:
            json.dump(invalid, policy_file)
            policy_file.flush()
            with self.assertRaisesRegex(ValueError, "exceeds limit 10"):
                module.load_policy(policy_file.name)

    def test_plan_digest_changes_when_candidate_tags_change(self):
        policy = {"dev": ["a" * 40], "test": ["b" * 40], "prod": ["c" * 40]}
        candidate = self.image(1, ["example/backend:old"])
        first = module.plan_digest("example/backend", policy, [], [], [candidate])
        candidate["RepoTags"].append("example/backend:new")
        second = module.plan_digest("example/backend", policy, [], [], [candidate])
        self.assertNotEqual(first, second)

    @mock.patch.object(module, "disk_metrics", return_value={"root_used_percent": 25})
    @mock.patch.object(module, "referenced_images", return_value=set())
    @mock.patch.object(module, "inspect_images", return_value=[])
    @mock.patch.object(module.fcntl, "flock")
    @mock.patch("builtins.open", mock.mock_open())
    def test_apply_rejects_stale_plan_digest(self, _flock, _images, _references, _metrics):
        with mock.patch.object(sys, "argv", [str(SCRIPT), "--apply",
                                             "--expected-plan-digest", "0" * 64]), \
             mock.patch.object(module, "remove_candidates") as remove:
            self.assertEqual(module.main(), 2)
            remove.assert_not_called()

    @mock.patch.object(module, "referenced_images", return_value={"sha256:1"})
    def test_new_reference_skips_removal(self, _references):
        candidate = {"Id": "sha256:1", "RepoTags": ["example/backend:old"]}
        removed, skipped, failures = module.remove_candidates([candidate], "example/backend")
        self.assertEqual(removed, [])
        self.assertEqual(skipped[0]["reason"], "newly_referenced")
        self.assertEqual(failures, [])

    @mock.patch.object(module, "docker")
    @mock.patch.object(module, "referenced_images", return_value=set())
    @mock.patch.object(module.subprocess, "run")
    def test_partial_failure_returns_structured_failure(self, run, _references, docker):
        candidate = {"Id": "sha256:1", "RepoTags": ["example/backend:old"]}
        docker.return_value = '[{"Id":"sha256:1","RepoTags":["example/backend:old"]}]'
        run.return_value = subprocess.CompletedProcess([], 1, "", "docker failed")
        _, _, failures = module.remove_candidates([candidate], "example/backend")
        self.assertEqual(failures[0]["error"], "docker failed")

    @mock.patch.object(module, "docker", side_effect=subprocess.CalledProcessError(1, ["docker"]))
    def test_unexpected_docker_failure_propagates(self, _docker):
        with self.assertRaises(subprocess.CalledProcessError):
            module.inspect_images()

    @mock.patch.object(module, "disk_metrics", return_value={"root_used_percent": 25})
    @mock.patch.object(module, "referenced_images", return_value=set())
    @mock.patch.object(module, "inspect_images", return_value=[])
    @mock.patch.object(module.fcntl, "flock")
    @mock.patch("builtins.open", mock.mock_open())
    def test_dry_run_never_removes_images(self, _flock, _images, _references, _metrics):
        with mock.patch.object(sys, "argv", [str(SCRIPT)]), \
             mock.patch.object(module, "remove_candidates") as remove:
            self.assertEqual(module.main(), 0)
            remove.assert_not_called()

    @mock.patch.object(module.fcntl, "flock", side_effect=BlockingIOError)
    @mock.patch("builtins.open", mock.mock_open())
    def test_busy_shared_lock_fails_closed(self, _flock):
        with mock.patch.object(sys, "argv", [str(SCRIPT)]):
            self.assertEqual(module.main(), 2)

    @mock.patch.object(module, "docker", side_effect=subprocess.CalledProcessError(1, ["docker"]))
    @mock.patch.object(module, "referenced_images", return_value=set())
    def test_missing_image_is_skipped(self, _references, _docker):
        candidate = {"Id": "sha256:gone", "RepoTags": ["example/backend:old"]}
        _, skipped, failures = module.remove_candidates([candidate], "example/backend")
        self.assertEqual(skipped[0]["reason"], "missing")
        self.assertEqual(failures, [])

    def test_no_age_window_keeps_only_containers_and_release_floor(self):
        self.assertEqual(module.LOCAL_RETENTION_DAYS, 0)
        releases = [f"{n:040x}" for n in range(1, 5)]
        policy = {"dev": releases, "test": ["e" * 40], "prod": ["f" * 40]}
        now = datetime(2026, 12, 10, tzinfo=timezone.utc)
        images = [{"Id": f"sha256:{n}", "Created": "2026-12-09T23:00:00Z",
                   "RepoTags": ["example/backend:" + sha]} for n, sha in enumerate(releases + ["d" * 40])]
        _, pinned, retained, candidates = module.plan_with_policy(
            images, {images[4]["Id"]}, "example/backend", policy, now=now)
        self.assertEqual(pinned, [images[4]])
        self.assertCountEqual(retained, images[:3])
        self.assertEqual(candidates, [images[3]])

    @mock.patch.object(module.time, "sleep")
    def test_lock_wait_retries_then_gives_up(self, _sleep):
        with mock.patch.object(module.fcntl, "flock", side_effect=[BlockingIOError, None]):
            self.assertTrue(module.acquire(None, 30))
        with mock.patch.object(module.fcntl, "flock", side_effect=BlockingIOError), \
             mock.patch.object(module.time, "monotonic", side_effect=[0, 10, 31]):
            self.assertFalse(module.acquire(None, 30))

    def test_workflow_applies_after_health_check_without_failing_the_deploy(self):
        root = SCRIPT.parents[1]
        workflow = (root / ".github/workflows/promote.yml").read_text()
        helper = (root / "scripts/push_ec2_env.sh").read_text()
        lock = "/tmp/recruiterreply-docker-deploy.lock"
        self.assertIn(lock, workflow)
        self.assertIn(lock, helper)
        self.assertNotIn("docker image prune", workflow)
        self.assertLess(workflow.index("Backend health check failed"),
                        workflow.index("- name: Apply backend image retention"))
        self.assertIn("bash .github/scripts/run-image-retention.sh apply false", workflow)
        self.assertIn("RETENTION_POLICY_B64:", workflow)
        self.assertIn("deployments: read", workflow)
        self.assertNotIn("recruiterreply-image-prune --apply", workflow)

    def test_scheduled_run_applies_from_main_and_dispatch_defaults_to_preview(self):
        workflow = (SCRIPT.parents[1] / ".github/workflows/image-retention.yml").read_text()
        self.assertIn("github.ref == 'refs/heads/main'", workflow)
        self.assertIn("schedule:", workflow)
        self.assertIn("default: preview", workflow)
        self.assertIn("github.event_name == 'schedule' && 'apply' || inputs.mode", workflow)
        self.assertIn('run-image-retention.sh "$MODE" true', workflow)
        for forbidden in ("/usr/local/sbin/", "actions: write", "contents: write"):
            self.assertNotIn(forbidden, workflow)

spec = importlib.util.spec_from_file_location("retention_evidence", SCRIPT.with_name("retention_evidence.py"))
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class DigestPreviewTests(unittest.TestCase):
    repo = "123456789012.dkr.ecr.us-east-1.amazonaws.com/recruiterreply-backend"
    now = datetime(2026, 12, 18, tzinfo=timezone.utc)

    def setUp(self):
        self.policy = {env: [str(n) * 40] for n, env in enumerate(("dev", "test", "prod"), 1)}
        self.mapping = {f"{env}:{tags[0]}": "sha256:" + tags[0][0] * 64
                        for env, tags in self.policy.items()}
        self.evidence = {"repository": self.repo, "digests": self.mapping, "gaps": []}

    def image(self, n, **fields):
        ref = f"{self.repo}@sha256:{str(n) * 64}"
        return {"Id": f"sha256:{n:064x}", "Created": "2026-11-01T00:00:00Z",
                "RepoTags": [ref], "RepoDigests": [ref], **fields}

    def plan(self, images, pins=(), **options):
        return module.plan_with_policy(images, pins, self.repo, self.policy, now=self.now,
                                       evidence=options.get("evidence", self.evidence))

    def test_exact_repository_duplicate_fields_and_old_rollback_images(self):
        foreign = self.image(0, RepoTags=[], RepoDigests=[self.repo + "-copy@sha256:" + "0" * 64])
        images = [self.image(n) for n in range(1, 7)]
        images[3]["RepoTags"] = None
        images[4]["RepoDigests"] = None
        images[5]["RepoTags"].append(self.repo + ":" + "a" * 40)
        backend, pinned, retained, candidates = self.plan(images + [foreign])
        self.assertEqual((len(backend), len(pinned), len(retained), len(candidates)), (6, 0, 3, 3))
        self.assertCountEqual(retained, images[:3])

    def test_protects_stopped_containers_ages_and_ambiguous_references(self):
        images = [self.image(4), self.image(5, Created="unknown"),
                  self.image(6, Created="2026-12-19T00:00:00Z"),
                  self.image(7, RepoTags=["postgres:16"]),
                  self.image(8, RepoTags=[self.repo + ":operator"]),
                  self.image(9, RepoDigests=self.image(4)["RepoDigests"])]
        _, pinned, retained, candidates = self.plan(images, {images[0]["Id"]})
        self.assertEqual(pinned, images[:1])
        self.assertEqual(len(retained), 5)
        self.assertFalse(candidates)

    def test_unverified_mapping_blocks_digest_candidates(self):
        for evidence in [None, {}, dict(self.evidence, gaps=["conflict"]),
                         dict(self.evidence, repository="different"),
                         dict(self.evidence, digests={})]:
            self.assertFalse(self.plan([self.image(4)], evidence=evidence)[3])

    def test_reference_and_evidence_changes_invalidate_fingerprint(self):
        def fingerprint(image, pins=()):
            return module.plan_digest(self.repo, self.policy, *self.plan([image], pins)[1:], self.evidence)
        image = self.image(4)
        initial = fingerprint(image)
        self.assertNotEqual(initial, fingerprint(image, {image["Id"]}))
        self.assertNotEqual(initial, fingerprint(dict(image, RepoDigests=[])))
        self.mapping["prod:" + "3" * 40] = "sha256:" + "b" * 64
        self.assertNotEqual(initial, fingerprint(image))

    def test_legacy_count_apply_is_rejected_for_digest_inventory(self):
        with mock.patch.object(sys, "argv", [str(SCRIPT), "--repo", self.repo, "--apply"]), \
             mock.patch.object(module, "inspect_images", return_value=[self.image(4)]), \
             mock.patch.object(module, "referenced_images", return_value=set()), \
             mock.patch.object(module, "disk_metrics"), mock.patch.object(module, "remove_candidates") as remove, \
             mock.patch.object(module.fcntl, "flock"), mock.patch("builtins.open", mock.mock_open()):
            self.assertEqual(module.main(), 2)
            remove.assert_not_called()

    def run_main(self, evidence, *extra):
        policy_file = tempfile.NamedTemporaryFile("w", suffix=".json", delete=False)
        self.addCleanup(pathlib.Path(policy_file.name).unlink)
        json.dump(self.policy, policy_file)
        policy_file.close()
        argv = [str(SCRIPT), "--repo", self.repo, "--policy-file", policy_file.name, *extra,
                "--preview-evidence-b64", base64.b64encode(json.dumps(evidence).encode()).decode()]
        output = io.StringIO()
        with mock.patch.object(sys, "argv", argv), \
             mock.patch.object(module, "inspect_images", return_value=[self.image(4)]), \
             mock.patch.object(module, "referenced_images", return_value=set()), \
             mock.patch.object(module, "disk_metrics", return_value={"root_used_percent": 79}), \
             mock.patch.object(module, "remove_candidates", return_value=(["ref"], [], [])) as remove, \
             mock.patch.object(module, "LOCK", policy_file.name + ".lock"), \
             mock.patch.object(module.fcntl, "flock"), mock.patch("sys.stdout", output):
            self.addCleanup(pathlib.Path(policy_file.name + ".lock").unlink, missing_ok=True)
            code = module.main()
        summary = json.loads(next(line for line in output.getvalue().splitlines()
                                  if line.startswith("SUMMARY ")).split(" ", 1)[1])
        return code, summary, remove

    def test_apply_removes_digest_candidates_with_complete_evidence(self):
        code, summary, remove = self.run_main(self.evidence, "--apply")
        self.assertEqual(code, 0)
        self.assertEqual(summary["mode"], "apply")
        self.assertEqual(summary["removed_refs"], 1)
        self.assertEqual([i["Id"] for i in remove.call_args.args[0]], [self.image(4)["Id"]])

    def test_apply_with_incomplete_evidence_falls_back_to_preview(self):
        code, summary, remove = self.run_main(dict(self.evidence, gaps=["expired"]), "--apply")
        self.assertEqual(code, 0)
        self.assertEqual(summary["mode"], "preview")
        self.assertEqual(summary["apply_refused"], "rollback evidence incomplete")
        remove.assert_not_called()

    def test_policy_apply_requires_evidence(self):
        with tempfile.NamedTemporaryFile("w") as policy_file, \
             mock.patch.object(sys, "argv", [str(SCRIPT), "--policy-file", policy_file.name, "--apply"]), \
             mock.patch("sys.stderr", io.StringIO()):
            with self.assertRaises(SystemExit):
                module.main()

    @mock.patch.object(module, "referenced_images", return_value=set())
    @mock.patch.object(module.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, "", ""))
    def test_digest_only_candidate_is_removed_by_exact_reference(self, run, _references):
        image = self.image(4)
        with mock.patch.object(module, "docker", return_value=json.dumps([image])):
            removed, skipped, failures = module.remove_candidates([image], self.repo)
        self.assertEqual(removed, image["RepoDigests"])
        self.assertEqual((skipped, failures), ([], []))
        run.assert_called_once_with(["docker", "image", "rm", image["RepoDigests"][0]],
                                    text=True, capture_output=True)
        changed = dict(image, RepoDigests=image["RepoDigests"] + [self.repo + "@sha256:" + "e" * 64])
        run.reset_mock()
        with mock.patch.object(module, "docker", return_value=json.dumps([changed])):
            _, skipped, _ = module.remove_candidates([image], self.repo)
        self.assertEqual(skipped[0]["reason"], "references_changed")
        run.assert_not_called()

    def test_apply_transport_waits_for_the_lock(self):
        with mock.patch.object(runner, "resolve", return_value=self.evidence):
            preview = runner.preview_commands(self.policy, self.repo)["commands"][-1]
            apply = runner.preview_commands(self.policy, self.repo, apply=True)["commands"][-1]
        self.assertNotIn("--apply", preview)
        self.assertIn("--apply --lock-wait 600 --preview-evidence-b64", apply)
        self.assertEqual(json.loads(base64.b64decode(apply.split()[-1])), self.evidence)

    def test_manifest_archive_and_origin_validation_including_legacy_run_url(self):
        sha = self.policy["prod"][0]
        run = {"id": 42, "repository": {"id": 9, "full_name": runner.REPOSITORY},
               "head_repository": {"id": 9}, "head_branch": "main", "conclusion": "success",
               "event": "workflow_dispatch", "path": ".github/workflows/promote-prod.yml", "run_attempt": 1}
        record = {"schema_version": 1, "environment": "prod", "sha": sha, "status": "success",
                  "run_url": f"https://github.com/{runner.REPOSITORY}/actions/runs/42",
                  "backend_digest": self.mapping["prod:" + sha]}
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as archive:
            archive.writestr("release-manifest.json", json.dumps(record))
        artifact = {"workflow_run": {"id": 42}, "id": 7, "size_in_bytes": len(data.getvalue()),
                    "expired": False, "digest": "sha256:" + hashlib.sha256(data.getvalue()).hexdigest()}
        with mock.patch.object(runner, "github", side_effect=lambda path:
                               data.getvalue() if path.endswith("/zip") else json.dumps(run)):
            self.assertEqual(runner.manifest_digest("prod", sha, artifact), record["backend_digest"])
            with self.assertRaises(ValueError):
                runner.manifest_digest("prod", sha, dict(artifact, digest="invalid"))
            with self.assertRaises(ValueError):
                runner.manifest_digest("prod", "c" * 40, artifact)
            run["head_branch"] = "feature"
            with self.assertRaises(ValueError):
                runner.manifest_digest("prod", sha, artifact)

    def test_registry_conflict_blocks_preview_and_current_release_uses_verified_digest(self):
        rows = [{"imageTags": [k.split(":")[1]], "imageDigest": v} for k, v in self.mapping.items()]
        current = ("dev", "1" * 40, rows[0]["imageDigest"])
        with mock.patch.object(runner.subprocess, "check_output", side_effect=lambda *a, **kw:
                               json.dumps({"imageDetails": rows})), \
             mock.patch.object(runner, "release_digest", side_effect=lambda env, sha, current:
                               self.mapping[f"{env}:{sha}"]) as read:
            self.assertEqual(runner.resolve(self.policy, self.repo, current), self.evidence)
            self.assertEqual(read.call_count, 3)
            read.assert_any_call(*current)
            rows[1]["imageDigest"] = "sha256:" + "9" * 64
            result = runner.resolve(self.policy, self.repo, current)
            self.assertTrue(result["gaps"])
            self.assertFalse(self.plan([self.image(4)], evidence=result)[3])

    def test_in_flight_release_must_agree_with_existing_manifests(self):
        sha = self.policy["dev"][0]
        digest = self.mapping["dev:" + sha]
        listing = {"total_count": 0, "artifacts": []}
        with mock.patch.object(runner, "github", side_effect=lambda path: json.dumps(listing)), \
             mock.patch.object(runner, "manifest_digest", return_value=digest):
            self.assertEqual(runner.release_digest("dev", sha, digest), digest)
            with self.assertRaisesRegex(ValueError, "no verified"):
                runner.release_digest("dev", sha)
            listing.update(total_count=1, artifacts=[{"name": "release-manifest-dev-" + sha}])
            with self.assertRaisesRegex(ValueError, "conflicting"):
                runner.release_digest("dev", sha, "sha256:" + "9" * 64)

    def test_transport_is_preview_only_and_contains_no_credentials(self):
        with mock.patch.object(runner, "resolve", return_value=self.evidence), \
             mock.patch.dict("os.environ", {"GH_TOKEN": "sentinel-token"}):
            commands = runner.preview_commands(self.policy, self.repo)["commands"]
        self.assertNotIn("sentinel-token", str(commands))
        self.assertNotIn("--apply", str(commands))
        self.assertIn("--preview-evidence-b64", commands[-1])
        self.assertIn("--policy-file", commands[-1])
        self.assertEqual(json.loads(base64.b64decode(commands[-1].split()[-1])), self.evidence)


class DiskPilotTests(unittest.TestCase):
    def setUp(self):
        with mock.patch.object(sys, "path", [str(SCRIPT.parent), *sys.path]):
            import disk_pilot
        self.pilot = disk_pilot
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = pathlib.Path(self.directory.name)
        self.repo = module.DEFAULT_REPO
        self.request = {"issued": int(disk_pilot.time.time()), "peak_bytes": 200,
                        "reserve_bytes": 100, "path": str(self.root), "budget_basis": "fixture",
                        "platform": {"os": "linux", "architecture": "amd64"},
                        "dev_digest": "sha256:" + "f" * 64}
        self.policy = {env: ["a" * 40] for env in module.POLICY_LIMITS}
        self.evidence = {"repository": self.repo, "gaps": [], "digests": {
            env + ":" + "a" * 40: "sha256:" + "b" * 64 for env in self.policy}}
        self.ref = self.repo + "@sha256:" + "c" * 64
        self.image = {"Id": "sha256:" + "1" * 64, "Created": "2020-01-01T00:00:00Z",
                      "RepoTags": [], "RepoDigests": [self.ref], "Architecture": "amd64", "Os": "linux"}
        self.services = {"/recruiterreply-postgres": ["pg", "pg-image", "running", "healthy", 0, "start"]}
        self.state = disk_pilot.inventory([self.image])
        self.plan = {"image": self.image["Id"], "reference": self.ref, "revision": "a" * 40,
                     "request": self.request, "services": self.services, "inventory": self.state,
                     "policy": self.policy, "rollback": self.evidence}
        self.patch(disk_pilot, "RECEIPTS", self.root)
        self.patch(disk_pilot, "check_idle")
        self.resolve_history = disk_pilot.release_history
        self.history = self.patch(disk_pilot, "release_history", return_value=(self.policy, self.evidence))
        self.services_read = self.patch(disk_pilot, "containers", return_value=self.services)
        self.images = self.patch(disk_pilot.prune, "inspect_images", side_effect=[[self.image], []])
        self.docker = self.patch(disk_pilot.prune, "docker")
        self.space = self.patch(disk_pilot, "capacity", side_effect=[
            {"shortfall_bytes": 50, "free_bytes": 100}, {"free_bytes": 200}])

    def patch(self, obj, name, *args, **kwargs):
        patcher = mock.patch.object(obj, name, *args, **kwargs)
        self.addCleanup(patcher.stop)
        return patcher.start()

    def test_only_unambiguous_unused_digest(self):
        self.patch(self.pilot, "identities", return_value={self.image["Id"]})
        def select(image, protected=()):
            return self.pilot.select([image], self.services, self.policy, self.evidence,
                                     set(protected), self.request["platform"])
        self.assertEqual(select(self.image)[2], self.ref)
        for change in [{"RepoTags": [self.repo + ":" + "d" * 40]}, {"Created": "unknown"},
                       {"RepoDigests": [self.ref, "other@sha256:" + "e" * 64]},
                       {"Id": "pg-image"}]:
            with self.assertRaises(ValueError):
                select({**self.image, **change})
        with self.assertRaises(ValueError):
            select(self.image, {self.image["Id"]})
        self.evidence["gaps"].append("missing release")
        with self.assertRaises(ValueError):
            select(self.image)

    def test_snapshot_checks_recovery_and_skips_only_confirmed_missing(self):
        pilot = self.pilot
        expired = {**self.image, "Created": "2019-01-01T00:00:00Z", "Id": "sha256:" + "2" * 64,
                   "RepoDigests": [self.repo + "@sha256:" + "2" * 64]}
        self.images.side_effect = None
        self.images.return_value = [self.image, expired]
        self.docker.side_effect = lambda *args: str(self.root) if "DockerRootDir" in args[-1] else "engine"
        self.patch(subprocess, "check_output", side_effect=lambda cmd, **kw: "a" * 40 if "HEAD" in cmd else b"")
        def lookup(digest):
            if digest == expired["Id"]:
                raise pilot.MissingImage()
            config = self.image["Id"] if digest == self.ref.split("@")[1] else digest
            return {"config": {"digest": config}}
        api = self.patch(pilot, "manifest", side_effect=lookup)
        plan, state = pilot.snapshot(self.request)
        self.assertEqual(plan["reference"], self.ref)
        self.assertEqual(len(state), 2)
        api.side_effect = lambda digest: {"config": {"digest": self.image["Id"]}}
        with self.assertRaises(ValueError):
            pilot.snapshot(self.request)
        api.side_effect = subprocess.TimeoutExpired("aws", 30)
        with self.assertRaises(subprocess.TimeoutExpired):
            pilot.snapshot(self.request)

    def test_index_child_config_chain_and_rollback_alias(self):
        pilot = self.pilot
        index = self.ref.split("@")[1]
        child = "sha256:" + "2" * 64
        manifests = {index: {"manifests": [{"platform": self.request["platform"], "digest": child}]},
                     child: {"config": {"digest": self.image["Id"]}}}
        self.patch(pilot, "manifest", side_effect=manifests.__getitem__)
        chain = pilot.identities(index, self.request["platform"])
        self.assertEqual(chain, {index, child, self.image["Id"]})
        for local_id in chain:
            with self.assertRaisesRegex(ValueError, "no eligible"):
                pilot.select([{**self.image, "Id": local_id}], self.services, self.policy,
                             self.evidence, {child}, self.request["platform"])
        manifests[index]["manifests"] *= 2
        with self.assertRaisesRegex(ValueError, "ambiguous"):
            pilot.identities(index, self.request["platform"])

    def test_ecr_missing_requires_exact_failure_and_digest(self):
        digest = self.request["dev_digest"]
        failure = {"failureCode": "ImageNotFound", "imageId": {"imageDigest": digest}}
        api = self.patch(subprocess, "check_output", return_value=json.dumps(
            {"images": [], "failures": [failure]}))
        with self.assertRaises(self.pilot.MissingImage):
            self.pilot.manifest(digest)
        with self.assertRaisesRegex(ValueError, "unavailable"):
            self.pilot.manifest(self.image["Id"])
        api.return_value = json.dumps({"images": [{"imageId": failure["imageId"],
                                                   "imageManifest": "{}"}], "failures": []})
        with self.assertRaisesRegex(ValueError, "digest mismatch"):
            self.pilot.manifest(digest)

    def test_release_drift_blocks_removal(self):
        self.history.return_value = (self.policy, {})
        with self.assertRaisesRegex(ValueError, "release history changed"):
            self.pilot.execute(self.plan, self.state)
        self.docker.assert_not_called()

    def test_missing_release_evidence_blocks_snapshot(self):
        self.patch(subprocess, "check_output", return_value=json.dumps(self.policy))
        self.patch(self.pilot, "resolve", return_value={**self.evidence, "gaps": ["expired"]})
        with self.assertRaisesRegex(ValueError, "unverified"):
            self.resolve_history()

    def test_signed_batch_removes_one_exact_reference_and_consumes_approval(self):
        self.pilot.execute(self.plan, self.state)
        self.docker.assert_called_once_with("image", "rm", "--no-prune", self.ref)
        self.images.side_effect = [[self.image]]
        self.space.side_effect = [{"shortfall_bytes": 50, "free_bytes": 100}]
        with self.assertRaises(FileExistsError):
            self.pilot.execute(self.plan, self.state)
        self.assertEqual(self.docker.call_count, 1)

    def test_drift_stopped_container_expiry_and_adequate_space_block(self):
        self.images.side_effect = [[{**self.image, "RepoTags": ["manual"]}]] + [[self.image]] * 3
        self.services_read.side_effect = [{**self.services, "stopped": []}, self.services, self.services]
        self.space.side_effect = [{"shortfall_bytes": 0}, {"shortfall_bytes": 10}]
        self.request["issued"] -= 901
        for _ in range(4):
            with self.assertRaises(ValueError):
                self.pilot.execute(self.plan, self.state)
        self.docker.assert_not_called()

    def test_shared_layers_no_gain_stops(self):
        self.space.side_effect = [{"shortfall_bytes": 50, "free_bytes": 100}, {"free_bytes": 100}]
        with self.assertRaisesRegex(ValueError, "no measurable"):
            self.pilot.execute(self.plan, self.state)
        self.assertEqual(self.docker.call_count, 1)

    def test_docker_failure_consumes_approval(self):
        self.docker.side_effect = subprocess.CalledProcessError(1, "docker")
        with self.assertRaises(subprocess.CalledProcessError):
            self.pilot.execute(self.plan, self.state)
        self.assertTrue((self.root / self.pilot.checksum(self.plan)).exists())

    def test_preview_lock_and_signed_cli(self):
        pilot = self.pilot
        source = self.root / "request"
        source.write_text(json.dumps(self.request))
        lock = self.root / "lock"
        self.patch(pilot.prune, "LOCK", lock)
        self.patch(pilot, "snapshot", return_value=(self.plan, self.state))
        execute = self.patch(pilot, "execute")
        self.patch(sys, "argv", ["disk_pilot", str(source)])
        self.patch(sys, "stdout", io.StringIO())
        with mock.patch.dict(pilot.os.environ):
            with lock.open("w") as handle:
                pilot.fcntl.flock(handle, pilot.fcntl.LOCK_EX)
                with self.assertRaises(BlockingIOError):
                    pilot.main()
            pilot.main()
            execute.assert_not_called()
            source.write_text(sys.stdout.getvalue())
            key = self.root / "owner"
            subprocess.run(["ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", key], check=True)
            signers = self.root / "allowed"
            signers.write_text("moojjoo " + key.with_suffix(".pub").read_text())
            self.patch(pilot, "SIGNERS", signers)
            subprocess.run(["ssh-keygen", "-Y", "sign", "-f", key, "-n",
                            "recruiterreply-disk-pilot", source], check=True)
            sys.argv.extend(["--signature", str(source) + ".sig"])
            pilot.main()
            execute.assert_called_once()
            self.plan["revision"] = "b" * 40
            with self.assertRaisesRegex(ValueError, "approved plan changed"):
                pilot.main()
            source.write_text(source.read_text() + " ")
            with self.assertRaises(subprocess.CalledProcessError):
                pilot.main()
            self.assertEqual(execute.call_count, 1)



class RetentionRunnerScriptTests(unittest.TestCase):
    """Run .github/scripts/run-image-retention.sh against fake aws and python3."""
    root = SCRIPT.parents[1]

    def run_script(self, mode, strict, status, summary):
        with tempfile.TemporaryDirectory() as directory:
            bin_dir = pathlib.Path(directory)
            stdout = "SUMMARY " + json.dumps(summary) if summary else "no summary"
            invocation = json.dumps({"Status": status, "StandardOutputContent": stdout,
                                     "StandardErrorContent": ""})
            (bin_dir / "invocation.json").write_text(invocation)
            fakes = {
                "python3": 'printf \'{"commands":["true"]}\'; printf %s "$*" > "$(dirname "$0")/python-args"',
                "aws": f'case "$*" in *send-command*) echo cmd-1;; *"--query Status"*) echo {status};; '
                       f'*) cat "$(dirname "$0")/invocation.json";; esac',
                "sleep": "true",
            }
            for name, body in fakes.items():
                path = bin_dir / name
                path.write_text("#!/usr/bin/env bash\n" + body + "\n")
                path.chmod(0o755)
            env = {"PATH": f"{bin_dir}:/usr/bin:/bin", "EC2_INSTANCE_ID": "i-1",
                   "RETENTION_POLICY_B64": "e30=", "GH_TOKEN": "x"}
            result = subprocess.run(
                ["bash", str(self.root / ".github/scripts/run-image-retention.sh"), mode, strict, "repo"],
                cwd=self.root, env=env, text=True, capture_output=True)
            args = (bin_dir / "python-args").read_text()
        return result, args

    applied = {"mode": "apply", "removed_refs": 3, "candidate_images": 2,
               "before": {"root_used_percent": 80}, "after": {"root_used_percent": 50}}
    refused = {"mode": "preview", "apply_refused": "rollback evidence incomplete"}

    def test_apply_reports_result_and_passes_apply_flag(self):
        result, args = self.run_script("apply", "true", "Success", self.applied)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("--apply repo", args)
        self.assertIn("Disk 80% -> 50%", result.stdout)

    def test_refused_apply_fails_when_strict_and_warns_otherwise(self):
        strict, _ = self.run_script("apply", "true", "Success", self.refused)
        self.assertEqual(strict.returncode, 1)
        self.assertIn("::error::Image retention removed nothing: rollback evidence incomplete", strict.stdout)
        lenient, _ = self.run_script("apply", "false", "Success", self.refused)
        self.assertEqual(lenient.returncode, 0)
        self.assertIn("::warning::", lenient.stdout)

    def test_failed_command_or_missing_summary_fails_when_strict(self):
        failed, _ = self.run_script("apply", "true", "Failed", self.applied)
        self.assertEqual(failed.returncode, 1)
        missing, _ = self.run_script("preview", "true", "Success", None)
        self.assertEqual(missing.returncode, 1)
        preview, args = self.run_script("preview", "true", "Success", {"mode": "preview"})
        self.assertEqual(preview.returncode, 0)
        self.assertNotIn("--apply", args)

if __name__ == "__main__":
    unittest.main()
