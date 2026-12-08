"""Connect local speech, a conversation and audio playback for one session."""

import asyncio
from collections.abc import AsyncIterator, Callable
from contextlib import aclosing
from dataclasses import dataclass
from difflib import SequenceMatcher
from pathlib import Path
from time import perf_counter
from typing import Protocol, Self

from ..speech.playback import LeadingSilenceTrimmer
from ..speech.recognition import (
    ASR_SAMPLE_RATE,
    DEFAULT_SILENCE_MS,
    DEFAULT_VAD_MODEL,
    SpeechRecognizer,
    Transcript,
    stream_asr,
)
from .conversation import Conversation, TextSink, TurnTiming


class ManagedRecognizer(SpeechRecognizer, Protocol):
    async def start(self) -> None: ...

    async def close(self) -> None: ...


class AudioInput(Protocol):
    # 只读提供录音起点，供会话换算语音时间。
    @property
    def capture_origin(self) -> float | None: ...

    def __aiter__(self) -> AsyncIterator[bytes]: ...

    async def __aenter__(self) -> Self: ...

    async def __aexit__(self, *_: object) -> None: ...


class AudioOutput(Protocol):
    # 只读提供输出采样率，供会话处理 PCM。
    @property
    def sample_rate(self) -> int: ...

    # 只读提供设备首次播放有声样本的时间。
    @property
    def first_audible_at(self) -> float | None: ...

    async def write(self, pcm: bytes) -> None: ...

    async def drain(self) -> None: ...

    def discard(self) -> float: ...

    def suppress_echo(self, pcm: bytes, captured_at: float) -> bytes: ...

    async def __aenter__(self) -> Self: ...

    async def __aexit__(self, *_: object) -> None: ...


# 固定一组界面回调，供整个会话复用。
@dataclass(frozen=True, slots=True)
class SessionEvents:
    """Callbacks for presenting the session without coupling it to a UI."""

    ready: Callable[[], None]
    transcript: Callable[[Transcript], None]
    reply_started: Callable[[], None]
    reply_text: TextSink
    reply_finished: Callable[[TurnTiming, float | None, float], None]
    reply_interrupted: Callable[[float | None], None] | None = None


# 把同一轮的定稿和计时对象配对放进队列。
@dataclass(frozen=True, slots=True)
class _FinalizedTurn:
    transcript: Transcript
    timing: TurnTiming


class _ActiveReply:
    def __init__(self, turn: _FinalizedTurn) -> None:
        self.turn = turn
        self.started_at = perf_counter()
        self.ended_at: float | None = None
        self.text = ""
        self.echo_text = ""
        self.interrupted = False


_FILLER = "嗯啊哦呃唔额欸诶哎哈"
_BACKCHANNELS = {"好的", "对对", "是是", "是的", "明白", "收到"}
_STOP_WORDS = {
    "停",
    "喂",
    "等等",
    "等下",
    "先等",
    "停下",
    "暂停",
    "不对",
    "别说",
    "我来",
}


def _speech_text(text: str) -> str:
    return "".join(char for char in text.casefold() if char.isalnum())


def _is_interruption(transcript: Transcript, echo_text: str) -> bool:
    words = _speech_text(transcript.text).strip(_FILLER)
    min_length = 2 if transcript.is_final else 3
    if words in _BACKCHANNELS or (words not in _STOP_WORDS and len(words) < min_length):
        return False
    spoken = _speech_text(echo_text)
    if words in spoken:
        return False
    # Residual room echo can transcribe with a few words missing or changed.
    overlap = SequenceMatcher(None, words, spoken, autojunk=False).find_longest_match()
    return overlap.size < 4 or overlap.size < len(words) * 0.8


async def run_voice_session(
    conversation: Conversation,
    recognizer: ManagedRecognizer,
    microphone: AudioInput,
    player: AudioOutput,
    events: SessionEvents,
    *,
    vad_model: Path = DEFAULT_VAD_MODEL,
    silence_ms: int = DEFAULT_SILENCE_MS,
) -> None:
    """Listen continuously and cancel an active reply when the user speaks over it."""
    pending_turns: asyncio.Queue[_FinalizedTurn | None] = asyncio.Queue(maxsize=1)
    synthesis_ready = asyncio.Event()
    active_reply: _ActiveReply | None = None
    previous_reply: _ActiveReply | None = None
    reply_task: asyncio.Task[None] | None = None

    async def capture_audio() -> AsyncIterator[bytes]:
        await recognizer.start()
        async with microphone:
            events.ready()
            captured_bytes = 0
            async for pcm in microphone:
                origin = microphone.capture_origin
                captured_at = (
                    origin + captured_bytes / (2 * ASR_SAMPLE_RATE)
                    if origin is not None
                    else perf_counter() - len(pcm) / (2 * ASR_SAMPLE_RATE)
                )
                captured_bytes += len(pcm)
                yield player.suppress_echo(pcm, captured_at)

    async def listen(group: asyncio.TaskGroup) -> None:
        def prepare_on_speech() -> None:
            if active_reply is None and synthesis_ready.is_set():
                group.create_task(conversation.tts.prepare())
                group.create_task(conversation.llm.preconnect())

        async with (
            aclosing(capture_audio()) as audio,
            aclosing(
                stream_asr(
                    audio,
                    recognizer=recognizer,
                    vad_model=vad_model,
                    silence_ms=silence_ms,
                    hotwords=conversation.role.hotwords,
                    on_speech_start=prepare_on_speech,
                    early_preview=lambda: (
                        active_reply is not None and not active_reply.interrupted
                    ),
                )
            ) as transcripts,
        ):
            async for transcript in transcripts:
                if conversation.exit_requested:
                    return
                origin = microphone.capture_origin
                start_ms = transcript.start_time_ms
                started_at = (
                    origin + start_ms / 1000
                    if origin is not None and start_ms is not None
                    else None
                )
                reply = active_reply
                if (
                    started_at is not None
                    and previous_reply is not None
                    and previous_reply.ended_at is not None
                    and previous_reply.started_at
                    <= started_at
                    <= previous_reply.ended_at
                ):
                    reply = previous_reply
                if (
                    reply is not None
                    and not reply.interrupted
                    and not _is_interruption(transcript, reply.echo_text)
                ):
                    continue
                if (
                    reply is not None
                    and not reply.interrupted
                    and reply is active_reply
                    and reply_task is not None
                    and not reply_task.done()
                ):
                    reply.interrupted = True
                    reply_task.cancel()
                    stopped_at = player.discard()
                    conversation.record_interruption(reply.turn.transcript.text)
                    if events.reply_interrupted is not None:
                        delay = (
                            max(0.0, stopped_at - started_at)
                            if started_at is not None
                            else None
                        )
                        events.reply_interrupted(delay)
                if not transcript.is_final:
                    events.transcript(transcript)
                    continue

                speech_ended_at = None
                capture_origin = microphone.capture_origin
                if capture_origin is not None and transcript.end_time_ms is not None:
                    speech_ended_at = capture_origin + transcript.end_time_ms / 1000
                timing = TurnTiming(
                    finalized_at=perf_counter(), speech_ended_at=speech_ended_at
                )
                await pending_turns.put(_FinalizedTurn(transcript, timing))
        await pending_turns.put(None)

    async def play_turn(reply: _ActiveReply) -> None:
        turn = reply.turn
        events.transcript(turn.transcript)
        trimmer = LeadingSilenceTrimmer(player.sample_rate, keep_ms=5, max_trim_ms=750)

        def show_text(text: str) -> None:
            if not reply.text:
                events.reply_started()
            reply.text += text
            events.reply_text(text)

        async def play_audio(pcm: bytes) -> None:
            trimmed_pcm = trimmer.feed(pcm)
            if trimmed_pcm:
                await player.write(trimmed_pcm)
                # Model text can arrive long before anyone can hear it.
                reply.echo_text = reply.text

        text = await conversation.respond(
            turn.transcript.text, turn.timing, show_text, play_audio, remember=False
        )
        trimmer.finish()
        await player.drain()
        conversation.record_turn(turn.transcript.text, text)
        if text:
            events.reply_finished(
                turn.timing,
                player.first_audible_at,
                trimmer.trimmed_samples * 1000 / player.sample_rate,
            )

    async def play_replies() -> None:
        nonlocal active_reply, previous_reply, reply_task
        async with conversation.tts:
            synthesis_ready.set()
            while (turn := await pending_turns.get()) is not None:
                reply = _ActiveReply(turn)
                active_reply = reply
                reply_task = asyncio.create_task(play_turn(reply))
                try:
                    await reply_task
                except asyncio.CancelledError:
                    task = asyncio.current_task()
                    if not reply.interrupted or (
                        task is not None and task.cancelling()
                    ):
                        raise
                finally:
                    reply.ended_at = perf_counter()
                    previous_reply = reply
                    active_reply = None
                    reply_task = None
                if conversation.exit_requested:
                    return

    try:
        async with player, asyncio.TaskGroup() as group:
            group.create_task(conversation.llm.preconnect())
            listener = group.create_task(listen(group))
            await play_replies()
            listener.cancel()
    finally:
        await recognizer.close()
