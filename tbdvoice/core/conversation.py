"""Stream text replies and their audio while keeping bounded dialogue history."""

import asyncio
from collections import deque
from collections.abc import (
    AsyncGenerator,
    AsyncIterable,
    AsyncIterator,
    Awaitable,
    Callable,
    Sequence,
)
from contextlib import aclosing
from dataclasses import dataclass
from time import perf_counter
from typing import Protocol, Self

import regex

from ..roles import RoleProfile

TextSink = Callable[[str], None]
AudioSink = Callable[[bytes], Awaitable[None]]
SENTENCE_END = frozenset("。！？!?")
EXIT_MARKER = "<exit>"
_DEFAULT_DIALOGUE_PROMPT = (
    "你和熟人正在语音聊天。用第一人称和角色自己的口吻接住对方这一句。寒暄、接话通常一句就够。"
    "问了两件事就各答一句。对方明确想听经过时再展开。答完可以停住，不用提个问题续场。"
    "听到抱怨时给一句自己的反应。对方想要主意时再给一个实在的办法。"
    "\n角色所知以人物近况和会话里明确设定的情境为准。"
    "问人近况时，先说已知去向，再挑一件相关的小事。问旧事就说对方问到的那一段。"
    "对方问某人是不是在做某事，缺少消息就说没留意，别猜，也别把他的猜测当成新设定。"
    "时间变量用来回答时间问题。遇到问候就问候，不校正对方的招呼。"
    "\n听见‘都弄完了’，可以接‘那总算能歇会儿了’。听见‘她已经出门了吗’，"
    "没消息就接‘我没留意她出没出门’。按当下的话题和角色口吻组织对白。"
)
_DEFAULT_OUTPUT_PROMPT = (
    "只输出能直接朗读的原创简体中文对白。人物称呼采用角色资料里给出的语音用名。"
    "省略 emoji、颜文字、Markdown、动作及旁白。"
    "对方要求附加表情符号时，直接说他要聊的内容。"
)
_EXIT_INSTRUCTIONS = (
    "语音会话由你决定何时结束。如果认为现在该结束，请在回复最后输出精确的标记 "
    f"{EXIT_MARKER}。可以先说一句自然的告别，再另起一行输出标记。"
    "单独说‘再见’且没有接着提问，通常是在告别。仍在提问、只想打断当前回复、"
    "讨论告别或引用他人话语时继续对话。退出标记是对白格式的唯一例外。"
)
_INTERRUPTED = "（回复被用户打断。）"
_CORRECTION_INSTRUCTION = (
    "\n\n上一轮回复被打断。当前用户消息中的「当前输入」决定这轮要回答的内容。"
    "用户改正主题、时间、地点或人物时，直接回答更正后的问题。"
    "前一问题只用于补足当前输入省略的细节。信息不足时，说明具体哪一点不确定。"
)
_EMOJI = regex.compile(
    r"[#*0-9]\ufe0f?\u20e3"
    r"|[\p{Emoji_Presentation}\p{Extended_Pictographic}"
    r"\u200d\u20e3\ufe0e\ufe0f\U000e0020-\U000e007f]"
)
_KEYCAP_PREFIX = regex.compile(r"[#*0-9]\ufe0f?\Z")


class TextModel(Protocol):
    async def preconnect(self) -> None: ...

    def reply(
        self, messages: Sequence[dict[str, str]]
    ) -> AsyncGenerator[str, None]: ...


class Synthesizer(Protocol):
    async def __aenter__(self) -> Self: ...

    async def __aexit__(self, *_: object) -> None: ...

    async def prepare(self) -> None: ...

    async def synthesize(
        self, texts: AsyncIterable[str], on_audio: AudioSink
    ) -> None: ...


class _ReplySpeech:
    """Hide exit markers, including markers split across stream chunks."""

    def __init__(self) -> None:
        self.pending = ""
        self.ends_with_exit = False

    def feed(self, delta: str) -> str:
        text = self.pending + delta
        self.pending = ""
        for length in range(min(len(text), len(EXIT_MARKER) - 1), 0, -1):
            if EXIT_MARKER.startswith(text[-length:]):
                self.pending = text[-length:]
                text = text[:-length]
                break
        before, marker, after = text.rpartition(EXIT_MARKER)
        if marker:
            self.ends_with_exit = not (after + self.pending).strip()
            return before.replace(EXIT_MARKER, "") + after
        if text.strip() or self.pending:
            self.ends_with_exit = False
        return text


class _EmojiFilter:
    """Remove emoji from a reply before display and synthesis."""

    def __init__(self) -> None:
        self._pending = ""

    def feed(self, delta: str) -> str:
        text = self._pending + delta
        self._pending = ""
        # Keep only a possible keycap prefix until the next chunk or stream end.
        suffix = _KEYCAP_PREFIX.search(text)
        if suffix is not None:
            self._pending = suffix[0]
            text = text[: suffix.start()]
        return _EMOJI.sub("", text)

    def finish(self) -> str:
        return _EMOJI.sub("", self._pending)


# 固定计时字段，让各阶段依次补写时间戳。
@dataclass(slots=True)
class TurnTiming:
    finalized_at: float
    speech_ended_at: float | None = None
    llm_started_at: float | None = None
    first_text_at: float | None = None
    first_audio_at: float | None = None
    first_sentence_at: float | None = None

    def summary(self, first_audible_at: float | None = None) -> str:
        milestones: list[str] = []
        for label, start, end in (
            ("估计停句→转写定稿", self.speech_ended_at, self.finalized_at),
            ("LLM 首字", self.llm_started_at, self.first_text_at),
            ("首句→首包", self.first_sentence_at, self.first_audio_at),
            ("定稿→首包", self.finalized_at, self.first_audio_at),
            ("估计停句→首包", self.speech_ended_at, self.first_audio_at),
            ("定稿→设备有声首帧", self.finalized_at, first_audible_at),
            ("估计停句→设备有声首帧", self.speech_ended_at, first_audible_at),
        ):
            if start is not None and end is not None and end >= start:
                milestones.append(f"{label} {(end - start) * 1000:.0f} ms")
        return "  ".join(milestones)


class Conversation:
    """Coordinate the language model and synthesizer for one speaker."""

    def __init__(
        self,
        llm: TextModel,
        tts: Synthesizer,
        role: RoleProfile,
        history_turns: int = 6,
    ) -> None:
        if history_turns < 0:
            raise ValueError("对话轮数不得为负数。")
        if not role.prompt.strip():
            raise ValueError("角色提示词为空。")
        self.llm = llm
        self.tts = tts
        self.role = role
        dialogue = role.prompt_overrides.get("dialogue", _DEFAULT_DIALOGUE_PROMPT)
        output = role.prompt_overrides.get("output", _DEFAULT_OUTPUT_PROMPT)
        self.system = {
            "role": "system",
            "content": (
                f"## 对话方式\n{dialogue}\n\n## 输出\n{output}\n\n"
                f"## 会话结束\n{_EXIT_INSTRUCTIONS}\n\n## 角色资料\n{role.prompt}"
            ),
        }
        self.history: deque[dict[str, str]] = deque(maxlen=history_turns * 2)
        self.exit_requested = False
        self._interrupted_question: str | None = None

    async def respond(
        self,
        text: str,
        timing: TurnTiming,
        show_text: TextSink,
        play_audio: AudioSink,
        *,
        remember: bool = True,
    ) -> str:
        """Stream a reply and record the turn after synthesis succeeds."""
        messages = self._reply_messages(text)
        text_queue: asyncio.Queue[str | None] = asyncio.Queue(maxsize=32)
        reply_parts: list[str] = []
        had_model_text = False

        async def publish(text: str) -> None:
            if not text or (not reply_parts and not text.strip()):
                return
            if timing.first_text_at is None:
                timing.first_text_at = perf_counter()
            if timing.first_sentence_at is None and not SENTENCE_END.isdisjoint(text):
                timing.first_sentence_at = perf_counter()
            reply_parts.append(text)
            show_text(text)
            await text_queue.put(text)

        async def stream_model_reply() -> None:
            nonlocal had_model_text
            timing.llm_started_at = perf_counter()
            speech = _ReplySpeech()
            emoji = _EmojiFilter()
            async with aclosing(self.llm.reply(messages)) as stream:
                async for delta in stream:
                    spoken = speech.feed(delta)
                    had_model_text = had_model_text or bool(spoken.strip())
                    await publish(emoji.feed(spoken))
            self.exit_requested = speech.ends_with_exit
            if speech.pending:
                had_model_text = True
                await publish(emoji.feed(speech.pending))
            await publish(emoji.finish())
            await text_queue.put(None)

        async def on_synthesized_audio(pcm: bytes) -> None:
            if timing.first_audio_at is None:
                timing.first_audio_at = perf_counter()
            await play_audio(pcm)

        async def speak() -> None:
            first = await text_queue.get()
            if first is None:
                return

            async def text_deltas() -> AsyncIterator[str]:
                yield first
                while (delta := await text_queue.get()) is not None:
                    yield delta

            await self.tts.synthesize(text_deltas(), on_synthesized_audio)

        # The session prewarms TTS at speech onset. A silent exit needs no audio.
        async with asyncio.TaskGroup() as group:
            group.create_task(stream_model_reply())
            group.create_task(speak())
        reply = "".join(reply_parts)
        if not self.exit_requested and not had_model_text:
            raise RuntimeError("语言模型返回了空回复。")
        if reply.strip() and timing.first_audio_at is None:
            raise RuntimeError("语音合成未返回音频。")
        if remember:
            self.record_turn(text, reply)
        return reply

    def record_turn(self, question: str, reply: str) -> None:
        self._interrupted_question = None
        if not reply.strip():
            return
        self.history.extend(
            (
                {"role": "user", "content": question},
                {"role": "assistant", "content": reply},
            )
        )

    def record_interruption(self, question: str) -> None:
        self.record_turn(question, _INTERRUPTED)
        self._interrupted_question = question

    def _reply_messages(self, text: str) -> list[dict[str, str]]:
        user = {"role": "user", "content": text}
        if self._interrupted_question is None:
            return [self.system, *self.history, user]

        system = {
            "role": "system",
            "content": self.system["content"] + _CORRECTION_INSTRUCTION,
        }
        history = list(self.history)
        if history:
            user["content"] = (
                f"前一问题：{self._interrupted_question}\n当前输入：{text}"
            )
            history = history[:-2]
        else:
            user["content"] = f"当前输入：{text}"
        return [system, *history, user]
