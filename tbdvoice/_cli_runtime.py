"""Assemble voice sessions and render their events in the terminal."""

import sys
from collections.abc import Callable
from dataclasses import dataclass, replace
from pathlib import Path

import click
import httpx

from ._startup_progress import FunAsrStartupProgress
from .core.conversation import Conversation, TurnTiming
from .core.session import SessionEvents, run_voice_session
from .providers.qwen.chat import API_ORIGIN, CHAT_LIMITS, INFERENCE_URL, ChatClient
from .providers.qwen.enrollment import (
    VOICE_ENROLLMENT_PATH,
    enroll_voice,
    wait_for_voice,
)
from .providers.qwen.tts import DEFAULT_TTS_MODEL, StreamingTTS
from .roles import RoleProfile, load_role, read_prompt, render_role_prompts
from .roles.library import DEFAULT_ROLE_ID, RoleLibrary, reference_files
from .roles.voices import (
    DEFAULT_VOICE_STATE,
    VoiceRecord,
    VoiceRegistrationLock,
    read_voice_state,
    save_voice_state,
)
from .speech.audio import Microphone, PcmPlayer
from .speech.funasr import FunAsr

VOICE_ENROLLMENT_URL = API_ORIGIN + VOICE_ENROLLMENT_PATH
LoadKey = Callable[[], str]


# 自动生成构造方法，保存一轮会话启动时确定的参数。
@dataclass(frozen=True, slots=True)
class DialogueSettings:
    voice_state: Path | None
    tts_model: str | None
    voice: str | None
    role: str | None
    prompt: Path | None
    llm_model: str
    max_tokens: int
    history_turns: int
    vad_model: Path
    asr_hotwords: Path | None
    no_asr_hotwords: bool
    asr_profile: Path
    silence_ms: int
    input_device: int | str | None
    output_device: int | str | None
    direct_cloud: bool
    timings: bool
    prompt_template: str | None = None
    prompt_parameters: tuple[str, ...] = ()


# 把一次音色注册所需的参数作为不可变记录传给异步执行函数。
@dataclass(frozen=True, slots=True)
class EnrollmentSettings:
    references: tuple[Path, ...]
    voice_state: Path
    tts_model: str
    prefix: str
    role_id: str | None = None


def resolve_role_config(selector: str | None) -> Path:
    return RoleLibrary().resolve(DEFAULT_ROLE_ID if selector is None else selector)


def voice_state_target(config: Path, override: Path | None) -> tuple[Path, str | None]:
    path = override or DEFAULT_VOICE_STATE
    role_id = (
        config.parent.name if path.resolve() == DEFAULT_VOICE_STATE.resolve() else None
    )
    return path, role_id


def _load_dialogue_role(settings: DialogueSettings) -> tuple[RoleProfile, Path]:
    config = resolve_role_config(settings.role)
    if settings.prompt is None:
        role = load_role(config)
    else:
        prompt = read_prompt(settings.prompt.read_text(encoding="utf-8-sig"))
        role = RoleProfile("角色", prompt, prompt_template=settings.prompt_template)

    parameters = {}
    for item in settings.prompt_parameters:
        name, separator, value = item.partition("=")
        if not separator or not name.isidentifier():
            raise ValueError(f"--param 须使用 NAME=VALUE 格式：{item!r}")
        parameters[name] = value
    role = render_role_prompts(role, parameters=parameters)

    if settings.asr_hotwords is not None:
        lines = settings.asr_hotwords.read_text(encoding="utf-8-sig").splitlines()
        hotwords = tuple(line.strip() for line in lines if line.strip())
        role = replace(role, hotwords=hotwords)
    if settings.no_asr_hotwords:
        role = replace(role, hotwords=())
    return role, config


def role_voice_prefix(name: str) -> str:
    return (
        "".join(c.lower() for c in name if c.isascii() and c.isalnum())[:10] or "role"
    )


async def _resolve_voice(
    settings: DialogueSettings,
    role: RoleProfile,
    config: Path,
    load_key: LoadKey,
) -> VoiceRecord:
    model = settings.tts_model or role.tts_model
    if settings.voice:
        return VoiceRecord(model or DEFAULT_TTS_MODEL, settings.voice)
    inline_model = role.tts_model or DEFAULT_TTS_MODEL
    if role.voice and settings.voice_state is None and model in (None, inline_model):
        return VoiceRecord(inline_model, role.voice)

    target, role_id = voice_state_target(config, settings.voice_state)
    source = target
    source_role_id = role_id
    record = read_voice_state(source, model, role_id=source_role_id)
    if record is None and settings.voice_state is None and role.voice_state is not None:
        source = role.voice_state
        source_role_id = None
        record = read_voice_state(source, model)
    if record is not None:
        if not record.pending:
            return record
        with VoiceRegistrationLock(source):
            record = read_voice_state(source, record.model, role_id=source_role_id)
            if record is None:
                raise ValueError(f"音色配置已移除，请重新启动：{source}")
            return await _finish_voice(source, record, load_key(), source_role_id)

    model = model or DEFAULT_TTS_MODEL
    references = tuple(reference_files(config.parent))
    if references:
        click.echo("参考音频 " + "、".join(path.name for path in references))
    if not click.confirm(
        f"角色「{role.name}」在 {model} 尚未注册音色。"
        "是否将参考音频上传至阿里云创建音色？",
        default=False,
    ):
        raise ValueError("已取消音色上传。配置已有音色后即可启动对话。")
    if not references:
        reference = click.prompt(
            "参考音频路径", type=click.Path(exists=True, dir_okay=False, path_type=Path)
        )
        references = (reference,)
    enrollment = EnrollmentSettings(
        references=references,
        voice_state=target,
        tts_model=model,
        prefix=role_voice_prefix(role.name),
        role_id=role_id,
    )
    return await _register_voice(enrollment, load_key(), reuse_saved=True)


class _TerminalCaptions:
    def __init__(self) -> None:
        self._length = 0
        self._interactive = sys.stdout.isatty()

    def show(self, text: str, final: bool) -> None:
        label = f"你：{text}"
        if self._interactive:
            print("\r" + " " * (self._length * 2) + "\r", end="")
            self._length = 0 if final else len(label)
        print(label, end="\n" if final or not self._interactive else "", flush=True)

    def finish(self) -> None:
        if self._length:
            print(flush=True)
            self._length = 0


async def run_dialogue(settings: DialogueSettings, load_key: LoadKey) -> None:
    role, config = _load_dialogue_role(settings)
    voice = await _resolve_voice(settings, role, config, load_key)
    key = load_key()
    # Use Python's stderr after PortAudio has initialized the console.
    progress = FunAsrStartupProgress(sys.stderr)
    recognizer = FunAsr(settings.asr_profile, on_progress=progress.report)
    microphone = Microphone(device=settings.input_device)
    player = PcmPlayer(device=settings.output_device)
    use_system_proxy = not settings.direct_cloud
    tts = StreamingTTS(
        key, INFERENCE_URL, voice.model, voice.voice, use_system_proxy=use_system_proxy
    )
    captions = _TerminalCaptions()

    def reply_finished(
        timing: TurnTiming, playback: float | None, trimmed_ms: float
    ) -> None:
        print(flush=True)
        if settings.timings:
            summary = timing.summary(playback)
            if trimmed_ms:
                summary += f"  缩短前导静音 {trimmed_ms:.0f} ms"
            print(summary, flush=True)

    def reply_interrupted(delay: float | None) -> None:
        if settings.timings and delay is not None:
            print(f"\n已打断回复，估计插话→停播 {delay * 1000:.0f} ms", flush=True)
        else:
            print("\n已打断回复。", flush=True)

    events = SessionEvents(
        ready=lambda: print(
            "开始录音，停顿后自动提交。回复时可以插话。按 Ctrl+C 退出。", flush=True
        ),
        transcript=lambda event: captions.show(event.text, final=event.is_final),
        reply_started=lambda: print(f"{role.name}：", end="", flush=True),
        reply_text=lambda text: print(text, end="", flush=True),
        reply_finished=reply_finished,
        reply_interrupted=reply_interrupted,
    )

    async with httpx.AsyncClient(
        timeout=httpx.Timeout(30, connect=8),
        limits=CHAT_LIMITS,
        trust_env=use_system_proxy,
    ) as http:
        chat = ChatClient(http, key, settings.llm_model, settings.max_tokens)
        conversation = Conversation(chat, tts, role, settings.history_turns)
        try:
            with progress:
                await run_voice_session(
                    conversation,
                    recognizer,
                    microphone,
                    player,
                    events,
                    vad_model=settings.vad_model,
                    silence_ms=settings.silence_ms,
                )
        finally:
            captions.finish()


async def _finish_voice(
    path: Path, record: VoiceRecord, key: str, role_id: str | None
) -> VoiceRecord:
    if not record.pending:
        return record
    click.echo(f"正在确认音色是否就绪 {path}")
    await wait_for_voice(key, VOICE_ENROLLMENT_URL, record.voice)
    ready = replace(record, pending=False)
    save_voice_state(path, ready, role_id=role_id)
    return ready


async def create_voice(settings: EnrollmentSettings, key: str) -> None:
    await _register_voice(settings, key)


async def _register_voice(
    settings: EnrollmentSettings, key: str, *, reuse_saved: bool = False
) -> VoiceRecord:
    path = settings.voice_state
    with VoiceRegistrationLock(path):
        record = read_voice_state(path, settings.tts_model, role_id=settings.role_id)
        if record is not None:
            if not reuse_saved and not record.pending:
                raise ValueError(f"{settings.tts_model} 已有音色配置：{path}。")
            return await _finish_voice(path, record, key, settings.role_id)
        if not settings.references:
            raise ValueError("请指定参考音频文件，或将音频放入角色的 references 目录。")

        def record_id(voice_id: str) -> None:
            # 保存已分配的 ID。查询超时后可继续等待同一个音色。
            save_voice_state(
                path,
                VoiceRecord(settings.tts_model, voice_id, pending=True),
                role_id=settings.role_id,
            )
            click.echo(f"音色 ID 已写入 {path}，正在等待服务端就绪。")

        voice_id = await enroll_voice(
            key,
            VOICE_ENROLLMENT_URL,
            settings.tts_model,
            settings.prefix,
            settings.references,
            on_created=record_id,
        )
        record = VoiceRecord(settings.tts_model, voice_id)
        save_voice_state(path, record, role_id=settings.role_id)
        click.echo("音色已就绪。")
        return record
