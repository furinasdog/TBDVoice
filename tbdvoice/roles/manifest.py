"""The shared v2 JSON role manifest, independent of the CLI's runtime state."""

import json
from pathlib import Path

MANIFEST = "role.json"
MAX_MANIFEST_BYTES = 1024**2
LEGACY_KEYS = {
    "prompt_template": "promptTemplate",
    "prompt_parameters": "parameters",
    "prompt_overrides": "promptOverrides",
    "tts_model": "ttsModel",
    "voice_state": "voiceState",
    "idle_video": "idleVideo",
    "voice_revision": "voiceRevision",
}


def _unique_object(pairs: list[tuple[str, object]]) -> dict:
    result = {}
    names = set()
    for key, value in pairs:
        if key.casefold() in names:
            raise ValueError(f"角色 JSON 包含重复字段：{key}")
        names.add(key.casefold())
        result[key] = value
    return result


def parse_manifest(text: str) -> dict:
    values = json.loads(text, object_pairs_hook=_unique_object)
    if not isinstance(values, dict):
        raise ValueError("role.json 须为 JSON 对象。")  # noqa: TRY004 - Invalid configuration data.
    if type(values.get("formatVersion")) is not int or values["formatVersion"] != 2:
        raise ValueError("role.json 的 formatVersion 必须是 2。")
    if old := LEGACY_KEYS.keys() & values.keys():
        raise ValueError(
            f"role.json 请使用 v2 字段名：{', '.join(LEGACY_KEYS[key] for key in sorted(old))}"
        )
    return values


def read_manifest(path: Path) -> dict:
    if path.name != MANIFEST:
        raise ValueError("角色配置统一使用 role.json。")
    if path.stat().st_size > MAX_MANIFEST_BYTES:
        raise ValueError("角色清单不能超过 1 MiB。")
    return parse_manifest(path.read_text(encoding="utf-8-sig"))


def manifest_text(values: dict) -> str:
    return json.dumps(values, ensure_ascii=False, indent=2, allow_nan=False) + "\n"
