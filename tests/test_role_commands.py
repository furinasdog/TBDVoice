import unittest
from pathlib import Path
from unittest.mock import call, patch

from click.testing import CliRunner

from tbdvoice import _role_commands


class RoleCommandsTests(unittest.TestCase):
    def setUp(self) -> None:
        self.cli = _role_commands.build_role_command()
        self.runner = CliRunner()

    def test_create_prompts_and_opens_new_role_folder(self) -> None:
        folder = Path("roles/示例角色").resolve()
        with (
            patch.object(_role_commands, "RoleLibrary") as library,
            patch.object(_role_commands, "_open_role_folder") as open_folder,
        ):
            library.return_value.create.return_value = folder
            result = self.runner.invoke(self.cli, ["create"], input="示例角色\n")

        self.assertEqual(result.exit_code, 0, result.output)
        self.assertIn("角色名称", result.output)
        self.assertIn(str(folder), result.output)
        library.return_value.create.assert_called_once_with("示例角色")
        open_folder.assert_called_once_with(folder)

    def test_create_keeps_the_folder_when_the_editor_cannot_open(self) -> None:
        folder = Path("roles/sample").resolve()
        with (
            patch.object(_role_commands, "RoleLibrary") as library,
            patch.object(
                _role_commands, "_open_role_folder", side_effect=OSError("无法启动")
            ),
        ):
            library.return_value.create.return_value = folder
            result = self.runner.invoke(self.cli, ["create", "Sample"])

        self.assertEqual(result.exit_code, 0, result.output)
        self.assertIn(str(folder), result.output)
        self.assertIn("无法自动打开角色目录", result.output)

    def test_import_reports_managed_role_id(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(_role_commands, "RoleLibrary") as library,
        ):
            archive = Path("package.zip")
            archive.touch()
            library.return_value.import_archive.return_value = Path(
                "roles/demo"
            ).resolve()
            result = self.runner.invoke(self.cli, ["import", "package.zip"])

        self.assertEqual(result.exit_code, 0, result.output)
        self.assertIn("--role demo", result.output)
        library.return_value.import_archive.assert_called_once_with(archive)

    def test_export_uses_role_id_when_dest_is_omitted(self) -> None:
        with patch.object(_role_commands, "RoleLibrary") as library:
            library.return_value.resolve.return_value = Path("roles/demo/role.json")
            library.return_value.export_archive.return_value = Path(
                "demo.zip"
            ).resolve()
            result = self.runner.invoke(self.cli, ["export", "Sample character"])

        self.assertEqual(result.exit_code, 0, result.output)
        library.return_value.resolve.assert_called_once_with("Sample character")
        library.return_value.export_archive.assert_called_once_with(
            "Sample character", Path("demo.zip")
        )

    def test_list_marks_default_role(self) -> None:
        with patch.object(_role_commands, "RoleLibrary") as library:
            library.return_value.list_entries.return_value = [
                ("bronya", "Bronya"),
                ("demo", "示例角色"),
            ]
            result = self.runner.invoke(self.cli, ["list"])

        self.assertEqual(result.exit_code, 0, result.output)
        self.assertIn("bronya\tBronya（默认）", result.output)
        self.assertIn("demo\t示例角色", result.output)

    def test_editor_is_preferred_and_explorer_is_the_fallback(self) -> None:
        directory = Path("roles/demo")
        with (
            patch.object(_role_commands, "_find_vscode", return_value="Code.exe"),
            patch.object(
                _role_commands, "_file_manager", return_value="explorer.exe"
            ) as manager,
            patch.object(_role_commands, "_launch_folder") as launch,
        ):
            _role_commands._open_role_folder(directory)
            launch.assert_called_once_with("Code.exe", directory)
            manager.assert_not_called()

            launch.reset_mock()
            launch.side_effect = [OSError("editor failed"), None]
            _role_commands._open_role_folder(directory)
            self.assertEqual(
                launch.call_args_list,
                [call("Code.exe", directory), call("explorer.exe", directory)],
            )
