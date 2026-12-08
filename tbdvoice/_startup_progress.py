"""Show the local recognizer's startup stages in the terminal."""

import asyncio
from time import perf_counter
from typing import TextIO

from tqdm import tqdm

_STEP_COUNT = 3
_PHASES = {
    "loading_runtime": (0, "加载运行环境"),
    "loading_funasr": (0, "加载 Fun-ASR 依赖"),
    "loading_model": (1, "加载模型"),
    "loading_checkpoint": (1, "读取模型权重"),
    "loading_cuda": (1, "将模型加载到 GPU"),
    "warming_cuda": (2, "执行 GPU 预热"),
    "ready": (_STEP_COUNT, "已就绪"),
}


class FunAsrStartupProgress:
    """Advance on worker milestones and refresh elapsed time on a terminal."""

    def __init__(self, stream: TextIO) -> None:
        self._stream = stream
        self._stage = (0, "启动识别进程")
        self._started_at = 0.0
        self._bar: tqdm | None = None
        self._timer: asyncio.TimerHandle | None = None

    def __enter__(self) -> None:
        if self._stream.isatty():
            self._bar = tqdm(
                total=_STEP_COUNT,
                desc=self._stage[1],
                file=self._stream,
                bar_format="Fun-ASR [{bar:12}] {desc} ({elapsed_s:.1f} 秒)",
                ascii=".=",
                miniters=0,
                mininterval=0,
            )
            self._schedule_refresh()
        else:
            self._started_at = perf_counter()
            self._log_stage()

    def __exit__(self, *_: object) -> None:
        self._close_bar()

    def report(self, phase: str) -> None:
        stage = _PHASES.get(phase)
        if stage is None or stage == self._stage or self._stage[0] == _STEP_COUNT:
            return
        previous, _ = self._stage
        self._stage = stage
        if self._bar is None:
            self._log_stage()
            return

        completed, label = stage
        self._bar.set_description_str(label, refresh=False)
        self._bar.update(completed - previous)
        if phase == "ready":
            self._close_bar()

    def _schedule_refresh(self) -> None:
        loop = asyncio.get_running_loop()
        self._timer = loop.call_later(0.25, self._refresh)

    def _refresh(self) -> None:
        if self._bar is not None:
            self._bar.refresh()
            self._schedule_refresh()

    def _close_bar(self) -> None:
        if self._timer is not None:
            self._timer.cancel()
            self._timer = None
        if self._bar is not None:
            self._bar.close()
            self._bar = None

    def _log_stage(self) -> None:
        completed, label = self._stage
        elapsed = perf_counter() - self._started_at
        print(
            f"Fun-ASR {completed}/{_STEP_COUNT} {label} ({elapsed:.1f} 秒)",
            file=self._stream,
            flush=True,
        )
