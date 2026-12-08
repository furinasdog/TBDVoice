from __future__ import annotations

import asyncio
import json
from collections.abc import AsyncIterable, Awaitable, Callable
from time import monotonic
from typing import Any, Self
from uuid import uuid4

from websockets.asyncio.client import ClientConnection, connect
from websockets.exceptions import ConnectionClosed, WebSocketException
from websockets.protocol import State

DEFAULT_TTS_MODEL = "qwen-audio-3.1-tts-flash"
DEFAULT_TTS_VOICE = "longanhuan_v3.1"
TASK_START_TIMEOUT = 12
# Refresh a prepared task after a long wait before its first input.
PREPARED_TASK_TTL = 20


class TTSError(RuntimeError):
    pass


class StreamingTTS:
    """A reusable WebSocket for sequential Qwen-Audio-TTS or CosyVoice tasks."""

    def __init__(
        self,
        api_key: str,
        ws_url: str,
        model: str,
        voice: str,
        sample_rate: int = 24_000,
        *,
        workspace: str | None = None,
        use_system_proxy: bool = True,
    ) -> None:
        self._ws_url = ws_url
        self._headers = {"Authorization": f"Bearer {api_key}"}
        if workspace:
            self._headers["X-DashScope-WorkSpace"] = workspace
        self._model = model
        self._voice = voice
        self._sample_rate = sample_rate
        self._use_system_proxy = use_system_proxy
        self._connection: ClientConnection | None = None
        self._prepared_task: tuple[str, float] | None = None
        self._lock = asyncio.Lock()

    async def __aenter__(self) -> Self:
        await self._connect()
        return self

    async def __aexit__(self, *_: object) -> None:
        await self.close()

    async def close(self) -> None:
        async with self._lock:
            await self._disconnect()

    async def prepare(self) -> None:
        """Start a task early when possible. Synthesis can retry a failed warm-up."""
        async with self._lock:
            try:
                await self._prepare_task()
            except (OSError, WebSocketException, TTSError):
                await self._disconnect()
            except BaseException:
                await self._disconnect()
                raise

    async def synthesize(
        self,
        texts: AsyncIterable[str],
        on_audio: Callable[[bytes], Awaitable[None]],
    ) -> None:
        async with self._lock:
            try:
                connection, task_id = await self._prepare_task()
                self._prepared_task = None
                sender = asyncio.create_task(_send_texts(connection, task_id, texts))
                receiver = asyncio.create_task(
                    _receive_audio(connection, task_id, on_audio)
                )
                try:
                    await asyncio.gather(sender, receiver)
                finally:
                    for task in (sender, receiver):
                        if not task.done():
                            task.cancel()
                    await asyncio.gather(sender, receiver, return_exceptions=True)
            except BaseException:
                await self._disconnect()
                raise

    async def _connect(self) -> ClientConnection:
        if self._connection is None or self._connection.state is not State.OPEN:
            self._connection = await connect(
                self._ws_url,
                additional_headers=self._headers,
                proxy=True if self._use_system_proxy else None,
                compression=None,
                open_timeout=8,
                close_timeout=1,
            )
        return self._connection

    async def _disconnect(self) -> None:
        connection, self._connection = self._connection, None
        self._prepared_task = None
        if connection is not None:
            await connection.close()

    async def _prepare_task(self) -> tuple[ClientConnection, str]:
        if self._prepared_task is not None:
            task_id, started_at = self._prepared_task
            if (
                self._connection is not None
                and self._connection.state is State.OPEN
                and monotonic() - started_at < PREPARED_TASK_TTL
            ):
                return self._connection, task_id
            await self._disconnect()

        # A reused socket may have been closed by the server after idling.
        # Retrying before sending any text avoids replaying synthesis work.
        reused = self._connection is not None and self._connection.state is State.OPEN
        connection = await self._connect()
        try:
            task_id = await self._start_task(connection)
        except ConnectionClosed:
            if not reused:
                raise
            await self._disconnect()
            connection = await self._connect()
            task_id = await self._start_task(connection)
        self._prepared_task = (task_id, monotonic())
        return connection, task_id

    async def _start_task(self, connection: ClientConnection) -> str:
        task_id = str(uuid4())
        await _send(
            connection,
            task_id,
            "run-task",
            {
                "task_group": "audio",
                "task": "tts",
                "function": "SpeechSynthesizer",
                "model": self._model,
                "parameters": {
                    "text_type": "PlainText",
                    "voice": self._voice,
                    "format": "pcm",
                    "sample_rate": self._sample_rate,
                },
                "input": {},
            },
        )
        async with asyncio.timeout(TASK_START_TIMEOUT):
            while True:
                message = await connection.recv()
                if not isinstance(message, str):
                    raise TTSError("百炼语音合成在任务开始前返回了音频数据。")
                if _event(message, task_id) == "task-started":
                    return task_id


async def _send_texts(
    connection: ClientConnection,
    task_id: str,
    texts: AsyncIterable[str],
) -> None:
    sent_text = False
    async for text in texts:
        if text:
            await _send(connection, task_id, "continue-task", {"input": {"text": text}})
            sent_text = True
    await _send(
        connection,
        task_id,
        "finish-task",
        {"input": {} if sent_text else {"directive": "cancel"}},
    )


async def _receive_audio(
    connection: ClientConnection,
    task_id: str,
    on_audio: Callable[[bytes], Awaitable[None]],
) -> None:
    while True:
        async with asyncio.timeout(30):
            message = await connection.recv()
        if isinstance(message, bytes):
            if message:
                await on_audio(message)
        elif _event(message, task_id) == "task-finished":
            return


async def _send(
    connection: ClientConnection,
    task_id: str,
    action: str,
    payload: dict[str, Any],
) -> None:
    message = {
        "header": {"action": action, "task_id": task_id, "streaming": "duplex"},
        "payload": payload,
    }
    await connection.send(
        json.dumps(message, ensure_ascii=False, separators=(",", ":"))
    )


def _event(message: str, task_id: str) -> str:
    data = json.loads(message)
    header = data.get("header", {})
    event = header.get("event", "")
    if event in {"task-failed", "error"}:
        payload = data.get("payload", {})
        code = header.get("error_code", event)
        detail = header.get("error_message") or payload.get("message", "无错误详情")
        raise TTSError(f"百炼语音合成失败 [{code}] {detail}")
    if header.get("task_id") != task_id:
        raise TTSError("百炼语音合成返回的事件与当前任务不匹配。")
    return event
