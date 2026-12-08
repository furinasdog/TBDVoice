"""Click commands for the local voice dialogue client."""

import asyncio
import sys
from collections.abc import Callable, Coroutine, Sequence
from pathlib import Path
from typing import IO, Any, NoReturn

import click
import httpx
import sounddevice as sd
from websockets.exceptions import WebSocketException

from ._cli_runtime import (
    DialogueSettings,
    EnrollmentSettings,
    LoadKey,
    create_voice,
    resolve_role_config,
    role_voice_prefix,
    run_dialogue,
    voice_state_target,
)
from ._role_commands import build_role_command
from .providers.qwen.chat import DEFAULT_LLM_MODEL, api_key_from_file
from .providers.qwen.tts import DEFAULT_TTS_MODEL
from .roles import load_role
from .roles.library import reference_files
from .speech.funasr import DEFAULT_ASR_PROFILE
from .speech.recognition import DEFAULT_SILENCE_MS, DEFAULT_VAD_MODEL

_KEY_FILE = Path("key.txt")
_FILE_PATH = click.Path(dir_okay=False, path_type=Path)
_RUNTIME_ERRORS = (
    ExceptionGroup,
    OSError,
    RuntimeError,
    ValueError,
    TypeError,
    httpx.HTTPError,
    sd.PortAudioError,
    WebSocketException,
)


class _DefaultRunGroup(click.Group):
    """Treat empty input and bare options as the run command."""

    def parse_args(self, ctx: click.Context, args: list[str]) -> list[str]:
        if not args or (args[0].startswith("--") and args[0] != "--help"):
            args = ["run", *args]
        return super().parse_args(ctx, args)


class _CliRuntimeError(click.ClickException):
    def show(self, file: IO[Any] | None = None) -> None:
        if file is None:
            file = sys.stderr
        click.echo(f"错误：{self.format_message()}", file=file)


def _raise_runtime_error(error: BaseException, key: str = "") -> NoReturn:
    while isinstance(error, BaseExceptionGroup):
        error = error.exceptions[0]
    detail = str(error) or type(error).__name__
    if key:
        detail = detail.replace(key, "[已隐藏]")
    raise _CliRuntimeError(detail) from None


def _run_with_key(
    key_file: Path, operation: Callable[[LoadKey], Coroutine[Any, Any, None]]
) -> None:
    key = ""

    def load_key() -> str:
        nonlocal key
        if not key:
            key = api_key_from_file(key_file)
        return key

    try:
        asyncio.run(operation(load_key))
    except _RUNTIME_ERRORS as error:
        _raise_runtime_error(error, key)


def _device(value: str) -> int | str:
    return int(value) if value.isdecimal() else value


def run(key_file: Path, **options: Any) -> None:
    settings = DialogueSettings(**options)
    if settings.role is not None and settings.prompt is not None:
        raise click.UsageError("--role 和 --prompt 只能指定一个。")
    if settings.prompt_template is not None and settings.prompt is None:
        raise click.UsageError("--prompt-template 须与 --prompt 一起使用。")
    if settings.asr_hotwords is not None and settings.no_asr_hotwords:
        raise click.UsageError("--asr-hotwords 和 --no-asr-hotwords 只能指定一个。")
    _run_with_key(key_file, lambda load_key: run_dialogue(settings, load_key))


def enroll(
    key_file: Path,
    voice_state: Path | None,
    tts_model: str | None,
    prefix: str | None,
    references: tuple[Path, ...],
    role: str | None,
) -> None:
    if role is not None and voice_state is not None:
        raise click.UsageError("--role 和 --voice-state 只能指定一个。")
    try:
        config = resolve_role_config(role)
        profile = load_role(config)
    except _RUNTIME_ERRORS as error:
        _raise_runtime_error(error)
    state_path, role_id = voice_state_target(config, voice_state)
    settings = EnrollmentSettings(
        references=references or tuple(reference_files(config.parent)),
        voice_state=state_path,
        tts_model=tts_model or profile.tts_model or DEFAULT_TTS_MODEL,
        prefix=prefix or role_voice_prefix(profile.name),
        role_id=role_id,
    )
    _run_with_key(key_file, lambda load_key: create_voice(settings, load_key()))


def devices() -> None:
    try:
        click.echo(sd.query_devices())
    except _RUNTIME_ERRORS as error:
        _raise_runtime_error(error)


def _build_run_command() -> click.Command:
    return click.Command(
        "run",
        callback=run,
        help="打开麦克风并开始对话（默认命令）",
        params=[
            click.Option(
                ["--key-file"], type=_FILE_PATH, default=_KEY_FILE, help="API Key 文件"
            ),
            click.Option(["--voice-state"], type=_FILE_PATH, help="本地音色配置"),
            click.Option(["--tts-model"], help="语音合成模型"),
            click.Option(["--voice"], help="音色 ID，可直接使用已有音色"),
            click.Option(["--role"], metavar="ROLE", help="角色库中的 ID 或名称"),
            click.Option(
                ["--prompt"], type=_FILE_PATH, help="自定义角色提示词 UTF-8 文件"
            ),
            click.Option(
                ["--prompt-template"],
                type=click.Choice(["jinja2"]),
                help="为 --prompt 启用提示词模板",
            ),
            click.Option(
                ["--param", "prompt_parameters"],
                multiple=True,
                metavar="NAME=VALUE",
                help="覆盖模板参数，可重复指定",
            ),
            click.Option(["--llm-model"], default=DEFAULT_LLM_MODEL, show_default=True),
            click.Option(
                ["--max-tokens"],
                type=click.IntRange(min=1),
                default=180,
                help="每轮最大回复 token 数",
            ),
            click.Option(
                ["--history-turns"],
                type=click.IntRange(min=0),
                default=6,
                help="传入 LLM 的最近对话轮数",
            ),
            click.Option(
                ["--vad-model"],
                type=_FILE_PATH,
                default=DEFAULT_VAD_MODEL,
                help="本地 Silero VAD 权重",
            ),
            click.Option(
                ["--asr-hotwords"],
                type=_FILE_PATH,
                metavar="FILE",
                help="用自定义 UTF-8 词表，每行一个词",
            ),
            click.Option(["--no-asr-hotwords"], is_flag=True, help="关闭本地识别热词"),
            # Both aliases accept a path and use the default profile when given alone.
            click.Option(
                ["--asr-profile", "--asr-refiner"],
                type=_FILE_PATH,
                default=DEFAULT_ASR_PROFILE,
                flag_value=DEFAULT_ASR_PROFILE,
                is_flag=False,
                metavar="PROFILE",
                help="本地 Fun-ASR CUDA 运行环境及权重的 JSON 配置",
            ),
            click.Option(
                ["--silence-ms"],
                type=click.IntRange(200, 6000),
                default=DEFAULT_SILENCE_MS,
                help="停句的最短静音毫秒数，清楚的短问句至少等 800 ms，可能续说的输入至少等 1200 ms",
            ),
            click.Option(
                ["--input-device"],
                type=_device,
                metavar="DEVICE",
                help="麦克风编号或名称",
            ),
            click.Option(
                ["--output-device"],
                type=_device,
                metavar="DEVICE",
                help="扬声器编号或名称",
            ),
            click.Option(
                ["--direct-cloud"], is_flag=True, help="本次运行直连千问聊天及语音合成"
            ),
            click.Option(
                ["--timings"], is_flag=True, help="打印首字、首包及设备有声首帧"
            ),
        ],
    )


def _build_enroll_command() -> click.Command:
    return click.Command(
        "enroll",
        callback=enroll,
        help="上传参考音频并创建复刻音色",
        params=[
            click.Option(
                ["--key-file"], type=_FILE_PATH, default=_KEY_FILE, help="API Key 文件"
            ),
            click.Option(
                ["--voice-state"],
                type=_FILE_PATH,
                help="本地音色配置",
            ),
            click.Option(["--role"], metavar="ROLE", help="保存音色的角色"),
            click.Option(
                ["--tts-model"],
                help="语音合成模型",
            ),
            click.Option(["--prefix"], help="音色 ID 前缀"),
            click.Argument(["references"], type=_FILE_PATH, nargs=-1),
        ],
    )


cli = _DefaultRunGroup(
    name="tbdvoice",
    help="本地转写与千问流式角色对话。",
    context_settings={"help_option_names": ["-h", "--help"]},
    commands=[
        _build_run_command(),
        _build_enroll_command(),
        build_role_command(),
        click.Command("devices", callback=devices, help="列出音频设备及编号"),
    ],
)


def main(argv: Sequence[str] | None = None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
    try:
        result = cli.main(args=args, prog_name="tbdvoice", standalone_mode=False)
    except click.ClickException as error:
        # PortAudio initialization can invalidate Click's cached Windows stderr handle.
        error.show(file=sys.stderr)
        return error.exit_code
    except click.Abort:
        click.echo("已退出。")
        return 130
    return result if isinstance(result, int) else 0
