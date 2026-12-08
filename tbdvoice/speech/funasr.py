"""Persistent local Fun-ASR inference with an isolated CUDA environment."""

import asyncio
import base64
import json
import os
import subprocess
import sys
from collections.abc import Callable
from contextlib import suppress
from pathlib import Path

from ._funasr_worker import (
    MAX_AUDIO_SECONDS,
    MAX_PCM_BYTES,
    MAX_REQUEST_BYTES,
    SAMPLE_BYTES,
)

DEFAULT_ASR_PROFILE = Path(".tbdvoice/asr-refiner.json")
STARTUP_TIMEOUT_SECONDS = 90
REQUEST_TIMEOUT_SECONDS = 15

_WORKER_ENV = frozenset(
    {
        "APPDATA",
        "COMSPEC",
        "CUDA_CACHE_PATH",
        "CUDA_PATH",
        "CUDA_VISIBLE_DEVICES",
        "HOME",
        "HOMEDRIVE",
        "HOMEPATH",
        "LD_LIBRARY_PATH",
        "LOCALAPPDATA",
        "LOGNAME",
        "PATH",
        "PATHEXT",
        "SYSTEMROOT",
        "TEMP",
        "TMP",
        "TMPDIR",
        "USER",
        "USERNAME",
        "USERPROFILE",
        "WINDIR",
    }
)


class FunAsrError(RuntimeError):
    """The local CUDA recognizer or its subprocess protocol failed."""


class FunAsr:
    """Run one local transcription at a time on a prewarmed CUDA model."""

    def __init__(
        self,
        profile: Path = DEFAULT_ASR_PROFILE,
        *,
        on_progress: Callable[[str], None] | None = None,
    ) -> None:
        values = json.loads(profile.read_text(encoding="utf-8-sig"))
        if not isinstance(values, dict):
            raise TypeError(f"Fun-ASR 配置须为 JSON 对象：{profile}")
        model_dir = values.get("model_dir")
        if not isinstance(model_dir, str) or not model_dir.strip():
            raise ValueError(f"Fun-ASR 配置缺少 model_dir：{profile}")
        python = values.get("python", sys.executable)
        if not isinstance(python, str) or not python.strip():
            raise ValueError(f"Fun-ASR 配置中的 python 路径无效：{profile}")
        self._python = (profile.parent / Path(python).expanduser()).resolve()
        self._model = (profile.parent / Path(model_dir).expanduser()).resolve()
        if not self._python.is_file():
            raise ValueError(f"找不到 Fun-ASR 的 Python 解释器：{self._python}")
        if not self._model.is_dir():
            raise ValueError(f"找不到 Fun-ASR 的本地模型目录：{self._model}")
        self._process: asyncio.subprocess.Process | None = None
        self._ready = False
        self._lock = asyncio.Lock()
        self._on_progress = on_progress

    # 只读就绪状态，每次读取时检查识别进程是否仍在运行。
    @property
    def ready(self) -> bool:
        return (
            self._ready
            and self._process is not None
            and self._process.returncode is None
        )

    async def start(self) -> None:
        async with self._lock:
            if self.ready:
                return
            worker = Path(__file__).with_name("_funasr_worker.py")
            env = {
                key: value
                for key, value in os.environ.items()
                if key.upper() in _WORKER_ENV
            }
            options = (
                {"creationflags": subprocess.CREATE_NO_WINDOW}
                if sys.platform == "win32"
                else {}
            )
            try:
                self._process = await asyncio.create_subprocess_exec(
                    str(self._python),
                    "-I",
                    "-B",
                    "-u",
                    "-X",
                    "utf8",
                    str(worker),
                    str(self._model),
                    stdin=asyncio.subprocess.PIPE,
                    stdout=asyncio.subprocess.PIPE,
                    stderr=asyncio.subprocess.DEVNULL,
                    env=env,
                    **options,
                )
                async with asyncio.timeout(STARTUP_TIMEOUT_SECONDS):
                    await _read_startup(self._process, self._on_progress)
            except TimeoutError as exc:
                await self._stop(force=True)
                raise FunAsrError("Fun-ASR CUDA 预热超时。") from exc
            except BaseException:
                await self._stop(force=True)
                raise
            self._ready = True

    async def transcribe(self, pcm: bytes, hotwords: tuple[str, ...]) -> str:
        if not pcm or len(pcm) % SAMPLE_BYTES:
            raise ValueError("Fun-ASR 需要 16 kHz 单声道 PCM16 完整采样。")
        if len(pcm) > MAX_PCM_BYTES:
            raise ValueError(f"Fun-ASR 每次最多接收 {MAX_AUDIO_SECONDS} 秒音频。")
        request = (
            json.dumps(
                {"pcm": base64.b64encode(pcm).decode("ascii"), "hotwords": hotwords},
                ensure_ascii=False,
            ).encode("utf-8")
            + b"\n"
        )
        if len(request) > MAX_REQUEST_BYTES:
            raise ValueError("Fun-ASR 请求过长。")

        async with self._lock:
            process = self._process
            if not self.ready or process is None or process.stdin is None:
                raise FunAsrError("Fun-ASR 工作进程未就绪或已退出。")
            exchange = asyncio.create_task(self._exchange(process, request))
            try:
                return await asyncio.shield(exchange)
            except asyncio.CancelledError:
                # A response belongs to the request already written. Drain it before
                # releasing the lock so the next caller cannot receive stale text.
                try:
                    await asyncio.shield(exchange)
                except FunAsrError:
                    pass
                except asyncio.CancelledError:
                    exchange.cancel()
                    await self._stop(force=True)
                    await asyncio.gather(exchange, return_exceptions=True)
                raise

    async def _exchange(
        self, process: asyncio.subprocess.Process, request: bytes
    ) -> str:
        assert process.stdin is not None
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT_SECONDS):
                process.stdin.write(request)
                await process.stdin.drain()
                response = await _read_response(process)
            error = response.get("error")
            text = response.get("text")
            if isinstance(text, str):
                return text.strip()
            if not isinstance(error, str) or not error:
                raise FunAsrError("Fun-ASR 工作进程返回了无效的识别结果。")
        except TimeoutError as exc:
            await self._stop(force=True)
            raise FunAsrError("Fun-ASR 识别超时，工作进程已停止。") from exc
        except (OSError, FunAsrError) as exc:
            await self._stop(force=True)
            raise FunAsrError(f"Fun-ASR 工作进程通讯失败：{exc}") from exc
        raise FunAsrError(error)

    async def close(self) -> None:
        async with self._lock:
            await self._stop()

    async def _stop(self, *, force: bool = False) -> None:
        process, self._process = self._process, None
        self._ready = False
        if process is None or process.returncode is not None:
            return
        if process.stdin is not None:
            process.stdin.close()
        try:
            if not force:
                async with asyncio.timeout(3):
                    await process.wait()
        except TimeoutError:
            pass
        finally:
            if process.returncode is None:
                with suppress(ProcessLookupError):
                    process.kill()
                await process.wait()


async def _read_response(process: asyncio.subprocess.Process) -> dict[str, object]:
    assert process.stdout is not None
    try:
        line = await process.stdout.readline()
        if not line:
            raise FunAsrError("Fun-ASR 工作进程提前退出。")
        response = json.loads(line)
    except ValueError as exc:
        raise FunAsrError("Fun-ASR 工作进程返回了无效的 JSON。") from exc
    if not isinstance(response, dict):
        raise FunAsrError("Fun-ASR 工作进程返回了无效的消息。")
    return response


async def _read_startup(
    process: asyncio.subprocess.Process, on_progress: Callable[[str], None] | None
) -> None:
    while True:
        response = await _read_response(process)
        if response.get("ready") is True:
            if on_progress is not None:
                on_progress("ready")
            return
        error = response.get("error")
        if isinstance(error, str) and error:
            raise FunAsrError(error)
        phase = response.get("progress")
        if not isinstance(phase, str) or not phase:
            raise FunAsrError("Fun-ASR 工作进程返回了无效的预热消息。")
        if on_progress is not None:
            on_progress(phase)
