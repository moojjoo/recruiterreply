"""Unit tests for the image retention selection algorithm (no Docker required)."""
import importlib.util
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
        images[6]["Created"] = "2026-11-26T00:00:00.000000001Z"  # At cutoff.
        images[7]["Created"] = "2026-11-25T23:59:59Z"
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
        image = {"Id": "sha256:1", "Created": "2026-11-26T00:00:00Z",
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

    def test_workflow_preview_is_locked_and_post_health_check(self):
        root = SCRIPT.parents[1]
        workflow = (root / ".github/workflows/promote.yml").read_text()
        helper = (root / "scripts/push_ec2_env.sh").read_text()
        lock = "/tmp/recruiterreply-docker-deploy.lock"
        self.assertIn(lock, workflow)
        self.assertIn(lock, helper)
        self.assertNotIn("docker image prune -f", workflow)
        self.assertLess(workflow.index("Backend health check failed"),
                        workflow.index("- name: Preview backend image retention"))
        self.assertIn('grep -q \'^SUMMARY .*"mode": "preview"\'', workflow)
        self.assertIn("--policy-file", workflow)
        self.assertIn("deployments: read", workflow)
        self.assertEqual(workflow.count("recruiterreply-image-prune --repo"), 1)
        self.assertNotIn("recruiterreply-image-prune --apply", workflow)

    def test_manual_apply_requires_confirmation_and_preview_digest(self):
        workflow = (SCRIPT.parents[1] / ".github/workflows/image-retention.yml").read_text()
        self.assertIn("DELETE-DEV10-TEST5-PROD4", workflow)
        self.assertIn("expected_plan_digest", workflow)
        self.assertIn("--expected-plan-digest", workflow)
        self.assertIn("--apply", workflow)


if __name__ == "__main__":
    unittest.main()
