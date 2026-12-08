"""Manage editable role folders and exchange their assets as ZIP packages."""

import os
import shutil
import stat
import unicodedata
from pathlib import Path, PurePosixPath
from tempfile import TemporaryDirectory
from typing import NamedTuple
from zipfile import ZIP_DEFLATED, BadZipFile, ZipFile, ZipInfo

from . import load_role
from .manifest import MANIFEST, manifest_text, parse_manifest, read_manifest
from .migration import migrate_directory, parse_legacy
from .prompting import read_prompt_overrides, read_prompt_template

DEFAULT_ROLE_ID = "bronya"
DEFAULT_ROLES_DIR = Path("roles")
REFERENCE_AUDIO_SUFFIXES = frozenset(
    {
        ".aac",
        ".aif",
        ".aiff",
        ".alac",
        ".amr",
        ".ape",
        ".flac",
        ".m4a",
        ".mka",
        ".mp3",
        ".mp4",
        ".oga",
        ".ogg",
        ".opus",
        ".wav",
        ".webm",
        ".wma",
    }
)
_MANIFEST = MANIFEST
_REFERENCES = "references"
_MAX_MANIFEST_BYTES = 1024**2
_MAX_ARCHIVE_BYTES = 1024**3
_MAX_ARCHIVE_MEMBERS = 4096
_WINDOWS_DEVICES = {
    "aux",
    "con",
    "nul",
    "prn",
    "conin$",
    "conout$",
    *(f"{prefix}{digit}" for prefix in ("com", "lpt") for digit in "123456789"),
}


class _PackageConfig(NamedTuple):
    role_id: str
    name: str
    prompt: tuple[str, ...]
    hotwords: list[str]
    tts_model: str | None
    prompt_template: str | None
    prompt_parameters: dict[str, str]
    prompt_overrides: dict[str, str]
    metadata: dict | None = None


def bundled_role_path() -> Path:
    return Path(__file__).resolve().parent / DEFAULT_ROLE_ID / _MANIFEST


class RoleLibrary:
    """Find, create, import, and export roles from the project role directory."""

    def __init__(self, root: Path = DEFAULT_ROLES_DIR) -> None:
        if _is_link(root):
            raise ValueError(f"角色目录不能是链接：{root}")
        self.root = root.resolve()
        self._install_default()

    def _install_default(self) -> None:
        self.root.mkdir(parents=True, exist_ok=True)
        if self._has_role(DEFAULT_ROLE_ID):
            return
        with TemporaryDirectory(prefix=".role-", dir=self.root) as temporary:
            staged = Path(temporary) / DEFAULT_ROLE_ID
            shutil.copytree(
                bundled_role_path().parent,
                staged,
                ignore=shutil.ignore_patterns(".role-migration"),
            )
            (staged / _REFERENCES).mkdir(exist_ok=True)
            try:
                self._publish(staged, self.root / DEFAULT_ROLE_ID)
            except (OSError, ValueError):
                # Another instance may have installed the role while copying.
                if not self._has_role(DEFAULT_ROLE_ID):
                    raise

    def _has_role(self, role_id: str) -> bool:
        return any(
            _name_key(path.name) == _name_key(role_id) for path in self.root.iterdir()
        )

    def list_entries(self) -> list[tuple[str, str]]:
        return [(role_id, _read_name(path)) for role_id, path in self._entries()]

    def resolve(self, selector: str) -> Path:
        key = _name_key(selector.strip())
        entries = self._entries()
        for role_id, path in entries:
            if _name_key(role_id) == key:
                return _validate_role_paths(path)
        matches = [path for _, path in entries if _name_key(_read_name(path)) == key]
        if len(matches) == 1:
            return _validate_role_paths(matches[0])
        if matches:
            raise ValueError(f"多个角色使用名称 {selector}，请改用角色 ID。")
        raise ValueError(f"找不到角色 {selector}。请使用 tbdvoice role list 查看角色。")

    def create(self, name: str) -> Path:
        name = _display_name(name)
        package = _PackageConfig(
            role_id=_slug(name),
            name=name,
            prompt=("prompt.md",),
            hotwords=[],
            tts_model=None,
            prompt_template="jinja2",
            prompt_parameters={},
            prompt_overrides={},
        )
        destination = self._available_path(package.role_id)
        with TemporaryDirectory(prefix=".role-", dir=self.root) as temporary:
            staged = Path(temporary) / "role"
            (staged / _REFERENCES).mkdir(parents=True)
            _write_manifest(staged, package)
            (staged / "prompt.md").write_text(
                f"# {name}\n\n你是{name}。\n",
                encoding="utf-8",
            )
            self._publish(staged, destination)
        return destination

    def import_archive(self, archive: Path) -> Path:
        try:
            with ZipFile(archive) as source:
                return self._import_package(source)
        except (BadZipFile, NotImplementedError, RuntimeError) as error:
            raise ValueError(f"无法读取角色 ZIP：{archive}") from error

    def export_archive(self, selector: str, output: Path) -> Path:
        config = self.resolve(selector)
        directory = config.parent
        package = _package_config(_read_config(config), directory.name)
        assets = [
            _local_file(directory, parts)
            for parts in _portable_assets(package)
            if parts != ("CREDITS.md",) or directory.joinpath(*parts).is_file()
        ]
        references = reference_files(directory)
        output = output.absolute()
        if output.suffix.casefold() != ".zip":
            raise ValueError("角色包的输出文件扩展名须为 .zip。")
        output.parent.mkdir(parents=True, exist_ok=True)
        try:
            destination = output.open("xb")
        except FileExistsError as error:
            raise ValueError(f"输出文件已存在：{output}") from error

        try:
            with destination, ZipFile(destination, "w", ZIP_DEFLATED) as archive:
                archive.writestr(_MANIFEST, _manifest_text(package))
                for asset in assets:
                    archive.write(asset, asset.relative_to(directory).as_posix())
                archive.writestr(f"{_REFERENCES}/", b"")
                for reference in references:
                    if reference not in assets:
                        archive.write(
                            reference, reference.relative_to(directory).as_posix()
                        )
        except BaseException:
            output.unlink(missing_ok=True)
            raise
        return output

    def _entries(self) -> list[tuple[str, Path]]:
        entries = []
        for directory in sorted(
            self.root.iterdir(), key=lambda item: _name_key(item.name)
        ):
            if directory.is_dir() and not directory.name.startswith("."):
                migrate_directory(directory)
            config = directory / _MANIFEST
            if directory.name.startswith("."):
                continue
            if directory.is_dir() and not _is_link(directory) and config.is_file():
                entries.append((directory.name, config))
        return entries

    def _available_path(self, role_id: str) -> Path:
        if self._has_role(role_id):
            raise ValueError(f"角色 ID {role_id} 已存在。")
        return self.root / role_id

    def _publish(self, staged: Path, destination: Path) -> None:
        if (
            not staged.resolve().is_relative_to(self.root)
            or destination.resolve().parent != self.root
        ):
            raise ValueError("角色目录超出项目角色库。")
        self._available_path(destination.name)
        staged.rename(destination)

    def _import_package(self, source: ZipFile) -> Path:
        members = _archive_files(source)
        manifests = [
            parts for parts in members if parts[-1] in {_MANIFEST, "role.toml"}
        ]
        roots = {parts[:-1] for parts in manifests}
        if len(roots) != 1 or len(next(iter(roots))) > 1:
            raise ValueError("角色 ZIP 须包含一个角色的 role.json。")
        prefix = next(iter(roots))
        members = {
            parts[len(prefix) :]: item
            for parts, item in members.items()
            if parts[: len(prefix)] == prefix
        }
        config_file = members.get((_MANIFEST,)) or members[("role.toml",)]
        if config_file.file_size > _MAX_MANIFEST_BYTES:
            raise ValueError("角色 ZIP 中的 role.json 过大。")
        text = source.read(config_file).decode("utf-8-sig")
        if (_MANIFEST,) in members:
            values = parse_manifest(text)
            if ("role.toml",) in members:
                old = members[("role.toml",)]
                if old.file_size > _MAX_MANIFEST_BYTES:
                    raise ValueError("旧角色清单过大。")
                current = {**values}
                current.setdefault("promptTemplate", "jinja2")
                values = {
                    **parse_legacy(source.read(old).decode("utf-8-sig")),
                    **current,
                }
        else:
            values = parse_legacy(text)
        return self._import_values(source, members, values)

    def _import_values(self, source: ZipFile, members: dict, values: dict) -> Path:
        package = _package_config(values)
        if package.prompt not in members:
            raise ValueError(f"角色 ZIP 缺少提示词文件：{'/'.join(package.prompt)}")
        destination = self._available_path(package.role_id)
        with TemporaryDirectory(prefix=".role-", dir=self.root) as temporary:
            staged = Path(temporary) / "role"
            (staged / _REFERENCES).mkdir(parents=True)
            _write_manifest(staged, package)
            for parts, item in members.items():
                assets = _portable_assets(package)
                if parts not in assets and not _is_reference(parts):
                    continue
                target = staged.joinpath(*parts)
                target.parent.mkdir(parents=True, exist_ok=True)
                with source.open(item) as stream, target.open("xb") as saved:
                    shutil.copyfileobj(stream, saved, length=1024 * 1024)
            _validate_role_paths(staged / _MANIFEST)
            self._publish(staged, destination)
        return destination


def _name_key(text: str) -> str:
    return unicodedata.normalize("NFKC", text).casefold()


def _display_name(value: object) -> str:
    if not isinstance(value, str) or not value.strip() or not value.isprintable():
        raise ValueError("角色名须为非空的可打印文本。")
    return value.strip()


def _slug(name: str) -> str:
    slug = "".join(char if char.isalnum() else " " for char in _name_key(name))
    role_id = "-".join(slug.split())[:60].rstrip("-") or "role"
    return f"role-{role_id}" if role_id in _WINDOWS_DEVICES else role_id


def _package_config(values: dict, fallback_id: str | None = None) -> _PackageConfig:
    if type(values.get("formatVersion")) is not int or values["formatVersion"] != 2:
        raise ValueError("角色清单的 formatVersion 必须是 2。")
    name = _display_name(values.get("name"))
    role_id = values["id"] if isinstance(values.get("id"), str) else None
    if "id" in values:
        if (
            not role_id
            or len(role_id) > 64
            or not all(char.isalnum() or char in "-_" for char in role_id)
            or not role_id[0].isalnum()
            or role_id in _WINDOWS_DEVICES
        ):
            raise ValueError(
                "角色 ID 须由字母、数字、连字符或下划线组成，并以字母或数字开头。"
            )
    else:
        role_id = _slug(fallback_id or name)

    prompt = _configured_parts(values.get("prompt"), "prompt")
    if len(prompt) == 1 and _name_key(prompt[0]) in {_MANIFEST, _REFERENCES}:
        raise ValueError("角色提示词须使用独立的文本文件。")
    hotwords = values.get("hotwords", [])
    if not isinstance(hotwords, list) or any(
        not isinstance(word, str) or not word.strip() for word in hotwords
    ):
        raise ValueError("角色 hotwords 须是非空字符串数组。")
    for key in (
        "description",
        "source",
        "author",
        "license",
        "greeting",
        "accent",
        "voiceRevision",
    ):
        if key in values and not isinstance(values[key], str):
            raise ValueError(f"角色 {key} 须为字符串。")
    for key in ("avatar", "portrait", "scene", "idleVideo"):
        if key in values and (
            not isinstance(values[key], str)
            or (values[key] and not _configured_parts(values[key], key))
        ):
            raise ValueError(f"角色 {key} 须为角色目录内的相对路径。")
    tts_model = values.get("ttsModel")
    if tts_model is not None and (
        not isinstance(tts_model, str) or not tts_model.strip()
    ):
        raise ValueError("角色 ttsModel 须为非空字符串。")
    prompt_template, prompt_parameters = read_prompt_template(values)
    return _PackageConfig(
        role_id,
        name,
        prompt,
        hotwords,
        tts_model,
        prompt_template,
        prompt_parameters,
        read_prompt_overrides(values),
        dict(values),
    )


def _manifest_text(package: _PackageConfig) -> str:
    # 可移植角色包保存可公开的配置，注册得到的云端音色留在本机。
    fields = {
        key: value
        for key, value in (package.metadata or {}).items()
        if key not in {"voice", "voiceState"}
    }
    fields.update(
        {
            "formatVersion": 2,
            "id": package.role_id,
            "name": package.name,
            "prompt": "/".join(package.prompt),
            "hotwords": package.hotwords,
        }
    )
    if package.tts_model:
        fields["ttsModel"] = package.tts_model
    fields["promptTemplate"] = package.prompt_template
    fields["parameters"] = package.prompt_parameters
    fields["promptOverrides"] = package.prompt_overrides
    return manifest_text(fields)


def _portable_assets(package: _PackageConfig) -> set[tuple[str, ...]]:
    assets = {package.prompt, ("CREDITS.md",)}
    for key in ("avatar", "portrait", "scene", "idleVideo"):
        if value := (package.metadata or {}).get(key):
            assets.add(_configured_parts(value, key))
    return assets


def _write_manifest(directory: Path, package: _PackageConfig) -> None:
    (directory / _MANIFEST).write_text(_manifest_text(package), encoding="utf-8")


def _read_config(config: Path) -> dict:
    if _is_link(config):
        raise ValueError(f"角色配置不能是链接：{config}")
    return read_manifest(config)


def _read_name(config: Path) -> str:
    return _display_name(_read_config(config).get("name"))


def _validate_role_paths(config: Path) -> Path:
    values = _read_config(config)
    package = _package_config(values, config.parent.name)
    for parts in _portable_assets(package):
        if parts != ("CREDITS.md",) or config.parent.joinpath(*parts).exists():
            _local_file(config.parent, parts)
    if "voiceState" in values:
        state = config.parent
        for part in _configured_parts(values["voiceState"], "voiceState"):
            state /= part
            if _is_link(state):
                raise ValueError(f"角色音色配置不能使用链接：{state}")
    load_role(config)
    return config


def _configured_parts(value: object, key: str) -> tuple[str, ...]:
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"角色配置中的 {key} 须为角色目录内的相对路径。")
    return _relative_parts(value.strip().replace("\\", "/"))


def _relative_parts(name: str) -> tuple[str, ...]:
    parts = tuple(name.split("/"))
    for part in parts:
        if (
            not part
            or part in {".", ".."}
            or any(char in '\\<>:"|?*' for char in part)
            or not part.isprintable()
            or part.endswith((".", " "))
            or _name_key(part.split(".", 1)[0].rstrip()) in _WINDOWS_DEVICES
        ):
            raise ValueError(f"角色包包含不可用的相对路径：{name!r}")
    return parts


def _is_link(path: Path) -> bool:
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    attributes = getattr(info, "st_file_attributes", 0)
    return stat.S_ISLNK(info.st_mode) or bool(
        attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
    )


def _local_file(directory: Path, parts: tuple[str, ...]) -> Path:
    path = directory
    for part in parts:
        path /= part
        if _is_link(path):
            raise ValueError(f"角色文件不能使用链接：{path}")
    if not path.is_file():
        raise ValueError(f"找不到角色文件：{path}")
    return path


def _is_reference(parts: tuple[str, ...]) -> bool:
    return (
        len(parts) >= 2
        and parts[0] == _REFERENCES
        and PurePosixPath(parts[-1]).suffix.casefold() in REFERENCE_AUDIO_SUFFIXES
    )


def reference_files(directory: Path) -> list[Path]:
    references = directory / _REFERENCES
    if _is_link(references):
        raise ValueError(f"参考音频目录不能是链接：{references}")
    paths = []
    for parent, folders, names in os.walk(references):
        for folder in folders:
            if _is_link(Path(parent) / folder):
                raise ValueError(f"参考音频目录不能使用链接：{Path(parent) / folder}")
        for name in names:
            path = Path(parent) / name
            parts = path.relative_to(directory).parts
            if _is_reference(parts):
                _relative_parts("/".join(parts))
                paths.append(_local_file(directory, parts))
    return sorted(paths)


def _archive_files(source: ZipFile) -> dict[tuple[str, ...], ZipInfo]:
    members = source.infolist()
    if (
        len(members) > _MAX_ARCHIVE_MEMBERS
        or sum(item.file_size for item in members) > _MAX_ARCHIVE_BYTES
    ):
        raise ValueError("角色 ZIP 内容过多，解压上限为 1 GiB 和 4096 项。")
    files: dict[tuple[str, ...], ZipInfo] = {}
    entries: set[tuple[str, ...]] = set()
    canonical_names: dict[tuple[str, ...], tuple[str, ...]] = {}
    for item in members:
        file_type = stat.S_IFMT(item.external_attr >> 16)
        if (
            file_type not in {0, stat.S_IFDIR, stat.S_IFREG}
            or item.external_attr & 0x400
        ):
            raise ValueError("角色 ZIP 仅支持普通文件和目录。")
        name = (
            item.orig_filename.removesuffix("/")
            if item.is_dir()
            else item.orig_filename
        )
        parts = _relative_parts(name)
        if parts in entries:
            raise ValueError(f"角色 ZIP 包含重复路径：{name}")
        entries.add(parts)
        for end in range(1, len(parts) + 1):
            prefix = parts[:end]
            folded = tuple(_name_key(part) for part in prefix)
            if canonical_names.setdefault(folded, prefix) != prefix:
                raise ValueError(f"角色 ZIP 包含相互冲突的路径：{name}")
        if not item.is_dir():
            files[parts] = item
    for parts in entries:
        if any(parts[:end] in files for end in range(1, len(parts))):
            raise ValueError(f"角色 ZIP 路径同时用作文件和目录：{'/'.join(parts)}")
    return files
