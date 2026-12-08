import json
import tempfile
import unittest
from datetime import UTC, datetime, timedelta, timezone
from pathlib import Path
from unittest.mock import patch

from tbdvoice.roles import (
    RoleProfile,
    load_role,
    render_role_prompt,
    render_role_prompts,
)


class RolePromptTests(unittest.TestCase):
    def test_plain_prompt_leaves_jinja_syntax_literal(self) -> None:
        role = RoleProfile("原样角色", "保留 {{ date }}，不渲染。")
        self.assertEqual(render_role_prompt(role), role.prompt)
        with self.assertRaisesRegex(ValueError, "未启用"):
            render_role_prompt(role, parameters={"scene": "列车"})

    def test_formats_computer_time_and_applies_custom_parameters(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            role_path = Path(directory) / "role.json"
            role_path.write_text(
                json.dumps(
                    {
                        "formatVersion": 2,
                        "id": "test",
                        "name": "测试角色",
                        "prompt": "prompt.md",
                        "promptTemplate": "jinja2",
                        "parameters": {"scene": "图书馆"},
                        "promptOverrides": {
                            "dialogue": "从 {{ scene }} 用 {{ time }} 开场。"
                        },
                    }
                ),
                encoding="utf-8",
            )
            (role_path.parent / "prompt.md").write_text(
                "{% if scene %}{{ scene }}。{% endif %}{{ date }} {{ time }}",
                encoding="utf-8",
            )
            role = load_role(role_path)

        with patch("tbdvoice.roles.prompting.datetime") as clock:
            local_zone = timezone(timedelta(hours=8))
            clock.now.return_value.astimezone.return_value = datetime(
                2026, 12, 4, 1, 30, tzinfo=local_zone
            )
            self.assertEqual(
                render_role_prompt(role),
                "图书馆。2026-12-04 01:30:00",
            )
            rendered = render_role_prompts(role, parameters={"scene": "列车"})
            self.assertEqual(rendered.prompt, "列车。2026-12-04 01:30:00")
            self.assertEqual(
                rendered.prompt_overrides, {"dialogue": "从 列车 用 01:30:00 开场。"}
            )
            self.assertEqual(len(clock.now.call_args_list), 2)
            clock.now.assert_called_with(UTC)
            clock.now.return_value.astimezone.assert_called_with()

    def test_invalid_prompt_override_reports_its_configuration_key(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            role_path = Path(directory) / "role.json"
            (role_path.parent / "prompt.md").write_text("角色资料。", encoding="utf-8")
            for overrides, key in (
                ("文字", "promptOverrides"),
                ({"output": " "}, "promptOverrides.output"),
                ({"style": "文字"}, "promptOverrides.style"),
            ):
                with self.subTest(overrides=overrides):
                    role_path.write_text(
                        json.dumps(
                            {
                                "formatVersion": 2,
                                "id": "test",
                                "name": "测试角色",
                                "prompt": "prompt.md",
                                "promptOverrides": overrides,
                            }
                        ),
                        encoding="utf-8",
                    )
                    with self.assertRaisesRegex(ValueError, key):
                        load_role(role_path)

    def test_region_and_timezone_are_no_longer_built_in(self) -> None:
        for name in ("region", "timezone"):
            with self.subTest(name=name):
                role = RoleProfile(
                    "角色", "{{ " + name + " }}", prompt_template="jinja2"
                )
                with self.assertRaisesRegex(ValueError, name):
                    render_role_prompt(role)

    def test_undefined_variables_and_reserved_names_explain_errors(self) -> None:
        role = RoleProfile("角色", "你好，{{ nickname }}。", prompt_template="jinja2")
        with self.assertRaisesRegex(ValueError, "nickname"):
            render_role_prompt(role)
        with self.assertRaisesRegex(ValueError, "保留"):
            render_role_prompt(role, parameters={"date": "世界末日"})

    def test_templates_cannot_load_files_call_methods_or_read_attributes(self) -> None:
        for snippet in (
            "{% include 'key.txt' %}",
            "{{ date.__class__ }}",
            "{{ date.strip() }}",
            "{{ range(100000000000) }}",
            "{{ 'x' * 100000000000 }}",
        ):
            with self.subTest(snippet=snippet):
                role = RoleProfile("角色", snippet, prompt_template="jinja2")
                with self.assertRaisesRegex(ValueError, "角色提示词模板错误"):
                    render_role_prompt(role)

    def test_rendered_prompt_size_is_bounded(self) -> None:
        role = RoleProfile("角色", "{{ scene }} {{ scene }}", prompt_template="jinja2")
        with self.assertRaisesRegex(ValueError, "提示词过长"):
            render_role_prompt(role, parameters={"scene": "a" * 32768})
