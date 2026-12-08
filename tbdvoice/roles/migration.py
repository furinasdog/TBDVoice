"""One-time conversion of legacy input; normal role I/O uses JSON only."""

import tomllib
from pathlib import Path
from tempfile import NamedTemporaryFile

from .manifest import (
    LEGACY_KEYS,
    MANIFEST,
    MAX_MANIFEST_BYTES,
    manifest_text,
    parse_manifest,
)


def convert_legacy(values: dict, fallback_id: str | None = None) -> dict:
    from .library import _slug

    result = {LEGACY_KEYS.get(key, key): value for key, value in values.items()}
    result["formatVersion"] = 2
    result.setdefault("id", _slug(fallback_id or str(result.get("name", ""))))
    # Explicit null retains a legacy literal prompt; v2 defaults to template support.
    result.setdefault("promptTemplate", None)
    return result


def parse_legacy(text: str) -> dict:
    return convert_legacy(tomllib.loads(text))


def migrate_directory(directory: Path) -> bool:
    from .library import _is_link, _local_file, _package_config

    if _is_link(directory):
        raise ValueError(f"角色目录不能是链接：{directory}")
    legacy = directory / "role.toml"
    if not legacy.exists():
        return False
    if _is_link(legacy) or legacy.stat().st_size > MAX_MANIFEST_BYTES:
        raise ValueError("旧角色清单不能是链接或超过 1 MiB。")
    original = legacy.read_bytes()
    values = convert_legacy(tomllib.loads(original.decode("utf-8-sig")), directory.name)
    target = directory / MANIFEST
    previous = None
    if target.exists():
        if _is_link(target) or target.stat().st_size > MAX_MANIFEST_BYTES:
            raise ValueError("角色清单不能是链接或超过 1 MiB。")
        previous = target.read_bytes()
        # Existing JSON is authoritative. Fill missing CLI extensions without replacing edits.
        current = parse_manifest(previous.decode("utf-8-sig"))
        current.setdefault("promptTemplate", "jinja2")
        values.update(current)
    package = _package_config(values, directory.name)
    _local_file(directory, package.prompt)
    backup_dir = directory / ".role-migration"
    if _is_link(backup_dir):
        raise ValueError("角色迁移备份目录不能是链接。")
    backup_dir.mkdir(exist_ok=True)
    _backup(backup_dir / "role.toml.bak", original)
    if previous is not None:
        _backup(backup_dir / "role.json.bak", previous)
    with NamedTemporaryFile(
        "w", encoding="utf-8", dir=directory, suffix=".tmp", delete=False
    ) as stream:
        temporary = Path(stream.name)
        stream.write(manifest_text(values))
    try:
        temporary.replace(target)
        # Remove only the exact legacy input that was backed up.
        if legacy.read_bytes() != original:
            raise ValueError("旧角色文件在迁移期间发生变化，已保留原文件。")
        legacy.unlink()
    finally:
        temporary.unlink(missing_ok=True)
    return True


def _backup(path: Path, data: bytes) -> None:
    if path.exists():
        if path.read_bytes() != data:
            raise ValueError(f"已有不同的迁移备份，未覆盖：{path}")
    else:
        with path.open("xb") as stream:
            stream.write(data)
