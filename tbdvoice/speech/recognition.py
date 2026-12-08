"""VAD, cumulative previews, and complete-turn decoding on one local worker."""

import asyncio
from collections.abc import AsyncIterable, AsyncIterator, Callable
from contextlib import aclosing
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING, Protocol

import numpy as np

if TYPE_CHECKING:
    from sherpa_onnx import VoiceActivityDetector

ASR_SAMPLE_RATE = 16_000
DEFAULT_VAD_MODEL = Path(".tbdvoice/models/silero_vad.onnx")
DEFAULT_SILENCE_MS = 400
MAX_AUDIO_SECONDS = 30

_PCM_BYTES = 2
_SAMPLES_PER_MS = ASR_SAMPLE_RATE // 1000
_FRAME_BYTES = 40 * _SAMPLES_PER_MS * _PCM_BYTES
_VAD_WINDOW = 512
_VAD_LOOKBACK_SAMPLES = 320 * _SAMPLES_PER_MS
_LEFT_CONTEXT = 120 * _SAMPLES_PER_MS
_RIGHT_CONTEXT = 160 * _SAMPLES_PER_MS
_PREVIEW_INTERVAL = 480 * _SAMPLES_PER_MS
_EARLY_PREVIEW_INTERVAL = 320 * _SAMPLES_PER_MS
_LONG_TURN_SILENCE_MS = 1200
_GREETING_SILENCE_MS = 800
_QUESTION_SILENCE_MS = 800
_SHORT_QUESTION_SAMPLES = 2600 * _SAMPLES_PER_MS
_MID_TURN_PAUSE_SAMPLES = 240 * _SAMPLES_PER_MS
_MAX_CLIP_SAMPLES = MAX_AUDIO_SECONDS * ASR_SAMPLE_RATE
_HISTORY_BYTES = (_MAX_CLIP_SAMPLES + 7 * ASR_SAMPLE_RATE) * _PCM_BYTES
_BRIEF_RESPONSE_SAMPLES = 1200 * _SAMPLES_PER_MS
_BRIEF_GREETINGS = frozenset({"你好", "您好"})
_BRIEF_RESPONSES = frozenset(
    {
        "晚安",
        "再见",
        "拜拜",
        "谢谢",
        "不客气",
        "好的",
        "收到",
        "明白",
        "明白了",
        "知道了",
        "没问题",
        "对不起",
        "抱歉",
    }
)
_CONTINUATION_ENDS = (
    "，",
    ",",
    "、",
    "…",
    "...",
    "然后",
    "但是",
    "因为",
    "比如",
    "如果",
    "还有",
    "的话",
    "的时候",
)
_CONTINUATION_STARTS = ("因为", "如果", "虽然", "比如", "假如")
_QUESTION_LEAD_INS = frozenset(
    {"你知道吗", "你听说过吗", "你记得吗", "你还记得吗", "你为什么", "我为什么"}
)
_QUESTION_ENDS = (
    "吗",
    "是谁",
    "叫什么",
    "是什么",
    "找什么",
    "说什么",
    "看什么",
    "为什么",
    "怎么了",
    "在哪里",
    "在哪",
    "在哪儿",
    "几点",
    "哪天",
    "几号",
    "多少",
    "多久",
    "多远",
    "几岁",
)


def _is_short_question(text: str) -> bool:
    wording = "".join(text.split()).rstrip("。？！!?")
    if wording.endswith(_CONTINUATION_ENDS):
        return False
    wording = wording.rstrip(".")
    return (
        2 <= len(wording) <= 18
        and wording not in _QUESTION_LEAD_INS
        and not wording.startswith(_CONTINUATION_STARTS)
        and wording.endswith(_QUESTION_ENDS)
    )


class SpeechRecognizer(Protocol):
    async def transcribe(self, pcm: bytes, hotwords: tuple[str, ...]) -> str: ...


class ASRError(RuntimeError):
    """Local speech recognition is unavailable or misconfigured."""


# 将转写结果和边界时间作为不可变事件传递。
@dataclass(frozen=True, slots=True)
class Transcript:
    """A hypothesis with acoustic edge estimates on the capture timeline."""

    text: str
    is_final: bool
    end_time_ms: int | None = None
    start_time_ms: int | None = None


# 用不可变的起止采样点描述一段音频。
@dataclass(frozen=True, slots=True)
class _Span:
    start: int
    end: int


# 固定定稿需要的音频和实际语音范围。
@dataclass(frozen=True, slots=True)
class _FinalClip:
    audio: _Span
    speech: _Span

    def transcript(self, text: str) -> Transcript | None:
        if not text:
            return None
        return Transcript(
            text,
            True,
            round(self.speech.end / _SAMPLES_PER_MS),
            round(self.speech.start / _SAMPLES_PER_MS),
        )


# 用固定字段记录异步识别任务和采样范围。
@dataclass(slots=True)
class _Request:
    audio: _Span
    turn: int
    task: asyncio.Task[str]
    final: _FinalClip | None = None


def _load_vad(model: Path) -> "VoiceActivityDetector":
    from sherpa_onnx import VadModelConfig, VoiceActivityDetector

    if not model.is_file():
        raise ASRError(f"缺少本地 Silero VAD 权重：{model}")
    config = VadModelConfig()
    config.sample_rate = ASR_SAMPLE_RATE
    config.num_threads = 1
    config.silero_vad.model = str(model)
    config.silero_vad.window_size = _VAD_WINDOW
    config.silero_vad.threshold = 0.5
    config.silero_vad.min_speech_duration = 0.032
    # VAD reports candidate edges. The dialog silence budget is applied separately.
    config.silero_vad.min_silence_duration = 0.096
    return VoiceActivityDetector(config, buffer_size_in_seconds=60)


class _Capture:
    def __init__(self, vad: "VoiceActivityDetector", silence_ms: int):
        self.vad = vad
        self.silence_ms = silence_ms
        self.turn = 0
        self.position = 0
        self._pcm = bytearray()
        self._audio_floor = 0
        self._speech_start: int | None = None
        self._speech_end: int | None = None
        self._speaking = False
        self._continued = False

    def accept(self, pcm: bytes) -> bool:
        beginning = self._speech_start is None
        self._pcm.extend(pcm)
        excess = len(self._pcm) - _HISTORY_BYTES
        if excess > 0:
            del self._pcm[:excess]
        self.position += len(pcm) // _PCM_BYTES
        samples = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
        self.vad.accept_waveform(samples)
        speaking = self.vad.is_speech_detected()
        if (
            speaking
            and not self._speaking
            and self._speech_end is not None
            and self.position - self._speech_end >= _MID_TURN_PAUSE_SAMPLES
        ):
            self._continued = True
        self._speaking = speaking
        self._remember_speech_edges()
        if self._speaking and self._speech_start is None:
            self._speech_start = self.vad.current_segment.start
        if (
            self._speaking
            and self._speech_start is not None
            and self.position - self._speech_start >= _MAX_CLIP_SAMPLES
        ):
            raise ASRError(f"单轮语音超过 {MAX_AUDIO_SECONDS} 秒，请停顿后分段说。")
        return beginning and self._speech_start is not None

    def _remember_speech_edges(self) -> None:
        while not self.vad.empty():
            segment = self.vad.front
            samples = segment.samples
            if self._speech_start is None:
                self._speech_start = segment.start
            end = segment.start + len(samples)
            tail = np.abs(
                np.asarray(samples[-_VAD_LOOKBACK_SAMPLES:], dtype=np.float32)
            )
            if len(tail) > 2 * _VAD_WINDOW:
                # A recurrent VAD can lag the acoustic edge on a hard stop.
                floor = max(0.001, float(tail.max()) * 0.01)
                active = np.flatnonzero(tail >= floor)
                if len(active) and len(tail) - active[-1] >= 2 * _VAD_WINDOW:
                    end -= len(tail) - int(active[-1]) - 1
            self._speech_end = end
            self.vad.pop()

    def _audio_span(self, speech_start: int, end: int) -> _Span:
        start = max(self._audio_floor, speech_start - _LEFT_CONTEXT)
        if end - start > _MAX_CLIP_SAMPLES:
            # Sacrifice optional context first, never a voiced sample.
            start = min(speech_start, end - _MAX_CLIP_SAMPLES)
            end = min(end, start + _MAX_CLIP_SAMPLES)
        return _Span(start, end)

    def pcm(self, span: _Span) -> bytes:
        origin = self.position - len(self._pcm) // _PCM_BYTES
        if not origin <= span.start < span.end <= self.position:
            raise ASRError("本地识别需要的音频已超出录音缓存。")
        return bytes(
            self._pcm[
                (span.start - origin) * _PCM_BYTES : (span.end - origin) * _PCM_BYTES
            ]
        )

    def preview(self, last_audio: _Span | None, *, early: bool = False) -> _Span | None:
        start = self._speech_start
        if start is None:
            return None
        if self._speaking:
            previous_end = last_audio.end if last_audio is not None else start
            interval = (
                _EARLY_PREVIEW_INTERVAL
                if early and last_audio is None
                else _PREVIEW_INTERVAL
            )
            if self.position - previous_end < interval:
                return None
            span = self._audio_span(start, self.position)
        else:
            end = self._speech_end
            if end is None or self.position < end + _RIGHT_CONTEXT:
                return None
            span = self._audio_span(start, end + _RIGHT_CONTEXT)
        return span if span != last_audio else None

    def preview_transcript(self, text: str) -> Transcript:
        start = self._speech_start
        start_ms = round(start / _SAMPLES_PER_MS) if start is not None else None
        return Transcript(text, False, start_time_ms=start_ms)

    def endpoint(
        self, preview: tuple[_Span, str] | None, *, finished: bool
    ) -> _FinalClip | None:
        if finished:
            self.vad.flush()
            self._remember_speech_edges()
        start, end = self._speech_start, self._speech_end
        if (
            start is None
            or end is None
            or end <= start
            or (self._speaking and not finished)
        ):
            return None
        end = min(end, self.position)
        span = self._audio_span(start, min(self.position, end + _RIGHT_CONTEXT))
        required = max(self.silence_ms, _LONG_TURN_SILENCE_MS)
        # A short prefix can mislead. Relax the gate only when a preview already
        # decoded the identical, fully padded clip that would be finalized.
        if preview is not None and preview[0] == span and not self._continued:
            text = preview[1].rstrip("。？！.!?").replace(" ", "")
            if end - start <= _BRIEF_RESPONSE_SAMPLES:
                if text in _BRIEF_RESPONSES:
                    required = self.silence_ms
                elif text in _BRIEF_GREETINGS:
                    required = max(self.silence_ms, _GREETING_SILENCE_MS)
            if end - start <= _SHORT_QUESTION_SAMPLES and _is_short_question(
                preview[1]
            ):
                required = max(self.silence_ms, _QUESTION_SILENCE_MS)
        if not finished and self.position - end < required * _SAMPLES_PER_MS:
            return None
        self._audio_floor = span.end
        self._speech_start = self._speech_end = None
        self._continued = False
        self.turn += 1
        return _FinalClip(span, _Span(start, end))


async def _frames(audio: AsyncIterable[bytes]) -> AsyncIterator[bytes]:
    async for pcm in audio:
        if len(pcm) % _PCM_BYTES:
            raise ASRError("麦克风音频须由完整的 PCM16 样本组成。")
        for start in range(0, len(pcm), _FRAME_BYTES):
            yield pcm[start : start + _FRAME_BYTES]


async def stream_asr(
    audio: AsyncIterable[bytes],
    *,
    recognizer: SpeechRecognizer,
    vad_model: Path = DEFAULT_VAD_MODEL,
    silence_ms: int = DEFAULT_SILENCE_MS,
    hotwords: tuple[str, ...] = (),
    on_speech_start: Callable[[], None] | None = None,
    early_preview: Callable[[], bool] | None = None,
) -> AsyncIterator[Transcript]:
    """Yield latest cumulative previews and final recognition from local PCM16."""
    if not 200 <= silence_ms <= 6000:
        raise ValueError("ASR silence_ms must be between 200 and 6000")

    capture = _Capture(await asyncio.to_thread(_load_vad, vad_model), silence_ms)
    async with aclosing(_frames(audio)) as frames:
        frame: asyncio.Task[bytes | None] | None = asyncio.create_task(
            anext(frames, None)
        )
        request: _Request | None = None
        pending: _FinalClip | None = None
        preview: tuple[_Span, str] | None = None
        published = ""
        finished = False
        try:
            while frame is not None or request is not None:
                tasks = {
                    task for task in (frame, request.task if request else None) if task
                }
                await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)

                if request is not None and request.task.done():
                    completed, request = request, None
                    text = completed.task.result().strip()
                    if completed.final is not None:
                        if event := completed.final.transcript(text):
                            yield event
                    elif pending is not None and pending.audio == completed.audio:
                        finalized, pending = pending, None
                        if event := finalized.transcript(text):
                            yield event
                    elif completed.turn == capture.turn:
                        preview = completed.audio, text
                        if text and text != published:
                            published = text
                            yield capture.preview_transcript(text)

                if frame is not None and frame.done():
                    pcm = frame.result()
                    frame = None
                    if pcm is None:
                        finished = True
                    elif capture.accept(pcm) and on_speech_start is not None:
                        on_speech_start()

                if pending is None and (
                    final := capture.endpoint(preview, finished=finished)
                ):
                    old_preview, preview = preview, None
                    published = ""
                    if old_preview is not None and old_preview[0] == final.audio:
                        if event := final.transcript(old_preview[1]):
                            yield event
                    else:
                        pending = final

                if request is None:
                    if pending is not None:
                        final, pending = pending, None
                        request = _Request(
                            final.audio,
                            capture.turn,
                            asyncio.create_task(
                                recognizer.transcribe(
                                    capture.pcm(final.audio), hotwords
                                )
                            ),
                            final,
                        )
                    elif not finished and (
                        span := capture.preview(
                            preview[0] if preview else None,
                            early=early_preview is not None and early_preview(),
                        )
                    ):
                        request = _Request(
                            span,
                            capture.turn,
                            asyncio.create_task(
                                recognizer.transcribe(capture.pcm(span), hotwords)
                            ),
                        )

                # At most one finalized clip can wait behind the active request.
                if frame is None and pending is None and not finished:
                    frame = asyncio.create_task(anext(frames, None))
        finally:
            tasks = [
                task for task in (frame, request.task if request else None) if task
            ]
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
