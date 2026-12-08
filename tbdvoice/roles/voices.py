"""Local records for cloud voices, kept outside portable role packages."""

import json
import os
from dataclasses import dataclass
from pathlib import Path
from tempfile import NamedTemporaryFile
from typing import BinaryIO

from .library import DEFAULT_ROLE_ID

DEFAULT_VOICE_STATE = Path(".tbdvoice/voice.json")


# Keep the voice ID, its synthesis model and its registration status together.
@dataclass(frozen=True, slots=True)
class VoiceRecord:
    model: str
    voice: str
    pending: bool = False


def _read_data(path: Path) -> dict:
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        return {}
    except ValueError as error:
        raise ValueError(f"音色配置无效，请检查 {path}。") from error
    if not isinstance(data, dict):
        raise TypeError(f"音色配置须为 JSON 对象：{path}")
    return data


def _role_records(path: Path, data: dict) -> dict:
    if "roles" in data:
        roles = data["roles"]
        if not isinstance(roles, dict):
            raise TypeError(f"音色配置中的 roles 须为 JSON 对象：{path}")
        return roles

    # Read configurations saved before the role registry was introduced.
    roles = {
        old.stem.casefold(): _read_data(old)
        for old in sorted((path.parent / "voices").glob("*.json"))
        if old.is_file()
    }
    if data:
        roles[DEFAULT_ROLE_ID] = data
    return roles


def _read_voice_records(
    path: Path, data: object
) -> tuple[str | None, dict[str, VoiceRecord]]:
    if not isinstance(data, dict):
        raise TypeError(f"角色音色配置须为 JSON 对象：{path}")
    if not data:
        return None, {}
    if "voices" not in data:
        record = _read_voice_record(path, data.get("model"), data)
        return record.model, {record.model: record}

    voices = data["voices"]
    if not isinstance(voices, dict):
        raise TypeError(f"音色配置中的 voices 须为 JSON 对象：{path}")
    records = {
        model: _read_voice_record(path, model, record)
        for model, record in voices.items()
    }
    default_model = data.get("default_model")
    if not isinstance(default_model, str) or default_model not in records:
        raise ValueError(f"音色配置中的 default_model 须对应已有音色：{path}")
    return default_model, records


def _read_voice_record(path: Path, model: object, data: object) -> VoiceRecord:
    if not isinstance(data, dict):
        raise TypeError(f"音色记录须为 JSON 对象：{path}")
    voice = data.get("voice")
    pending = data.get("pending", False)
    if not isinstance(model, str) or not model.strip():
        raise ValueError(f"音色配置缺少合成模型：{path}")
    if not isinstance(voice, str) or not voice.strip():
        raise ValueError(f"音色配置缺少音色 ID：{path}")
    if not isinstance(pending, bool):
        raise TypeError(f"音色配置中的 pending 须为布尔值：{path}")
    return VoiceRecord(model, voice, pending)


def read_voice_state(
    path: Path, model: str | None = None, *, role_id: str | None = None
) -> VoiceRecord | None:
    data = _read_data(path)
    if role_id is not None:
        data = _role_records(path, data).get(role_id.casefold(), {})
    default_model, records = _read_voice_records(path, data)
    selected = model or default_model
    return records.get(selected) if selected is not None else None


def save_voice_state(
    path: Path, record: VoiceRecord, *, role_id: str | None = None
) -> None:
    """Update one model atomically while holding the registry's lock."""
    data = _read_data(path)
    role_key = role_id.casefold() if role_id is not None else None
    roles = _role_records(path, data) if role_key is not None else {}
    if role_key is not None:
        data = roles.get(role_key, {})
    default_model, records = _read_voice_records(path, data)
    records[record.model] = record
    voices = {}
    for model, current in records.items():
        saved: dict[str, str | bool] = {"voice": current.voice}
        if current.pending:
            saved["pending"] = True
        voices[model] = saved
    data = {"default_model": default_model or record.model, "voices": voices}
    if role_key is not None:
        roles[role_key] = data
        data = {"roles": roles}
    path.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(
        mode="w", encoding="utf-8", dir=path.parent, delete=False
    ) as file:
        temporary = Path(file.name)
        json.dump(data, file, indent=2, ensure_ascii=False)
        file.write("\n")
    try:
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)


class VoiceRegistrationLock:
    """Serialize updates to one voice configuration file."""

    def __init__(self, state_path: Path) -> None:
        self.path = state_path.with_name(f"{state_path.name}.lock")
        self._file: BinaryIO | None = None

    def __enter__(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        file = self.path.open("a+b")
        try:
            file.seek(0)
            if os.name == "nt":
                import msvcrt

                msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl

                fcntl.flock(file.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            file.close()
            raise RuntimeError(f"另一个进程正在处理此音色：{self.path}") from error
        self._file = file

    def __exit__(self, *_: object) -> None:
        if self._file is not None:
            self._file.close()
