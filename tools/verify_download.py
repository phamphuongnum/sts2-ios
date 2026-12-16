"""Verify a downloaded build asset against an expected checksum.

Usage:
    python3 tools/verify_download.py FILE --sha256 HEX
    python3 tools/verify_download.py FILE --manifest tools/build_manifest.json --component pck

Exit codes: 0 = PASS, 1 = FAIL (mismatch/missing file), 2 = UNVERIFIED
(no trusted expected hash recorded). UNVERIFIED is not a pass: callers
must surface it. Never record a hash computed from an unverified
download as the expected value; bootstrap by verifying the asset
out-of-band first (see build_manifest.json).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify(path: Path, expected: str | None) -> tuple[str, str]:
    """Return (status, message): PASS, FAIL or UNVERIFIED."""
    if not path.is_file():
        return "FAIL", f"{path} does not exist"
    if path.stat().st_size == 0:
        return "FAIL", f"{path} is empty"
    if not expected:
        return "UNVERIFIED", f"{path}: no trusted expected SHA-256 recorded; integrity not verified"
    actual = sha256_of(path)
    if actual.lower() != expected.lower():
        return "FAIL", f"{path}: SHA-256 mismatch (expected {expected.lower()}, got {actual})"
    return "PASS", f"{path}: SHA-256 OK"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("file", type=Path)
    parser.add_argument("--sha256", help="expected SHA-256 hex digest")
    parser.add_argument("--manifest", type=Path, help="build_manifest.json to read the expected hash from")
    parser.add_argument("--component", help="component name in the manifest (pck/frameworks/spine)")
    options = parser.parse_args()

    expected = options.sha256
    if options.manifest and options.component:
        manifest = json.loads(options.manifest.read_text(encoding="utf-8"))
        expected = manifest["components"][options.component].get("sha256")

    status, message = verify(options.file, expected)
    print(f"{status}: {message}")
    return {"PASS": 0, "FAIL": 1, "UNVERIFIED": 2}[status]


if __name__ == "__main__":
    sys.exit(main())
