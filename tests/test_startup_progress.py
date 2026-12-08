import asyncio
import unittest
from io import StringIO
from unittest.mock import patch

from tbdvoice._startup_progress import FunAsrStartupProgress


class TerminalOutput(StringIO):
    def isatty(self) -> bool:
        return True


class FunAsrStartupProgressTests(unittest.IsolatedAsyncioTestCase):
    def test_redirected_output_prints_one_line_per_phase(self) -> None:
        stream = StringIO()
        progress = FunAsrStartupProgress(stream)
        with progress:
            for phase in (
                "loading_runtime",
                "loading_runtime",
                "loading_funasr",
                "loading_model",
                "loading_checkpoint",
                "loading_cuda",
                "warming_cuda",
                "ready",
            ):
                progress.report(phase)

        lines = stream.getvalue().splitlines()
        self.assertNotIn("\r", stream.getvalue())
        self.assertEqual(
            [line.split()[1] for line in lines],
            ["0/3", "0/3", "0/3", "1/3", "1/3", "1/3", "2/3", "3/3"],
        )
        self.assertIn("已就绪", lines[-1])

    async def test_terminal_refreshes_elapsed_time_and_finishes_at_ready(self) -> None:
        stream = TerminalOutput()
        progress = FunAsrStartupProgress(stream)
        loop = asyncio.get_running_loop()
        with (
            patch.object(loop, "call_later", wraps=loop.call_later) as schedule,
            patch("tqdm.std.time", return_value=10) as clock,
            progress,
        ):
            timer = progress._timer
            self.assertIsNotNone(timer)
            clock.return_value = 11.2
            # Run the scheduled refresh directly to keep the test independent of timing.
            timer.cancel()
            schedule.call_args.args[1]()
            self.assertIn("1.2 秒", stream.getvalue())
            progress.report("loading_model")
            progress.report("loading_checkpoint")
            self.assertIn("[====........] 读取模型权重", stream.getvalue())
            last_timer = progress._timer
            self.assertIsNotNone(last_timer)
            progress.report("ready")
            self.assertTrue(last_timer.cancelled())
            self.assertTrue(stream.getvalue().endswith("\n"))
            self.assertIn("[============] 已就绪", stream.getvalue())

        self.assertEqual(stream.getvalue().count("\n"), 1)

    async def test_interrupt_cleans_up_unfinished_terminal_line(self) -> None:
        stream = TerminalOutput()
        progress = FunAsrStartupProgress(stream)
        with self.assertRaises(KeyboardInterrupt), progress:
            timer = progress._timer
            self.assertIsNotNone(timer)
            raise KeyboardInterrupt

        self.assertTrue(timer.cancelled())
        self.assertTrue(stream.getvalue().endswith("\n"))
        self.assertNotIn("已就绪", stream.getvalue())
