"""Load bundled or user-defined dialogue roles."""

from collections.abc import Mapping
from dataclasses import dataclass, field, replace
from pathlib import Path

from .manifest import read_manifest
from .prompting import (
    read_prompt_overrides,
    read_prompt_template,
    render_prompt_templates,
)


# 将角色设置保存为不可变配置，更新时创建新实例。
@dataclass(frozen=True, slots=True)
class RoleProfile:
    name: str
    prompt: str
    hotwords: tuple[str, ...] = ()
    voice: str | None = None
    voice_state: Path | None = None
    tts_model: str | None = None
    prompt_template: str | None = None
    prompt_parameters: Mapping[str, str] = field(default_factory=dict, hash=False)
    prompt_overrides: Mapping[str, str] = field(default_factory=dict, hash=False)


def read_prompt(text: str) -> str:
    prompt = text.partition("\n## 来源")[0].strip()
    if not prompt:
        raise ValueError("角色提示词为空。")
    return prompt


def render_role_prompt(
    role: RoleProfile,
    *,
    parameters: Mapping[str, str] | None = None,
) -> str:
    return render_role_prompts(role, parameters=parameters).prompt


def render_role_prompts(
    role: RoleProfile,
    *,
    parameters: Mapping[str, str] | None = None,
) -> RoleProfile:
    if role.prompt_template is None:
        if parameters:
            raise ValueError("当前角色未启用提示词模板。")
        return role
    if role.prompt_template != "jinja2":
        raise ValueError("角色配置的 promptTemplate 必须是 jinja2。")

    values = dict(role.prompt_parameters)
    if parameters is not None:
        values.update(parameters)
    prompts = {**role.prompt_overrides, "role": role.prompt}
    rendered = render_prompt_templates(prompts, values)
    return replace(role, prompt=rendered.pop("role"), prompt_overrides=rendered)


def load_role(path: Path | None = None) -> RoleProfile:
    if path is None:
        from .library import DEFAULT_ROLE_ID, RoleLibrary

        path = RoleLibrary().resolve(DEFAULT_ROLE_ID)
    if path.name == "role.toml":
        from .migration import migrate_directory

        migrate_directory(path.parent)
        path = path.with_name("role.json")
    config = read_manifest(path)
    name = _field(config, "name")
    prompt_file = _field(config, "prompt")
    if not name or not prompt_file:
        raise ValueError("角色配置需要 name 和 prompt。")

    base = path.resolve().parent
    prompt = read_prompt(base.joinpath(prompt_file).read_text(encoding="utf-8-sig"))
    hotwords = config.get("hotwords", [])
    if not isinstance(hotwords, list) or any(
        not isinstance(item, str) or not item.strip() for item in hotwords
    ):
        raise ValueError("角色 hotwords 必须是非空字符串的数组。")

    voice = _field(config, "voice")
    state = _field(config, "voiceState")
    if voice and state:
        raise ValueError("角色配置只能设置 voice 或 voiceState 中的一项。")
    voice_state = base / state if state else None
    prompt_template, prompt_parameters = read_prompt_template(config)
    return RoleProfile(
        name=name,
        prompt=prompt,
        hotwords=tuple(item.strip() for item in hotwords),
        voice=voice,
        voice_state=voice_state,
        tts_model=_field(config, "ttsModel"),
        prompt_template=prompt_template,
        prompt_parameters=prompt_parameters,
        prompt_overrides=read_prompt_overrides(config),
    )


def _field(config: dict, name: str) -> str | None:
    value = config.get(name)
    if value is not None and (not isinstance(value, str) or not value.strip()):
        raise ValueError(f"角色配置的 {name} 必须是非空字符串。")
    return value.strip() if value else None
