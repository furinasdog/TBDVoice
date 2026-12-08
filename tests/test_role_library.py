import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZipInfo

from tbdvoice.roles import load_role
from tbdvoice.roles.library import DEFAULT_ROLE_ID, RoleLibrary, bundled_role_path


class RoleLibraryTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.project = Path(temporary.name).resolve()
        self.library = RoleLibrary(self.project / "roles")

    def test_creates_chinese_role_and_resolves_id_or_display_name(self) -> None:
        directory = self.library.create("成年 布洛妮娅")

        self.assertEqual(directory.name, "成年-布洛妮娅")
        self.assertTrue((directory / "references").is_dir())
        self.assertEqual(self.library.resolve("成年 布洛妮娅"), directory / "role.json")
        self.assertEqual(self.library.resolve(directory.name), directory / "role.json")
        self.assertIn("成年 布洛妮娅", load_role(directory / "role.json").prompt)
        self.assertIn((directory.name, "成年 布洛妮娅"), self.library.list_entries())
        self.assertEqual(
            self.library.resolve(DEFAULT_ROLE_ID),
            self.library.root / "bronya/role.json",
        )

    def test_seeds_default_once_and_loads_edited_copy(self) -> None:
        manifest = self.library.resolve(DEFAULT_ROLE_ID)
        self.assertEqual(manifest.read_bytes(), bundled_role_path().read_bytes())
        prompt = manifest.with_name("prompt.md")
        prompt.write_text("使用角色库里的本地提示词。", encoding="utf-8")

        reopened = RoleLibrary(self.library.root)
        self.assertEqual(
            load_role(reopened.resolve("Bronya")).prompt, "使用角色库里的本地提示词。"
        )

    def test_export_import_preserves_prompt_and_audio_without_voice_state(self) -> None:
        directory = self.library.create("测试角色")
        manifest = directory / "role.json"
        manifest.write_text(
            json.dumps(
                {
                    "formatVersion": 2,
                    "id": "测试角色",
                    "name": "测试角色",
                    "prompt": "prompt.md",
                    "hotwords": ["道具"],
                    "voiceState": "voice.json",
                    "ttsModel": "qwen-audio-3.1-tts-flash",
                }
            ),
            encoding="utf-8",
        )
        (directory / "voice.json").write_text(
            '{"voice":"account-local"}', encoding="utf-8"
        )
        (directory / "key.txt").write_text("secret", encoding="utf-8")
        recording = directory / "references" / "样本.wav"
        recording.write_bytes(b"reference audio fixture")

        archive = self.library.export_archive("测试角色", self.project / "角色.zip")
        with ZipFile(archive) as package:
            exported = json.loads(package.read("role.json").decode("utf-8"))
            self.assertEqual(exported["hotwords"], ["道具"])
            self.assertNotIn("voiceState", exported)
            self.assertNotIn("role.toml", package.namelist())
            self.assertNotIn("voice.json", package.namelist())
            self.assertNotIn("key.txt", package.namelist())

        other = RoleLibrary(self.project / "second" / "roles")
        imported = other.import_archive(archive)
        role = load_role(other.resolve("测试角色"))
        self.assertEqual(role.prompt, load_role(manifest).prompt)
        self.assertEqual(role.tts_model, "qwen-audio-3.1-tts-flash")
        self.assertEqual(
            (imported / "references" / "样本.wav").read_bytes(), recording.read_bytes()
        )

    def test_imports_archive_with_one_wrapping_directory(self) -> None:
        path = self.project / "wrapped.zip"
        with ZipFile(path, "w") as archive:
            archive.writestr(
                "角色/role.json",
                json.dumps(
                    {
                        "formatVersion": 2,
                        "id": "一号-角色",
                        "name": "一号 角色",
                        "prompt": "text/role.md",
                        "voice": "local-id",
                    }
                ),
            )
            archive.writestr("角色/text/role.md", "简洁地回答。")

        imported = self.library.import_archive(path)
        role = load_role(imported / "role.json")
        self.assertEqual(imported.name, "一号-角色")
        self.assertEqual(role.prompt, "简洁地回答。")
        self.assertIsNone(role.voice)
        self.assertTrue((imported / "references").is_dir())

    def test_prompt_settings_survive_export_and_import(self) -> None:
        directory = self.library.create("列车角色")
        (directory / "role.json").write_text(
            json.dumps(
                {
                    "formatVersion": 2,
                    "id": "列车角色",
                    "name": "列车角色",
                    "prompt": "prompt.md",
                    "promptTemplate": "jinja2",
                    "parameters": {"scene": "星穹列车🎞"},
                    "promptOverrides": {
                        "dialogue": "在 {{ scene }} 接话。\n只说一句。"
                    },
                }
            ),
            encoding="utf-8",
        )
        template = "今天是 {{ date }}，我们正在 {{ scene }}。"
        (directory / "prompt.md").write_text(template, encoding="utf-8")

        archive = self.library.export_archive("列车角色", self.project / "列车.zip")
        other = RoleLibrary(self.project / "second" / "roles")
        imported = other.import_archive(archive)

        manifest = json.loads((imported / "role.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest["promptTemplate"], "jinja2")
        self.assertEqual(manifest["parameters"], {"scene": "星穹列车🎞"})
        self.assertEqual(
            manifest["promptOverrides"],
            {"dialogue": "在 {{ scene }} 接话。\n只说一句。"},
        )
        self.assertEqual((imported / "prompt.md").read_text(encoding="utf-8"), template)

    def test_rejects_zip_member_paths_that_could_escape_or_collide(self) -> None:
        for number, name in enumerate(
            (
                "../escape.wav",
                "C:/escape.wav",
                "../a\\bad.wav",
                "references/NUL.wav",
                "references/a.wav:stream",
            )
        ):
            with self.subTest(name=name):
                archive = self.project / f"bad-{number}.zip"
                with ZipFile(archive, "w") as package:
                    self._write_role(package)
                    package.writestr(name, b"outside")
                with self.assertRaises(ValueError):
                    self.library.import_archive(archive)

        self.assertFalse((self.project / "escape.wav").exists())
        self.assertEqual(len(self.library.list_entries()), 1)

    def test_rejects_zip_symlink_and_case_collision(self) -> None:
        symlink = ZipInfo("references/symlink.wav")
        symlink.create_system = 3
        symlink.external_attr = 0o120777 << 16
        paths = [
            [(symlink, b"../outside.wav")],
            [("references/Voice.wav", b"one"), ("references/voice.wav", b"two")],
        ]
        for index, members in enumerate(paths):
            archive = self.project / f"collision-{index}.zip"
            with ZipFile(archive, "w") as package:
                self._write_role(package)
                for name, data in members:
                    package.writestr(name, data)
            with self.assertRaises(ValueError):
                self.library.import_archive(archive)

    def test_invalid_prompt_escapes_no_role_and_leaves_no_partial_directory(
        self,
    ) -> None:
        archive = self.project / "bad-prompt.zip"
        with ZipFile(archive, "w") as package:
            package.writestr(
                "role.json",
                json.dumps(
                    {
                        "formatVersion": 2,
                        "id": "invalid",
                        "name": "未完成",
                        "prompt": "../key.txt",
                    }
                ),
            )
        with self.assertRaises(ValueError):
            self.library.import_archive(archive)
        self.assertEqual(len(self.library.list_entries()), 1)

    def test_duplicate_role_and_output_are_never_overwritten(self) -> None:
        with self.assertRaisesRegex(ValueError, "已存在"):
            self.library.create("BRONYA")
        directory = self.library.create("重复角色")
        prompt = directory / "prompt.md"
        output = self.library.export_archive("重复角色", self.project / "same.zip")
        whole_archive = output.read_bytes()
        prompt.write_text("保留现有提示词。", encoding="utf-8")

        with self.assertRaisesRegex(ValueError, "已存在"):
            self.library.export_archive("重复角色", output)
        with self.assertRaisesRegex(ValueError, "已存在"):
            self.library.import_archive(output)
        self.assertEqual(output.read_bytes(), whole_archive)
        self.assertEqual(prompt.read_text(encoding="utf-8"), "保留现有提示词。")

    def _write_role(self, package: ZipFile) -> None:
        package.writestr(
            "role.json",
            json.dumps(
                {
                    "formatVersion": 2,
                    "id": "external",
                    "name": "外部角色",
                    "prompt": "prompt.md",
                }
            ),
        )
        package.writestr("prompt.md", "对话提示词。")
