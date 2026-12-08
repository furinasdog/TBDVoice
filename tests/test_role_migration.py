import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from tbdvoice.roles import load_role, render_role_prompt
from tbdvoice.roles.library import RoleLibrary
from tbdvoice.roles.manifest import parse_manifest
from tbdvoice.roles.migration import migrate_directory


class RoleMigrationTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)

    def test_legacy_directory_becomes_json_with_lossless_backups(self):
        directory = self.root / "legacy"
        directory.mkdir()
        original = b'name="Legacy"\nprompt="prompt.md"\nprompt_template="jinja2"\ntts_model="model-a"\n[prompt_parameters]\nscene="train"\n'
        (directory / "role.toml").write_bytes(original)
        (directory / "prompt.md").write_text("Hello {{ scene }}", encoding="utf-8")
        self.assertTrue(migrate_directory(directory))
        self.assertFalse((directory / "role.toml").exists())
        self.assertEqual(
            (directory / ".role-migration/role.toml.bak").read_bytes(), original
        )
        values = json.loads((directory / "role.json").read_text(encoding="utf-8"))
        self.assertEqual(values["parameters"], {"scene": "train"})
        self.assertEqual(values["ttsModel"], "model-a")
        self.assertNotIn("prompt_parameters", values)
        self.assertEqual(
            render_role_prompt(load_role(directory / "role.json")), "Hello train"
        )
        self.assertFalse(migrate_directory(directory))

    def test_existing_json_wins_and_missing_extensions_are_preserved(self):
        directory = self.root / "same"
        directory.mkdir()
        (directory / "prompt.md").write_text("角色", encoding="utf-8")
        (directory / "role.toml").write_text(
            'name="Old"\nprompt="prompt.md"\ntts_model="old-model"\n', encoding="utf-8"
        )
        current = {
            "formatVersion": 2,
            "id": "same",
            "name": "Edited",
            "prompt": "prompt.md",
            "source": "User source",
            "custom": {"enabled": True},
        }
        (directory / "role.json").write_text(json.dumps(current), encoding="utf-8")
        migrate_directory(directory)
        result = json.loads((directory / "role.json").read_text(encoding="utf-8"))
        self.assertEqual(result["name"], "Edited")
        self.assertEqual(result["custom"], current["custom"])
        self.assertEqual(result["source"], "User source")
        self.assertEqual(result["ttsModel"], "old-model")
        self.assertEqual(
            json.loads(
                (directory / ".role-migration/role.json.bak").read_text(
                    encoding="utf-8"
                )
            ),
            current,
        )

    def test_broken_json_does_not_get_replaced_by_legacy(self):
        directory = self.root / "broken"
        directory.mkdir()
        (directory / "role.toml").write_text(
            'name="Old"\nprompt="prompt.md"', encoding="utf-8"
        )
        (directory / "role.json").write_text("{broken", encoding="utf-8")
        with self.assertRaises(ValueError):
            migrate_directory(directory)
        self.assertEqual(
            (directory / "role.json").read_text(encoding="utf-8"), "{broken"
        )
        self.assertTrue((directory / "role.toml").exists())

    def test_legacy_zip_installs_only_json(self):
        archive = self.root / "legacy.zip"
        with ZipFile(archive, "w") as package:
            package.writestr(
                "old/role.toml",
                'name="旧角色"\nprompt="prompt.md"\nvoice="account-private"',
            )
            package.writestr("old/prompt.md", "旧角色设定")
        role = RoleLibrary(self.root / "roles").import_archive(archive)
        self.assertTrue((role / "role.json").exists())
        self.assertFalse((role / "role.toml").exists())
        self.assertIsNone(load_role(role / "role.json").voice)

    def test_gui_json_metadata_and_assets_survive_cli_export(self):
        library = RoleLibrary(self.root / "roles")
        directory = library.create("interop")
        values = json.loads((directory / "role.json").read_text(encoding="utf-8"))
        values.update(
            source="原创",
            author="作者",
            license="测试",
            avatar="avatar.png",
            voiceRevision="v2",
            parameters={"scene": "列车"},
            promptTemplate="jinja2",
            customMetadata={"x": 1},
        )
        (directory / "role.json").write_text(json.dumps(values), encoding="utf-8")
        (directory / "avatar.png").write_bytes(b"image fixture")
        (directory / "CREDITS.md").write_text("来源说明", encoding="utf-8")
        (directory / "prompt.md").write_text("在 {{ scene }} 接话。", encoding="utf-8")
        archive = library.export_archive("interop", self.root / "interop.zip")
        imported = RoleLibrary(self.root / "imported").import_archive(archive)
        result = json.loads((imported / "role.json").read_text(encoding="utf-8"))
        self.assertEqual(result["customMetadata"], values["customMetadata"])
        self.assertEqual(result["voiceRevision"], "v2")
        self.assertEqual((imported / "avatar.png").read_bytes(), b"image fixture")
        self.assertEqual(
            (imported / "CREDITS.md").read_text(encoding="utf-8"), "来源说明"
        )
        self.assertEqual(
            render_role_prompt(load_role(imported / "role.json")), "在 列车 接话。"
        )

    def test_json_defaults_match_studio_templates_and_duplicate_keys_fail(self):
        directory = self.root / "studio"
        directory.mkdir()
        (directory / "role.json").write_text(
            json.dumps(
                {
                    "formatVersion": 2,
                    "id": "studio",
                    "name": "制作器",
                    "prompt": "prompt.md",
                    "parameters": {"scene": "列车"},
                }
            ),
            encoding="utf-8",
        )
        (directory / "prompt.md").write_text("场景：{{ scene }}", encoding="utf-8")
        self.assertEqual(
            render_role_prompt(load_role(directory / "role.json")), "场景：列车"
        )
        with self.assertRaisesRegex(ValueError, "重复"):
            parse_manifest('{"formatVersion":2,"id":"a","id":"b"}')
