"""Check the exact Git index for credentials and non-source release artifacts."""

import re
import subprocess
import sys
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
PRIVATE_DIRS = {
    ".conda",
    ".venv",
    ".tbdvoice",
    ".codex",
    ".agents",
    ".aws",
    ".ssh",
    ".work",
    "artifacts",
    ".role-migration",
    "__pycache__",
    "bin",
    "obj",
}
PRIVATE_NAMES = {
    "key.txt",
    "credentials.dat",
    "settings.json",
    "voices.json",
    "recent.json",
}
BINARY_SUFFIXES = {
    ".wav",
    ".mp3",
    ".flac",
    ".m4a",
    ".ogg",
    ".pcm",
    ".mp4",
    ".zip",
    ".exe",
    ".dll",
    ".lib",
    ".pfx",
    ".pem",
    ".key",
    ".bak",
}
PATTERNS = {
    "API key": re.compile(rb"\bsk-[A-Za-z0-9]{24,}\b"),
    "GitHub token": re.compile(
        rb"\b(?:gh[pousr]_[A-Za-z0-9]{24,}|github_pat_[A-Za-z0-9_]{24,})\b"
    ),
    "AWS access key": re.compile(rb"\b(?:AKIA|ASIA)[A-Z0-9]{16}\b"),
    "private key": re.compile(
        rb"-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----"
    ),
}


def main() -> int:
    staged = subprocess.check_output(["git", "ls-files", "--stage", "-z"], cwd=ROOT)
    errors = []
    total = 0
    files = []
    for entry in staged.split(b"\0"):
        if not entry:
            continue
        metadata, raw_path = entry.split(b"\t", 1)
        mode, object_id, stage = metadata.split()
        path = raw_path.decode("utf-8")
        relative = PurePosixPath(path)
        files.append(path)
        if stage != b"0" or mode not in {b"100644", b"100755"}:
            errors.append((path, "unsupported file mode or unresolved index"))
            continue
        if (
            PRIVATE_DIRS.intersection(relative.parts)
            or relative.name.casefold() in PRIVATE_NAMES
        ):
            errors.append((path, "private or generated path"))
        if relative.suffix.casefold() in BINARY_SUFFIXES:
            errors.append((path, "binary, recording or local backup"))
        if relative.suffix == ".onnx" and relative.parts[:3] != (
            "tbdvoicegui",
            "tests",
            "fixtures",
        ):
            errors.append((path, "model weights"))
        data = subprocess.check_output(
            ["git", "cat-file", "blob", object_id.decode("ascii")], cwd=ROOT
        )
        total += len(data)
        if len(data) > 10 * 1024 * 1024:
            errors.append((path, "source file exceeds 10 MiB"))
        for label, pattern in PATTERNS.items():
            if pattern.search(data):
                errors.append((path, label))
    if not files:
        errors.append(("<index>", "no source files"))
    if errors:
        for path, reason in errors:
            print(f"FAIL {path}: {reason}", file=sys.stderr)
        return 1
    print(
        f"PASS {len(files)} indexed source files, {total:,} bytes; no known credential patterns or private artifacts"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
