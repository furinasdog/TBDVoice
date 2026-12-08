"""Render role prompt text with an isolated Jinja environment."""

from collections.abc import Mapping
from datetime import UTC, datetime
from typing import Never

from jinja2 import DictLoader, StrictUndefined, TemplateError
from jinja2.runtime import Context
from jinja2.sandbox import SandboxedEnvironment, SecurityError

_MAX_PROMPT_CHARS = 64 * 1024
_RESERVED_NAMES = {"date", "time", "false", "none", "true"}
_TEXT_FILTERS = ("default", "length", "lower", "replace", "trim", "upper")
_OVERRIDABLE_PROMPTS = {"dialogue", "output"}


class _PromptEnvironment(SandboxedEnvironment):
    # 含幂运算和字符串重复的表达式可能在输出前产生很大的临时值。
    intercepted_binops = frozenset({"*", "**", "%"})

    def is_safe_attribute(self, obj: object, attr: str, value: object) -> bool:
        return False

    def is_safe_callable(self, obj: object) -> bool:
        return False

    def call_binop(
        self, context: Context, operator: str, left: object, right: object
    ) -> Never:
        raise SecurityError(f"角色提示词不支持运算符 {operator}。")


def read_prompt_template(
    config: Mapping[str, object],
) -> tuple[str | None, dict[str, str]]:
    """Get portable prompt settings from a role manifest."""
    engine = config.get("promptTemplate", "jinja2")
    if engine is not None and (not isinstance(engine, str) or engine != "jinja2"):
        raise ValueError("角色配置的 promptTemplate 必须是 jinja2。")
    parameters = config.get("parameters", {})
    if not isinstance(parameters, dict):
        raise ValueError("角色配置的 parameters 必须是 JSON 对象。")  # noqa: TRY004 - Invalid configuration data.
    if parameters and engine is None:
        raise ValueError("设置 parameters 前须启用角色提示词模板。")
    return engine, _validate_parameters(parameters)


def read_prompt_overrides(config: Mapping[str, object]) -> dict[str, str]:
    overrides = config.get("promptOverrides", {})
    if not isinstance(overrides, dict):
        raise ValueError("角色配置的 promptOverrides 须为 JSON 对象。")  # noqa: TRY004 - Invalid configuration data.
    prompts = {}
    for name, text in overrides.items():
        if name not in _OVERRIDABLE_PROMPTS:
            raise ValueError(f"不支持覆盖提示词 promptOverrides.{name}。")
        if not isinstance(text, str) or not text.strip():
            raise ValueError(f"promptOverrides.{name} 须为非空字符串。")
        prompts[name] = text.strip()
    return prompts


def _validate_parameters(parameters: Mapping[str, str]) -> dict[str, str]:
    validated: dict[str, str] = {}
    for name, value in parameters.items():
        if not isinstance(name, str) or not name.isidentifier() or name.startswith("_"):
            raise ValueError(f"提示词参数名无效：{name!r}。")
        if name.casefold() in _RESERVED_NAMES:
            raise ValueError(f"提示词参数名 {name!r} 已保留。")
        if not isinstance(value, str):
            raise ValueError(f"提示词参数 {name!r} 须为字符串。")  # noqa: TRY004 - Invalid configuration data.
        validated[name] = value
    return validated


def _environment() -> _PromptEnvironment:
    environment = _PromptEnvironment(loader=DictLoader({}), undefined=StrictUndefined)
    environment.globals.clear()
    environment.filters = {name: environment.filters[name] for name in _TEXT_FILTERS}
    return environment


def render_prompt_template(
    prompt: str,
    parameters: Mapping[str, str],
) -> str:
    """Render a single prompt with the local date and time."""
    return render_prompt_templates({"role": prompt}, parameters)["role"]


def render_prompt_templates(
    prompts: Mapping[str, str], parameters: Mapping[str, str]
) -> dict[str, str]:
    """Render all prompt sections with the same local date and time."""
    values = _validate_parameters(parameters)
    now = datetime.now(UTC).astimezone()
    values.update(
        date=now.date().isoformat(),
        time=now.time().isoformat(timespec="seconds"),
    )
    environment = _environment()
    return {
        name: _render_prompt(environment, text, values)
        for name, text in prompts.items()
    }


def _render_prompt(
    environment: _PromptEnvironment, prompt: str, values: Mapping[str, str]
) -> str:
    if len(prompt) > _MAX_PROMPT_CHARS:
        raise ValueError("角色提示词模板过长。")
    try:
        template = environment.from_string(prompt)
        parts: list[str] = []
        size = 0
        for part in template.generate(values):
            size += len(part)
            if size > _MAX_PROMPT_CHARS:
                raise ValueError("渲染后的角色提示词过长。")
            parts.append(part)
    except TemplateError as error:
        raise ValueError(f"角色提示词模板错误：{error}") from error

    rendered = "".join(parts).strip()
    if not rendered:
        raise ValueError("渲染后的角色提示词为空。")
    return rendered
