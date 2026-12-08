import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import AsyncMock, patch

from tbdvoice.speech.funasr import FunAsr, FunAsrError


class _ReadyWorker:
    def __init__(self, *messages: bytes) -> None:
        self.stdout = AsyncMock()
        self.stdout.readline.side_effect = messages or (b'{"ready": true}\n',)
        self.stdin = None
        self.returncode = None

    async def wait(self) -> int:
        self.returncode = 0
        return self.returncode

    def kill(self) -> None:
        self.returncode = -1


class FunAsrTests(unittest.IsolatedAsyncioTestCase):
    async def test_profile_starts_worker_with_only_its_local_model(self) -> None:
        with TemporaryDirectory() as directory:
            cache = Path(directory)
            model = cache / "models" / "Fun-ASR-Nano-2512"
            model.mkdir(parents=True)
            profile = cache / "asr-refiner.json"
            profile.write_text(
                json.dumps({"model_dir": "models/Fun-ASR-Nano-2512"}),
                encoding="utf-8",
            )
            recognizer = FunAsr(profile)
            with patch(
                "tbdvoice.speech.funasr.asyncio.create_subprocess_exec",
                new_callable=AsyncMock,
                return_value=_ReadyWorker(),
            ) as start_worker:
                try:
                    await recognizer.start()
                    self.assertTrue(recognizer.ready)
                finally:
                    await recognizer.close()

            args = start_worker.await_args.args
            self.assertEqual(Path(args[0]), Path(sys.executable).resolve())
            self.assertEqual(args[1:6], ("-I", "-B", "-u", "-X", "utf8"))
            self.assertEqual(Path(args[6]).name, "_funasr_worker.py")
            self.assertEqual(args[7:], (str(model.resolve()),))

    async def test_startup_forwards_phases_then_ready(self) -> None:
        process = _ReadyWorker(
            b'{"progress": "loading_runtime"}\n',
            b'{"progress": "loading_model"}\n',
            b'{"progress": "warming_cuda"}\n',
            b'{"ready": true}\n',
        )
        phases, ready = await self._run_startup(process)
        self.assertEqual(
            phases, ["loading_runtime", "loading_model", "warming_cuda", "ready"]
        )
        self.assertTrue(ready)

    async def test_startup_error_does_not_report_ready(self) -> None:
        process = _ReadyWorker(
            b'{"progress": "loading_model"}\n',
            '{"error": "无法读取模型"}\n'.encode(),
        )
        phases, ready = await self._run_startup(process, expect_error=True)
        self.assertEqual(phases, ["loading_model"])
        self.assertFalse(ready)

    async def _run_startup(
        self, process: _ReadyWorker, *, expect_error: bool = False
    ) -> tuple[list[str], bool]:
        phases = []
        with TemporaryDirectory() as directory:
            model = Path(directory) / "model"
            model.mkdir()
            profile = Path(directory) / "asr-refiner.json"
            profile.write_text('{"model_dir": "model"}', encoding="utf-8")
            recognizer = FunAsr(profile, on_progress=phases.append)
            with patch(
                "tbdvoice.speech.funasr.asyncio.create_subprocess_exec",
                new_callable=AsyncMock,
                return_value=process,
            ):
                try:
                    if expect_error:
                        with self.assertRaisesRegex(FunAsrError, "无法读取模型"):
                            await recognizer.start()
                    else:
                        await recognizer.start()
                    return phases, recognizer.ready
                finally:
                    await recognizer.close()
