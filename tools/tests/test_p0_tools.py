"""Unit tests for tools/verify_download.py and tools/validate_ipa.py.

Run: python3 -m unittest discover -s tools/tests -v
Fixtures are tiny synthetic files; no game assets.
"""

import hashlib
import io
import json
import plistlib
import struct
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import validate_ipa  # noqa: E402
import verify_download  # noqa: E402

MANIFEST = {
    "game_version": "v0.113.1",
    "expected_ipa": {
        "app": "Payload/sts2.app",
        "executable": "Payload/sts2.app/sts2",
        "required_files": [
            "Payload/sts2.app/Info.plist",
            "Payload/sts2.app/release_info.json",
            "Payload/sts2.app/sts2.pck",
            "Payload/sts2.app/Watcher.pck",
            "Payload/sts2.app/RegentArt.pck",
            "Payload/sts2.app/RegentFemArt.pck",
        ],
        "required_frameworks": [
            "fmod.ios.template_release.framework",
            "libspine_godot.ios.template_release.framework",
        ],
        "allowed_plugins": [],
    },
}


def macho_arm64() -> bytes:
    return struct.pack("<II", validate_ipa.MH_MAGIC_64, validate_ipa.CPU_TYPE_ARM64) + b"\0" * 64


def make_ipa(path: Path, omit=(), version="v0.113.1", extra_plugin=False, bundle_id="app.example.id"):
    app = "Payload/sts2.app"
    entries = {
        f"{app}/sts2": macho_arm64(),
        f"{app}/Info.plist": plistlib.dumps(
            {"CFBundleIdentifier": bundle_id, "MinimumOSVersion": "14.0"}
        ),
        f"{app}/release_info.json": json.dumps({"version": version}).encode(),
        f"{app}/sts2.pck": b"GDPC",
        f"{app}/Watcher.pck": b"GDPC",
        f"{app}/RegentArt.pck": b"GDPC",
        f"{app}/RegentFemArt.pck": b"GDPC",
        f"{app}/Frameworks/fmod.ios.template_release.framework/fmod.ios.template_release": macho_arm64(),
        f"{app}/Frameworks/libspine_godot.ios.template_release.framework/libspine_godot.ios.template_release": macho_arm64(),
    }
    if extra_plugin:
        entries[f"{app}/PlugIns/Surprise.appex/Surprise"] = macho_arm64()
    with zipfile.ZipFile(path, "w") as archive:
        for name, data in entries.items():
            if name not in omit:
                archive.writestr(name, data)
    return path


class VerifyDownloadTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.file = Path(self.dir.name) / "asset.zip"
        self.file.write_bytes(b"payload")

    def tearDown(self):
        self.dir.cleanup()

    def test_pass_on_matching_hash(self):
        expected = hashlib.sha256(b"payload").hexdigest()
        status, _ = verify_download.verify(self.file, expected)
        self.assertEqual(status, "PASS")

    def test_fail_on_mismatch(self):
        status, message = verify_download.verify(self.file, "0" * 64)
        self.assertEqual(status, "FAIL")
        self.assertIn("mismatch", message)

    def test_unverified_without_expected_hash(self):
        status, _ = verify_download.verify(self.file, None)
        self.assertEqual(status, "UNVERIFIED")

    def test_fail_on_missing_file(self):
        status, _ = verify_download.verify(Path(self.dir.name) / "nope.zip", "0" * 64)
        self.assertEqual(status, "FAIL")


class ValidateIpaTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.ipa = Path(self.dir.name) / "sts2-unsigned.ipa"

    def tearDown(self):
        self.dir.cleanup()

    def test_pass_on_complete_ipa(self):
        make_ipa(self.ipa)
        status, problems = validate_ipa.validate(self.ipa, MANIFEST, "app.example.id")
        self.assertEqual((status, problems), ("PASS", []))

    def test_fail_on_missing_file(self):
        make_ipa(self.ipa, omit={"Payload/sts2.app/sts2.pck"})
        status, problems = validate_ipa.validate(self.ipa, MANIFEST, None)
        self.assertEqual(status, "FAIL")
        self.assertTrue(any("sts2.pck" in p for p in problems))

    def test_fail_on_wrong_version(self):
        make_ipa(self.ipa, version="v0.111.1")
        status, problems = validate_ipa.validate(self.ipa, MANIFEST, None)
        self.assertEqual(status, "FAIL")
        self.assertTrue(any("version" in p for p in problems))

    def test_fail_on_missing_framework(self):
        make_ipa(self.ipa, omit={
            "Payload/sts2.app/Frameworks/libspine_godot.ios.template_release.framework/libspine_godot.ios.template_release"
        })
        status, problems = validate_ipa.validate(self.ipa, MANIFEST, None)
        self.assertEqual(status, "FAIL")
        self.assertTrue(any("framework" in p for p in problems))

    def test_fail_on_unexpected_plugin(self):
        make_ipa(self.ipa, extra_plugin=True)
        status, problems = validate_ipa.validate(self.ipa, MANIFEST, None)
        self.assertEqual(status, "FAIL")
        self.assertTrue(any("plugin" in p for p in problems))

    def test_fail_on_bundle_id_mismatch(self):
        make_ipa(self.ipa, bundle_id="app.other.id")
        status, _ = validate_ipa.validate(self.ipa, MANIFEST, "app.example.id")
        self.assertEqual(status, "FAIL")

    def test_unverified_without_manifest(self):
        make_ipa(self.ipa)
        status, _ = validate_ipa.validate(self.ipa, None, None)
        self.assertEqual(status, "UNVERIFIED")


if __name__ == "__main__":
    unittest.main()
