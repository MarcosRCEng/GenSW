import contextlib
import hashlib
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import backup
import pull


CONFIG = {"sourceAlias": "gensw-pull-test", "environment": "synthetic"}
BACKUP_ID = "gensw-578-20261203"
TICK = "2026-12-03T21:30:00+00:00"


def framed(*messages):
    stream = io.BytesIO()
    for message in messages:
        if isinstance(message, bytes):
            stream.write(message)
        else:
            pull.send_frame(stream, message)
    stream.seek(0)
    return stream


def prior_receipt():
    return {"task": backup.TASK, **CONFIG, "ok": True, "found": False, "backupId": BACKUP_ID}


def receive_request(payload):
    return {"kind": "receive", "backupId": BACKUP_ID,
            "sha256": hashlib.sha256(payload).hexdigest(), "bytes": len(payload)}


def verified_receipt(payload):
    request = receive_request(payload)
    return {**prior_receipt(), "found": True, "ciphertextSha256": request["sha256"],
            "bytes": len(payload), "capturedAtUtc": TICK, "captureCompletedAtUtc": TICK,
            "verifiedAtUtc": TICK, "packageIntegrityVerified": True,
            "transportIntegrity": True, "decryptionVerified": True}


class PullTests(unittest.TestCase):
    def test_receive_consumes_only_one_ciphertext_and_checks_final_receipt(self):
        payload = backup.AGE_HEADER + b"\xffopaque ciphertext\n"
        response = verified_receipt(payload)
        inbound = framed({"kind": "lookup", "backupId": BACKUP_ID}, receive_request(payload),
                         payload, {"kind": "complete", "receipt": response})
        outbound = io.BytesIO()

        def receive(root, scratch, identity, previous, checksum, byte_count, stream, **options):
            self.assertEqual(previous, prior_receipt())
            self.assertFalse(options["expect_eof"])
            self.assertEqual(checksum, response["ciphertextSha256"])
            self.assertEqual(stream.read(byte_count), payload)
            return response

        with patch.object(backup, "lookup", return_value=prior_receipt()), \
                patch.object(backup, "receive_payload", side_effect=receive):
            self.assertEqual(pull.receive_session(inbound, outbound, CONFIG, None, None, None, "age"), response)
        outbound.seek(0)
        self.assertEqual(pull.read_frame(outbound), prior_receipt())
        self.assertEqual(pull.read_frame(outbound), response)

    def test_missing_or_changed_confirmation_is_a_failure(self):
        receipt = verified_receipt(b"already verified")
        changed = {**receipt, "capturedAtUtc": "2026-12-02T21:30:00+00:00"}
        for suffix in [(), ({"kind": "complete", "receipt": changed},)]:
            with self.subTest(suffix=suffix), patch.object(backup, "lookup", return_value=receipt):
                inbound = framed({"kind": "lookup", "backupId": BACKUP_ID}, *suffix)
                with self.assertRaises(backup.Rejected):
                    pull.receive_session(inbound, io.BytesIO(), CONFIG, None, None, None, "age")

    def test_existing_set_can_be_acknowledged_without_receiving_again(self):
        receipt = verified_receipt(b"already verified")
        inbound = framed({"kind": "lookup", "backupId": BACKUP_ID},
                         {"kind": "complete", "receipt": {**receipt, "reused": True}})
        with patch.object(backup, "lookup", return_value=receipt), \
                patch.object(backup, "receive_payload") as publish:
            self.assertEqual(pull.receive_session(inbound, io.BytesIO(), CONFIG, None, None, None, "age"), receipt)
            publish.assert_not_called()

    def test_invalid_transfer_preserves_prior_sets_and_publishes_nothing(self):
        with tempfile.TemporaryDirectory() as area:
            root = Path(area)
            old = root / "gensw-578-20261202"
            old.mkdir()
            evidence = old / "bundle.age"
            evidence.write_bytes(b"prior validated ciphertext")
            for payload, expected in [(b"short", "0" * 64), (b"123456", "1" * 64)]:
                with self.subTest(payload=payload), self.assertRaises(backup.Rejected):
                    backup.receive_payload(root, root, None, prior_receipt(), expected,
                                           6, io.BytesIO(payload), expect_eof=False)
            self.assertEqual(evidence.read_bytes(), b"prior validated ciphertext")
            self.assertEqual(list(root.iterdir()), [old])

    def test_valid_transfer_checks_bundle_before_publishing(self):
        payload = backup.AGE_HEADER + b"example payload"
        received = verified_receipt(payload)
        manifest = {**CONFIG, "backupId": BACKUP_ID, "capturedAtUtc": TICK, "captureCompletedAtUtc": TICK}
        following_frame = b"next frame is preserved"

        @contextlib.contextmanager
        def verify(file, identity, scratch, expected, **options):
            self.assertEqual(hashlib.sha256(file.read_bytes()).hexdigest(), expected)
            self.assertEqual(file.read_bytes(), payload)
            yield None, manifest

        with tempfile.TemporaryDirectory() as area:
            root = Path(area)
            channel = io.BytesIO(payload + following_frame)
            with patch.object(backup, "verified_bundle", verify), patch.object(backup, "timestamp", return_value=TICK):
                confirmed = backup.receive_payload(
                    root, root, None, prior_receipt(), received["ciphertextSha256"], len(payload),
                    channel, expect_eof=False, publish=lambda incoming, final: incoming.rename(final))
            self.assertEqual(confirmed, received)
            self.assertEqual(channel.read(), following_frame)
            self.assertEqual((root / BACKUP_ID / "bundle.age").read_bytes(), payload)

    def test_oversized_or_unterminated_frame_is_rejected(self):
        for payload in [b"{}", b"x" * pull.FRAME_LIMIT + b"\n"]:
            with self.subTest(payload=payload[:12]), self.assertRaises(backup.Rejected):
                pull.read_frame(io.BytesIO(payload))

    def test_source_report_only_surfaces_sanitized_reasons(self):
        for reason, expected in [("write_sessions_present", "source_write_sessions_present"),
                                 ("unexpected private detail", "backup_source_failed")]:
            with self.subTest(reason=reason), self.assertRaisesRegex(backup.Rejected, f"^{expected}$"):
                pull.read_source_frame(framed({"kind": "failed", "reason": reason}))

    def test_legacy_image_size_exception_is_bound_to_the_verified_file(self):
        binding = "00000000-0000-0000-0000-000000000001"
        volume = "00000000-0000-0000-0000-000000000002"
        name = "gensw582_00000000000000000000000000000001"
        original, thumbnail = "a" * 32 + ".png", "b" * 32 + ".png"
        png = backup.PNG_HEADER + b"stored bytes"
        image = {"id": binding, "mime": "image/png", "original": original, "thumbnail": thumbnail,
                 "originalBytes": len(png) + 1}
        account = {"bindingId": binding, "volumeId": volume, "reference": name, "database": {"images": [image]}}

        with tempfile.TemporaryDirectory() as area:
            root = Path(area)
            volume_path = root / name
            volume_path.mkdir()
            (volume_path / backup.VOLUME_MARKER).write_text(volume, encoding="utf-8")
            (volume_path / original).write_bytes(png)
            (volume_path / thumbnail).write_bytes(backup.PNG_HEADER)
            with self.assertRaisesRegex(backup.Rejected, "^image_length_mismatch$"):
                backup.capture_volume(account, root, root / "unreviewed")
            evidence = {binding: {original: {"declaredBytes": image["originalBytes"],
                                             "sha256": hashlib.sha256(png).hexdigest()}}}
            backup.capture_volume(account, root, root / "reviewed", evidence)
            self.assertEqual(image["archivedOriginalBytes"], len(png))
            (volume_path / original).write_bytes(backup.PNG_HEADER + b"changed byte")
            with self.assertRaisesRegex(backup.Rejected, "^image_length_mismatch$"):
                backup.capture_volume(account, root, root / "changed", evidence)

    def test_current_image_size_includes_both_derivatives(self):
        binding = "00000000-0000-0000-0000-000000000001"
        volume = "00000000-0000-0000-0000-000000000002"
        name = "gensw582_00000000000000000000000000000001"
        original, thumbnail = "a" * 32 + ".png", "b" * 32 + ".png"
        original_bytes = backup.PNG_HEADER + b"original bytes"
        thumbnail_bytes = backup.PNG_HEADER + b"thumbnail bytes"
        image = {"id": binding, "mime": "image/png", "original": original, "thumbnail": thumbnail,
                 "originalBytes": len(original_bytes) + len(thumbnail_bytes)}
        account = {"bindingId": binding, "volumeId": volume, "reference": name, "database": {"images": [image]}}

        with tempfile.TemporaryDirectory() as area:
            root = Path(area)
            volume_path = root / name
            volume_path.mkdir()
            (volume_path / backup.VOLUME_MARKER).write_text(volume, encoding="utf-8")
            (volume_path / original).write_bytes(original_bytes)
            (volume_path / thumbnail).write_bytes(thumbnail_bytes)
            backup.capture_volume(account, root, root / "captured")
            self.assertEqual(image["archivedOriginalBytes"], len(original_bytes))
            (volume_path / thumbnail).write_bytes(thumbnail_bytes + b"x")
            with self.assertRaisesRegex(backup.Rejected, "^image_length_mismatch$"):
                backup.capture_volume(account, root, root / "changed")


if __name__ == "__main__":
    unittest.main()
