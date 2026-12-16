"""RR-831 synthetic failed-write rehearsal. No Terraform, production imports or state inputs."""

import hashlib
import json
import multiprocessing
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from uuid import uuid4

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM


def synthetic_record():
    lineage = str(uuid4())
    canary = f"SYNTHETIC-ONLY-{uuid4()}"
    return {
        "version": 4, "serial": 1, "lineage": lineage,
        "resources": [{"type": "fixture_only", "name": "partial"}],
        "synthetic_marker": canary,
    }


def publish(fixture, key, context, archive):
    payload = json.dumps(fixture).encode()
    nonce = os.urandom(12)
    envelope = nonce + AESGCM(key).encrypt(nonce, payload, context)
    with tempfile.NamedTemporaryFile(dir=archive.parent) as staging:
        staging.write(envelope)
        staging.flush()
        os.fsync(staging.fileno())
        # Expose complete ciphertext only, without replacing prior evidence.
        os.link(staging.name, archive)
    return hashlib.sha256(payload).digest()


def wrapping(context):
    return padding.OAEP(mgf=padding.MGF1(hashes.SHA256()), algorithm=hashes.SHA256(), label=context)


def failed_writer(archive, public, context, send):
    # Start after a simulated first-write failure with no prior state version.
    fixture = synthetic_record()
    key = AESGCM.generate_key(bit_length=256)
    digest = publish(fixture, key, context, archive)
    wrapped = serialization.load_der_public_key(public).encrypt(key, wrapping(context))
    send.send_bytes(json.dumps({
        "wrapped": wrapped.hex(), "digest": digest.hex(),
        "lineage": fixture["lineage"], "marker": fixture["synthetic_marker"],
    }).encode())


class FirstWriteRehearsal(unittest.TestCase):
    def setUp(self):
        # Model a separate custodian. Nothing survives this test process.
        self.vault = Path(self.enterContext(tempfile.TemporaryDirectory(dir="/dev/shm")))
        self.archive = self.vault / "synthetic.enc"
        self.key = AESGCM.generate_key(bit_length=256)
        self.context = f"RR-831/synthetic/dev-isolated/first-write/{uuid4()}".encode()
        self.fixture = synthetic_record()
        self.lineage = self.fixture["lineage"]
        self.canary = self.fixture["synthetic_marker"]

    def capture(self):
        # Model the instant after a failed first write, with no prior version.
        # Generate the payload here so this fixture never takes a filename or stdin.
        return publish(self.fixture, self.key, self.context, self.archive)

    def test_recover_after_writer_exits(self):
        reader = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        public = reader.public_key().public_bytes(
            serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)
        ctx = multiprocessing.get_context("spawn")
        receive, send = ctx.Pipe(duplex=False)
        with receive, send:
            writer = ctx.Process(target=failed_writer, args=(self.archive, public, self.context, send))
            writer.start()
            send.close()
            writer.join(15)
            if writer.is_alive():
                writer.kill()
                writer.join()
                self.fail("Synthetic writer timed out")
            self.assertEqual(writer.exitcode, 0)
            self.assertTrue(receive.poll(1))
            receipt = json.loads(receive.recv_bytes(1024))
        # Writer exited. The reader alone has the ephemeral unwrapping key.
        self.key = reader.decrypt(bytes.fromhex(receipt["wrapped"]), wrapping(self.context))
        self.lineage = receipt["lineage"]
        self.canary = receipt["marker"]
        self.assertEqual(self.inspect(bytes.fromhex(receipt["digest"])),
                         {"serial": 1, "resource_blocks": 1})

    def inspect(self, receipt):
        # Report only aggregate metadata. No restore or retry path.
        with os.fdopen(os.open(self.archive, os.O_RDONLY | os.O_NOFOLLOW), "rb") as stream:
            info = os.fstat(stream.fileno())
            if info.st_uid != os.getuid() or info.st_mode & 0o077:
                raise PermissionError("Unsafe evidence access")
            envelope = stream.read()
        if len(envelope) < 12 + 16:
            raise ValueError("Incomplete envelope")
        payload = AESGCM(self.key).decrypt(envelope[:12], envelope[12:], self.context)
        if hashlib.sha256(payload).digest() != receipt:
            raise ValueError("Unexpected receipt")
        record = json.loads(payload)
        if (type(record.get("version")) is not int or record["version"] != 4
                or type(record.get("serial")) is not int
                or record["serial"] != 1 or record.get("lineage") != self.lineage
                or record.get("synthetic_marker") != self.canary
                or record.get("resources") != [{"type": "fixture_only", "name": "partial"}]):
            raise ValueError("Unexpected synthetic record")
        return {"serial": record["serial"], "resource_blocks": len(record["resources"])}

    def test_inspect_after_loss_of_original(self):
        receipt = self.capture()
        self.fixture.clear()
        self.assertEqual(self.vault.stat().st_mode & 0o777, 0o700)
        self.assertEqual(self.archive.stat().st_mode & 0o777, 0o600)
        self.assertEqual(list(self.vault.iterdir()), [self.archive])
        envelope = self.archive.read_bytes()
        for marker in (self.canary.encode(), self.lineage.encode(), self.key):
            self.assertFalse(marker in envelope)
        self.assertEqual(self.inspect(receipt), {"serial": 1, "resource_blocks": 1})

    def test_interrupted_capture_publishes_nothing(self):
        with patch.object(os, "fsync", side_effect=OSError("Synthetic write failure")):
            with self.assertRaises(OSError):
                self.capture()
        self.assertEqual(list(self.vault.iterdir()), [])

    def test_duplicate_capture_preserves_original(self):
        receipt = self.capture()
        first = self.archive.read_bytes()
        with self.assertRaises(FileExistsError):
            self.capture()
        self.assertTrue(self.archive.read_bytes() == first)
        self.inspect(receipt)

    def test_missing_or_unsafe_evidence(self):
        with self.assertRaises(FileNotFoundError):
            self.inspect(b"")
        receipt = self.capture()
        self.archive.chmod(0o640)
        with self.assertRaises(PermissionError):
            self.inspect(receipt)

    def test_symlink_cannot_replace_the_archive(self):
        receipt = self.capture()
        alias = self.vault / "alias"
        alias.symlink_to(self.archive)
        self.archive = alias
        with self.assertRaises(OSError):
            self.inspect(receipt)

    def test_tampered_or_incomplete_ciphertext(self):
        receipt = self.capture()
        original = self.archive.read_bytes()
        for damaged in (b"", original[:-1], original[:-1] + bytes([original[-1] ^ 1])):
            self.archive.write_bytes(damaged)
            with self.assertRaises((InvalidTag, ValueError)):
                self.inspect(receipt)

    def test_wrong_receipt_run_or_key(self):
        receipt = self.capture()
        with self.assertRaisesRegex(ValueError, "receipt"):
            self.inspect(bytes(32))
        with patch.object(self, "context", b"different-run"), self.assertRaises(InvalidTag):
            self.inspect(receipt)
        with patch.object(self, "key", AESGCM.generate_key(bit_length=256)), self.assertRaises(InvalidTag):
            self.inspect(receipt)

    def test_authenticated_but_unexpected_record(self):
        for field, value in (("version", 4.0), ("serial", True), ("serial", 2),
                             ("lineage", "other"), ("resources", [])):
            with self.subTest(field=field, value=value), patch.dict(self.fixture, {field: value}):
                self.archive = self.vault / str(uuid4())
                receipt = self.capture()
                with self.assertRaisesRegex(ValueError, "synthetic record"):
                    self.inspect(receipt)


if __name__ == "__main__":
    unittest.main(verbosity=2)
