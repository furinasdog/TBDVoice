"""CLI commands for creating, editing, and moving role packages."""

import os
import shutil
import subprocess
import sys
from pathlib import Path

import click

from .roles.library import DEFAULT_ROLE_ID, RoleLibrary
from .roles.migration import migrate_directory


def _find_vscode() -> str | None:
    launcher = shutil.which("code")
    if sys.platform != "win32":
        return launcher

    executable = shutil.which("Code.exe")
    if executable:
        return executable
    if launcher:
        # The standard Windows launcher is bin\code.cmd beside the editor.
        installed_editor = Path(launcher).parent.parent / "Code.exe"
        if installed_editor.is_file():
            return str(installed_editor)

    for variable, subfolder in (
        ("LOCALAPPDATA", "Programs/Microsoft VS Code"),
        ("ProgramFiles", "Microsoft VS Code"),
        ("ProgramFiles(x86)", "Microsoft VS Code"),
    ):
        installation_root = os.getenv(variable)
        if installation_root:
            installed_editor = Path(installation_root) / subfolder / "Code.exe"
            if installed_editor.is_file():
                return str(installed_editor)
    return None


def _file_manager() -> str | None:
    if sys.platform == "win32":
        windows = os.getenv("WINDIR")
        if windows:
            explorer = Path(windows) / "explorer.exe"
            if explorer.is_file():
                return str(explorer)
        return shutil.which("explorer.exe")
    program = "open" if sys.platform == "darwin" else "xdg-open"
    return shutil.which(program)


def _launch_folder(program: str, folder: Path) -> None:
    # GUI windows run independently of the CLI and of Conda's captured output.
    subprocess.Popen(
        [program, str(folder.resolve())],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )


def _open_role_folder(folder: Path) -> None:
    editor = _find_vscode()
    if editor:
        try:
            _launch_folder(editor, folder)
            return
        except OSError:
            pass

    manager = _file_manager()
    if manager is None:
        raise OSError("找不到文件管理器。")
    _launch_folder(manager, folder)


def create_role(name: str | None) -> None:
    if name is None:
        name = click.prompt("角色名称", type=str)
    try:
        folder = RoleLibrary().create(name)
    except (OSError, ValueError) as error:
        raise click.ClickException(str(error)) from None

    click.echo(f"已创建 {folder}")
    try:
        _open_role_folder(folder)
    except OSError as error:
        click.echo(f"无法自动打开角色目录，{error}", file=sys.stderr)


def import_role(archive: Path) -> None:
    try:
        folder = RoleLibrary().import_archive(archive)
    except (OSError, ValueError) as error:
        raise click.ClickException(str(error)) from None
    click.echo(f"已导入 {folder}")
    click.echo(f"启动时使用 --role {folder.name}")


def export_role(selector: str, archive: Path | None) -> None:
    try:
        library = RoleLibrary()
        if archive is None:
            role_id = library.resolve(selector).parent.name
            archive = Path(f"{role_id}.zip")
        output = library.export_archive(selector, archive)
    except (OSError, ValueError) as error:
        raise click.ClickException(str(error)) from None
    click.echo(f"已导出 {output}")


def list_roles() -> None:
    try:
        entries = RoleLibrary().list_entries()
    except (OSError, ValueError) as error:
        raise click.ClickException(str(error)) from None
    for role_id, name in entries:
        label = "（默认）" if role_id.casefold() == DEFAULT_ROLE_ID else ""
        click.echo(f"{role_id}\t{name}{label}")


def migrate_roles(path: Path) -> None:
    try:
        directories = (
            [path]
            if (path / "role.toml").is_file()
            else [
                p for p in path.iterdir() if p.is_dir() and not p.name.startswith(".")
            ]
        )
        changed = [
            directory for directory in directories if migrate_directory(directory)
        ]
    except (OSError, ValueError) as error:
        raise click.ClickException(str(error)) from None
    click.echo(
        f"已迁移 {len(changed)} 个角色为 role.json；原件保存在各角色的 .role-migration/*.bak。"
    )


def build_role_command() -> click.Group:
    archive_path = click.Path(dir_okay=False, path_type=Path)
    return click.Group(
        "role",
        help="创建、导入、导出和查看角色包",
        commands=[
            click.Command(
                "migrate",
                callback=migrate_roles,
                help="将旧角色一次性迁移为 JSON",
                params=[
                    click.Argument(
                        ["path"],
                        type=click.Path(exists=True, file_okay=False, path_type=Path),
                        default="roles",
                    )
                ],
            ),
            click.Command(
                "create",
                callback=create_role,
                help="创建角色配置并打开目录",
                params=[click.Argument(["name"], required=False)],
            ),
            click.Command(
                "import",
                callback=import_role,
                help="从 ZIP 导入角色包",
                params=[
                    click.Argument(
                        ["archive"],
                        type=click.Path(exists=True, dir_okay=False, path_type=Path),
                        required=True,
                    )
                ],
            ),
            click.Command(
                "export",
                callback=export_role,
                help="导出角色包，默认在当前目录用角色 ID 命名",
                params=[
                    click.Argument(["selector"], metavar="ROLE"),
                    click.Argument(["archive"], type=archive_path, required=False),
                ],
            ),
            click.Command("list", callback=list_roles, help="列出可选角色及角色 ID"),
        ],
    )
