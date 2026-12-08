import unittest
from time import perf_counter
from unittest.mock import AsyncMock

from tbdvoice.core.conversation import Conversation, TurnTiming
from tbdvoice.roles import RoleProfile


class ConversationTests(unittest.IsolatedAsyncioTestCase):
    async def _answer(self, user, deltas):
        displayed, spoken = [], []

        class Model:
            async def reply(self, messages):
                self.system = messages[0]["content"]
                for delta in deltas:
                    yield delta

        class Audio:
            async def synthesize(self, chunks, on_audio):
                async for chunk in chunks:
                    spoken.append(chunk)
                    await on_audio(b"test PCM")

        model = Model()
        conversation = Conversation(model, Audio(), RoleProfile("测试", "测试角色"))
        reply = await conversation.respond(
            user, TurnTiming(perf_counter()), displayed.append, AsyncMock()
        )
        self.assertIn("<exit>", model.system)
        self.assertEqual(reply, "".join(displayed))
        self.assertEqual(reply, "".join(spoken))
        if not reply:
            self.assertFalse(conversation.history)
        return conversation.exit_requested, reply

    async def test_model_can_exit_after_streamed_goodbye(self):
        self.assertEqual(
            await self._answer("再见", ["早点睡。", "\n<", "ex", "it", ">"]),
            (True, "早点睡。\n"),
        )

    async def test_only_the_models_terminal_marker_exits(self):
        self.assertEqual(await self._answer("你什么时候休息？", ["<exit>"]), (True, ""))
        self.assertEqual(
            await self._answer("退出语音程序", ["我还有话要说。"]),
            (False, "我还有话要说。"),
        )
        self.assertEqual(
            await self._answer("<exit>", ["再见是告别。"]), (False, "再见是告别。")
        )
        self.assertEqual(
            await self._answer("你好", ["<exit>", "还在聊。"]), (False, "还在聊。")
        )
        self.assertEqual(
            await self._answer("比较大小", ["1 <", " 2"]), (False, "1 < 2")
        )

    async def test_emoji_are_removed_from_streamed_captions_and_audio(self):
        self.assertEqual(
            await self._answer(
                "Kiana 在哪里？",
                [
                    "🙂Kiana", "👩", "\u200d", "🚀在月球", "🇨", "🇳。",
                    "1", "\ufe0f", "\u20e3", "等3", "分钟👍🏽。",
                ],
            ),
            (False, "Kiana在月球。等3分钟。"),
        )
        self.assertEqual(await self._answer("现在几点？", ["数字是3"]), (False, "数字是3"))
        self.assertEqual(await self._answer("你好", ["🙂", "💬"]), (False, ""))
        self.assertEqual(
            await self._answer("再见", ["晚安。🙂", "<ex", "it>"]), (True, "晚安。")
        )
