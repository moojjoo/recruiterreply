"""Static regression tests for the shared-EC2 deployment safety contract."""
import os
import tempfile
import pathlib
import re
import shutil
import subprocess
import unittest


ROOT = pathlib.Path(__file__).resolve().parents[1]
PROMOTE = (ROOT / ".github/workflows/promote.yml").read_text()
COMPOSE = (ROOT / "infra/aws/docker-compose.multi-env.yml").read_text()
HELPER = (ROOT / "scripts/push_ec2_env.sh").read_text()
PREFLIGHT = (ROOT / "scripts/recruiterreply-host-preflight.sh").read_text()
RUNBOOK = (ROOT / "docs/SHARED_EC2_OPERATIONS_RUNBOOK.md").read_text()


class SharedEc2SafetyTests(unittest.TestCase):
    def test_all_environment_service_and_database_boundaries_are_explicit(self):
        for environment, port in (("dev", "5001"), ("test", "5002"), ("prod", "5003")):
            self.assertIn(f"container_name: recruiterreply-backend-{environment}", COMPOSE)
            self.assertIn(f'127.0.0.1:{port}:5000', COMPOSE)
            self.assertIn(f"Database=recruiterreply_{environment}", COMPOSE)
            self.assertIn(f"awslogs-stream: backend-{environment}", COMPOSE)

    def test_dev_deploy_leaves_shared_postgres_out_of_compose_graph(self):
        dev = COMPOSE.split("\n  backend-dev:\n", 1)[1].split("\n  backend-test:", 1)[0]
        self.assertNotIn("depends_on:", dev)
        self.assertIn("backend-dev) compose_options=--no-deps", HELPER)
        self.assertIn("up -d ${compose_options} ${TARGET_SERVICE}", HELPER)
        starts = [line for line in HELPER.splitlines() if "up -d postgres" in line]
        self.assertEqual(len(starts), 1)
        self.assertIn("if [ '${TARGET_SERVICE}' != backend-dev ]; then", starts[0])

    def test_dev_requires_existing_healthy_database(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            (root / ".env").write_text("BACKEND_IMAGE_DEV=fixture\n")
            sudo = root / "sudo"
            sudo.write_text("""#!/bin/bash
case "$*" in
  "docker info") exit 0 ;;
  "docker compose "*" config --services") printf '%s\\n' backend-dev postgres ;;
  "docker inspect --type container --format {{.State.Status}}:{{.State.Health.Status}} recruiterreply-postgres")
    [[ "$HEALTH" != missing ]] || exit 1
    echo "$HEALTH" ;;
  *) exit 2 ;;
esac
""")
            sudo.chmod(0o700)
            for status in ("running:healthy", "paused:healthy", "running:starting", "running:unhealthy", "missing"):
                with self.subTest(status=status):
                    result = subprocess.run(
                        ["bash", ROOT / "scripts/recruiterreply-host-preflight.sh", "dev",
                         root, ROOT / "infra/aws/docker-compose.multi-env.yml"],
                        env=dict(os.environ, PATH=f"{directory}:/usr/bin:/bin", HEALTH=status,
                                 MAX_LOAD_PER_CPU="10000", MAX_DISK_USED_PERCENT="101",
                                 MIN_AVAILABLE_MEMORY_MB="0"),
                        capture_output=True, text=True, check=False,
                    )
                    self.assertEqual(result.returncode, 0 if status == "running:healthy" else 1, result.stderr)
                    if status != "running:healthy":
                        self.assertIn("shared database", result.stderr)

    def test_dev_only_log_cache_keeps_cloudwatch_and_local_troubleshooting(self):
        _, separator, services = COMPOSE.partition("\n  backend-dev:\n")
        self.assertTrue(separator)
        dev, separator, _ = services.partition("\n  backend-test:\n")
        self.assertTrue(separator)
        for setting in (
            "driver: awslogs",
            "awslogs-group: /recruiterreply/dev/backend",
            "awslogs-stream: backend-dev",
            'cache-disabled: "false"',
            'cache-max-size: "10m"',
            'cache-max-file: "3"',
        ):
            self.assertIn(setting, dev)
        for option in ("cache-disabled:", "cache-max-size:", "cache-max-file:"):
            self.assertEqual(COMPOSE.count(option), 1)
            self.assertIn(option, dev)

    def test_promotion_preflight_precedes_pull_and_targets_one_backend(self):
        self.assertIn("recruiterreply-host-preflight.sh", PROMOTE)
        self.assertLess(PROMOTE.index("recruiterreply-host-preflight.sh"), PROMOTE.index("docker compose --env-file"))
        self.assertIn("pull \\($backend_service)", PROMOTE)
        self.assertIn("up -d \\($backend_service)", PROMOTE)
        self.assertNotIn("docker compose down", PROMOTE)
        self.assertNotIn("docker image prune -f", PROMOTE)

    def test_every_compose_mutation_path_uses_the_shared_lock(self):
        lock = "/tmp/recruiterreply-docker-deploy.lock"
        self.assertIn(lock, PROMOTE)
        self.assertIn(lock, HELPER)
        self.assertLess(HELPER.index("flock -w 600"), HELPER.index("docker compose"))

    def test_preflight_is_fail_closed_and_environment_scoped(self):
        self.assertIn("dev|test|prod", PREFLIGHT)
        self.assertIn("used_percent < MAX_DISK_USED_PERCENT", PREFLIGHT)
        self.assertIn("available_memory_kb >= MIN_AVAILABLE_MEMORY_MB * 1024", PREFLIGHT)
        self.assertIn("load_per_cpu", PREFLIGHT)
        self.assertIn("config --services", PREFLIGHT)
        self.assertIn("grep -Fxq \"$TARGET_SERVICE\"", PREFLIGHT)
        self.assertIn("grep -Fxq postgres", PREFLIGHT)

    def test_preflight_load_comparison_is_gawk_compatible(self):
        self.assertNotIn('awk -v load=', PREFLIGHT)
        self.assertIn('awk -v measured_load_per_cpu=', PREFLIGHT)
        self.assertIn('measured_load_per_cpu < limit', PREFLIGHT)

        gawk = shutil.which("gawk")
        if gawk is None:
            self.skipTest("gawk is not installed")

        command = [
            gawk,
            "-v",
            "measured_load_per_cpu=0.1000",
            "-v",
            "limit=0.9000",
            "BEGIN { exit !(measured_load_per_cpu < limit) }",
        ]
        self.assertEqual(subprocess.run(command, check=False).returncode, 0)
        command[2] = "measured_load_per_cpu=0.9500"
        self.assertNotEqual(subprocess.run(command, check=False).returncode, 0)

    def test_runbook_defines_observability_and_split_decision_thresholds(self):
        for term in ("CPU", "memory", "disk", "EBS", "database", "latency", "restart", "lock"):
            self.assertRegex(RUNBOOK, re.compile(term, re.IGNORECASE))
        for threshold in ("80%", "85%", "90%", "15 minutes"):
            self.assertIn(threshold, RUNBOOK)
        self.assertIn("must not automatically provision", RUNBOOK)


if __name__ == "__main__":
    unittest.main()
