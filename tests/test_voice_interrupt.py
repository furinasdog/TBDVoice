import asyncio
import unittest
from time import perf_counter
from types import SimpleNamespace
from unittest.mock import AsyncMock, patch

import numpy as np

from tbdvoice.core.conversation import Conversation
from tbdvoice.core.session import SessionEvents, run_voice_session
from tbdvoice.roles import RoleProfile
from tbdvoice.speech.audio import PcmPlayer
from tbdvoice.speech.echo import PlaybackEchoFilter
from tbdvoice.speech.recognition import Transcript, _Capture


class _Context:
    async def __aenter__(self):
        return self

    async def __aexit__(self, *_):
        pass


class _Mic(_Context):
    capture_origin = None

    async def __aiter__(self):
        yield bytes(1280)


class _Output(_Context):
    sample_rate = 24_000
    first_audible_at = None

    def __init__(self):
        self.writing = asyncio.Event()
        self.drops = 0

    async def write(self, _pcm):
        self.writing.set()

    async def drain(self):
        pass

    def discard(self):
        self.drops += 1
        return perf_counter()

    def suppress_echo(self, pcm, _captured_at):
        return pcm


class _Recognizer:
    async def start(self):
        pass

    async def close(self):
        pass


class _TextModel:
    def __init__(self):
        self.requests = []
        self.cancelled = False

    async def preconnect(self):
        pass

    async def reply(self, messages):
        self.requests.append(messages)
        if len(self.requests) == 1:
            try:
                yield "我在原理工作室做过很多游戏。"
                await asyncio.Future()
            except asyncio.CancelledError:
                self.cancelled = True
                raise
        else:
            yield "你问的是以前在学校的事。"


class _Synthesizer(_Context):
    def __init__(self):
        self.cancelled = 0

    async def prepare(self):
        pass

    async def synthesize(self, texts, on_audio):
        try:
            async for _ in texts:
                await on_audio(b"\x00\x40" * 2400)
        except asyncio.CancelledError:
            self.cancelled += 1
            raise


class VoiceInterruptTests(unittest.IsolatedAsyncioTestCase):
    async def test_voice_exit_finishes_goodbye_and_closes_endless_capture(self):
        player, tts = _Output(), _Synthesizer()
        recognizer = AsyncMock()
        order = []

        class Model(_TextModel):
            async def reply(self, _messages, **_):
                yield "再见。"
                yield "\n<ex"
                yield "it>"

        async def transcripts(audio, **_):
            try:
                await anext(audio)
                yield Transcript("再见", True)
                await asyncio.Future()
            finally:
                order.append("capture closed")

        async def drain():
            self.assertTrue(player.writing.is_set())
            order.append("goodbye played")

        player.drain = drain
        events = SessionEvents(
            lambda: None, lambda _: None, lambda: None, lambda _: None, lambda *_: None
        )
        conversation = Conversation(Model(), tts, RoleProfile("角色", "测试"))
        with patch("tbdvoice.core.session.stream_asr", transcripts):
            await asyncio.wait_for(
                run_voice_session(conversation, recognizer, _Mic(), player, events),
                timeout=3,
            )
        self.assertEqual(order, ["goodbye played", "capture closed"])
        recognizer.close.assert_awaited_once()
        self.assertTrue(conversation.exit_requested)

    async def test_user_words_can_match_generated_text_before_it_is_played(self):
        displayed = asyncio.Event()
        player = _Output()

        class Model(_TextModel):
            async def reply(self, messages):
                self.requests.append(messages)
                if len(self.requests) == 1:
                    yield "等一下，我想讲一件事。"
                    try:
                        await asyncio.Future()
                    finally:
                        self.cancelled = True
                else:
                    yield "好，你说。"

        class DelayedAudio(_Synthesizer):
            async def synthesize(self, texts, on_audio):
                async for text in texts:
                    if text.startswith("等一下"):
                        await asyncio.Future()
                    await on_audio(b"\x00\x40" * 2400)

        async def transcripts(audio, **_):
            await anext(audio)
            yield Transcript("说一件事。", True)
            await displayed.wait()
            self.assertFalse(player.writing.is_set())
            yield Transcript("等一下", False)
            self.assertEqual(player.drops, 1)
            yield Transcript("等一下，我先讲。", True)

        model = Model()
        events = SessionEvents(
            lambda: None,
            lambda _: None,
            lambda: None,
            lambda _: displayed.set(),
            lambda *_: None,
        )
        conversation = Conversation(model, DelayedAudio(), RoleProfile("角色", "测试"))
        with patch("tbdvoice.core.session.stream_asr", transcripts):
            await asyncio.wait_for(
                run_voice_session(conversation, _Recognizer(), _Mic(), player, events),
                timeout=2,
            )
        self.assertTrue(model.cancelled)
        self.assertIn("我先讲", model.requests[1][-1]["content"])

    async def test_discard_drops_buffered_audio_before_next_reply(self):
        timing = SimpleNamespace(outputBufferDacTime=0, currentTime=0)
        frame = bytearray(1280)
        old = b"\x01\x20" * 1280
        new = b"\x02\x30" * 640
        with patch("tbdvoice.speech.audio._open_audio_stream"):
            async with PcmPlayer() as player:
                await player.write(old)
                player._play(frame, 640, timing, None)
                self.assertEqual(frame, old[:1280])
                player.discard()
                player._play(frame, 640, timing, None)
                self.assertEqual(frame, bytes(1280))
                await player.write(new)
                player._play(frame, 640, timing, None)
                self.assertEqual(frame, new)

    async def test_correction_stops_playback_and_keeps_question_context(self):
        player, llm, tts = _Output(), _TextModel(), _Synthesizer()
        delivered, interruptions = [], []
        question = "你做游戏时最难忘的事是什么？"
        correction = "等一下，我问的是以前在学校的事。"

        async def transcripts(audio, **_):
            await anext(audio)
            yield Transcript(question, True, 2000, 100)
            await player.writing.wait()
            yield Transcript("嗯。", True, 2200, 2100)
            yield Transcript("好的。", True, 2290, 2200)
            yield Transcript("我在原理工作室做过很多游戏。", True, 2600, 2300)
            self.assertEqual(player.drops, 0)
            yield Transcript("停", False, start_time_ms=2800)
            self.assertEqual(player.drops, 1)
            yield Transcript(correction, True, 4000, 2800)

        events = SessionEvents(
            ready=lambda: None,
            transcript=lambda result: delivered.append(result.text),
            reply_started=lambda: None,
            reply_text=lambda _text: None,
            reply_finished=lambda *_: None,
            reply_interrupted=interruptions.append,
        )
        conversation = Conversation(llm, tts, RoleProfile("角色", "本地测试"))
        with patch("tbdvoice.core.session.stream_asr", transcripts):
            await asyncio.wait_for(
                run_voice_session(conversation, _Recognizer(), _Mic(), player, events),
                timeout=3,
            )

        self.assertTrue(llm.cancelled)
        self.assertEqual(tts.cancelled, 1)
        self.assertEqual(len(interruptions), 1)
        self.assertEqual(delivered, [question, "停", correction])
        followup = llm.requests[1]
        self.assertIn("直接回答更正后的问题", followup[0]["content"])
        self.assertEqual(
            followup[-1]["content"], f"前一问题：{question}\n当前输入：{correction}"
        )

    def test_playback_reference_suppresses_echo_and_preserves_user_audio(self):
        rng = np.random.default_rng(23)
        player_samples = rng.integers(-7000, 7000, 960, dtype=np.int16)
        user = rng.integers(-1800, 1800, 640, dtype=np.int16)
        echo = (
            np.interp(np.arange(640) * 1.5, np.arange(960), player_samples) / 2
        ).astype("<i2")
        echo_filter = PlaybackEchoFilter(16_000, 24_000)
        echo_filter.record(50.0, player_samples.astype("<i2").tobytes())
        self.assertEqual(echo_filter.suppress(echo.tobytes(), 50.08), bytes(1280))
        mixed = (echo + user).astype("<i2").tobytes()
        residual = np.frombuffer(echo_filter.suppress(mixed, 50.08), dtype="<i2")
        self.assertGreater(np.corrcoef(user, residual)[0, 1], 0.99)
        self.assertEqual(echo_filter.suppress(user.tobytes(), 51.0), user.tobytes())

    def test_short_question_waits_less_but_continuation_requires_full_pause(self):
        phrases = (
            ("现在几点？", False, True),
            ("那次在福斯湾", False, False),
            ("你知道吗？", False, False),
            ("现在几点...", False, False),
            ("现在几点？", True, False),
        )
        for text, resumed, expected in phrases:
            with self.subTest(text=text, resumed=resumed):
                capture = _Capture(None, 400)
                capture._speech_start = 320
                capture._speech_end = 16320
                capture.position = 16320 + 800 * 16
                capture._continued = resumed
                clip = capture.preview(None)
                self.assertIsNotNone(clip)
                self.assertEqual(
                    capture.endpoint((clip, text), finished=False) is not None, expected
                )
