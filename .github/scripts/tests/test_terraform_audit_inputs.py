import base64
import contextlib
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch


SPEC = importlib.util.spec_from_file_location(
    "audit_inputs", Path(__file__).resolve().parents[1] / "terraform-audit-inputs.py"
)
AUDIT = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(AUDIT)
REVIEWED_MANIFEST = Path(__file__).resolve().parents[2] / "config" / "terraform-audit-global.json"


class AuditInputsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.output = Path(self.temp.name) / "prepared"
        self.package_paths = {env: Path(self.temp.name) / f"{env}.zip" for env in ("dev",)}
        self.payload = b"opaque-reviewed-zip-never-executed"
        self.digest = base64.b64encode(hashlib.sha256(self.payload).digest()).decode()
        self.manifest = {
            "variables": {"enable_private_environment_identity": True},
            "packages": {
                env: {"function_name": f"recruiterreply-{env}-private-edge", "sha256_base64": self.digest}
                for env in ("dev",)
            },
        }
        self.metadata = Mock(return_value={"sha": self.digest, "url": "https://packages.s3.amazonaws.com/code?signature=private"})
        self.download = Mock(return_value=self.payload)

    def prepare(self):
        return AUDIT.prepare(self.manifest, self.output, self.metadata, self.download, self.package_paths, lambda: "reviewed-arn")

    def test_reviewed_manifest_preserves_bff_session_infrastructure(self):
        manifest = json.loads(REVIEWED_MANIFEST.read_text())
        self.assertIs(manifest["variables"].get("create_bff_session_infrastructure"), True)

    def test_reviewed_manifest_preserves_live_dev_managed_login_and_google(self):
        # Omitting these planned deletion of the live Dev custom domain,
        # branding and Google sign-in (#939); keys must match Terraform's check.
        variables = json.loads(REVIEWED_MANIFEST.read_text())["variables"]
        domains = variables["private_environment_application_managed_login_domains"]
        self.assertEqual(domains, {"dev": "app-auth-dev.recruiterreply.com"})
        self.assertEqual(set(variables["private_environment_application_managed_login_certificate_arns"]), set(domains))
        self.assertRegex(variables["private_environment_application_managed_login_certificate_arns"]["dev"],
                         r"^arn:aws:acm:us-east-1:[0-9]{12}:certificate/[0-9a-f-]+$")
        self.assertEqual(set(variables["cognito_bff_managed_login_branding_environments"]), set(domains))
        self.assertIn("dev", variables["application_identity_environments"])
        self.assertEqual(variables["cognito_bff_supported_identity_providers"]["dev"], ["COGNITO", "Google"])
        self.assertNotIn("application_passwordless_email_otp_environments", variables)

    def test_reviewed_manifest_pins_pass_allowlist_validation(self):
        manifest = json.loads(REVIEWED_MANIFEST.read_text())
        pins = {env: package["sha256_base64"] for env, package in manifest["packages"].items()}
        self.assertEqual(set(pins), {"dev"})
        for digest in pins.values():
            self.assertEqual(len(base64.b64decode(digest, validate=True)), 32)
        metadata = Mock(side_effect=lambda name: {"sha": pins[name.split("-")[1]], "url": "https://packages.s3.amazonaws.com/code"})
        download = Mock(side_effect=RuntimeError("reached download after validation"))
        with self.assertRaisesRegex(RuntimeError, "reached download"):
            AUDIT.prepare(manifest, self.output, metadata, download, self.package_paths)
        metadata.assert_called_once_with("recruiterreply-dev-private-edge")

    def test_verified_packages_produce_private_local_inputs_without_urls(self):
        destination = self.prepare()
        variables = json.loads(destination.read_text())
        self.assertEqual(variables["prod_viewer_certificate_arn"], "reviewed-arn")
        self.assertTrue(variables["enable_private_environment_identity"])
        self.assertEqual(set(variables["private_edge_package_files"]), {"dev"})
        for path in variables["private_edge_package_files"].values():
            self.assertEqual(Path(path).read_bytes(), self.payload)
            self.assertEqual(Path(path).stat().st_mode & 0o777, 0o600)
        self.assertEqual(self.output.stat().st_mode & 0o777, 0o700)
        self.assertEqual(destination.stat().st_mode & 0o777, 0o600)
        self.assertNotIn("signature", destination.read_text())

    def test_changed_deployed_hash_stops_before_download(self):
        self.metadata.return_value["sha"] = "changed"
        with self.assertRaises(ValueError):
            self.prepare()
        self.download.assert_not_called()
        self.assertFalse((self.output / "global.tfvars.json").exists())

    def test_tampered_bytes_do_not_produce_terraform_inputs(self):
        self.download.return_value = b"tampered"
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertFalse((self.output / "global.tfvars.json").exists())
        self.assertFalse((self.output / "dev.zip").exists())

    def test_unapproved_urls_and_redirects_are_rejected(self):
        for url in ("http://packages.s3.amazonaws.com/code", "https://amazonaws.com.evil.example/code",
                    "http://169.254.169.254/", "https://user@packages.s3.amazonaws.com/code",
                    "https://packages.s3.amazonaws.com:8443/code"):
            with self.subTest(url=url), self.assertRaises(ValueError):
                AUDIT.validate_url(url)
        redirects = AUDIT.AwsRedirects()
        with self.assertRaises(ValueError):
            redirects.redirect_request(None, None, 302, "Found", {}, "https://evil.example/code")

    def test_manifest_cannot_select_an_unrelated_function_or_output_path(self):
        self.manifest["packages"]["dev"]["function_name"] = "unrelated-production-function"
        with self.assertRaises(ValueError):
            self.prepare()
        self.metadata.assert_not_called()
        self.assertFalse(self.output.exists())

    def test_existing_output_is_never_overwritten(self):
        self.output.mkdir()
        marker = self.output / "keep"
        marker.write_text("existing")
        with self.assertRaises(FileExistsError):
            self.prepare()
        self.metadata.assert_not_called()
        self.assertEqual(marker.read_text(), "existing")

    def test_existing_package_filename_is_never_overwritten(self):
        self.package_paths["dev"].write_text("existing")
        with self.assertRaises(FileExistsError):
            self.prepare()
        self.metadata.assert_not_called()
        self.assertEqual(self.package_paths["dev"].read_text(), "existing")
        self.assertFalse(self.output.exists())

    def test_cleanup_removes_only_its_own_symlinks_even_after_target_removal(self):
        self.package_paths["dev"].symlink_to(self.output / "dev.zip")
        unrelated = Path(self.temp.name) / "unrelated-existing.zip"
        unrelated.write_text("keep-existing-file")
        AUDIT.cleanup(self.output, self.package_paths)
        self.assertFalse(self.package_paths["dev"].is_symlink())
        self.assertEqual(unrelated.read_text(), "keep-existing-file")
        self.package_paths["dev"].symlink_to(Path(self.temp.name) / "unrelated.zip")
        AUDIT.cleanup(self.output, self.package_paths)
        self.assertTrue(self.package_paths["dev"].is_symlink())

    def test_errors_do_not_disclose_signed_urls(self):
        manifest = Path(self.temp.name) / "manifest.json"
        manifest.write_text(json.dumps(self.manifest))
        stderr = io.StringIO()
        args = ["audit", "--manifest", str(manifest), "--output", str(self.output)]
        with patch("sys.argv", args), patch.object(AUDIT, "prepare", side_effect=RuntimeError("private-signed-url")), contextlib.redirect_stderr(stderr):
            self.assertEqual(AUDIT.main(), 1)
        self.assertNotIn("private-signed-url", stderr.getvalue())

    def test_checksum_mismatch_reports_only_the_environment(self):
        manifest = Path(self.temp.name) / "manifest.json"
        manifest.write_text(json.dumps(self.manifest))
        stderr = io.StringIO()
        args = ["audit", "--manifest", str(manifest), "--output", str(self.output)]
        with patch("sys.argv", args), patch.object(AUDIT, "prepare", side_effect=AUDIT.ReviewedPackageMismatch("dev")), contextlib.redirect_stderr(stderr):
            self.assertEqual(AUDIT.main(), 1)
        self.assertIn("Reviewed dev edge package checksum does not match", stderr.getvalue())
        self.assertNotIn(self.digest, stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
