import json
import unittest
from pathlib import Path
from unittest.mock import AsyncMock, patch

from click.testing import CliRunner

from tbdvoice import _cli_runtime, cli
from tbdvoice.roles.library import RoleLibrary
from tbdvoice.roles.voices import (
    DEFAULT_VOICE_STATE,
    VoiceRecord,
    VoiceRegistrationLock,
    read_voice_state,
    save_voice_state,
)


def write_asr_profile() -> None:
    cache = Path(".tbdvoice")
    (cache / "models" / "asr").mkdir(parents=True)
    (cache / "asr-refiner.json").write_text(
        json.dumps({"model_dir": "models/asr"}), encoding="utf-8"
    )


class RoleVoiceTests(unittest.TestCase):
    def setUp(self) -> None:
        self.runner = CliRunner()

    def test_declining_does_not_read_the_key_or_upload(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file") as load_key,
            patch.object(
                _cli_runtime, "enroll_voice", new_callable=AsyncMock
            ) as enroll,
        ):
            role = RoleLibrary().create("北极星")
            result = self.runner.invoke(cli.cli, ["--role", role.name], input="n\n")
            self.assertFalse(DEFAULT_VOICE_STATE.exists())

        self.assertEqual(result.exit_code, 1, result.output)
        self.assertIn("是否将参考音频上传", result.output)
        load_key.assert_not_called()
        enroll.assert_not_awaited()

    def test_default_role_uses_its_local_reference_when_switching_models(self) -> None:
        model = "cosyvoice-v3-flash"
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(
                _cli_runtime, "enroll_voice", return_value="cosy-fixture"
            ) as enroll,
            patch.object(_cli_runtime, "run_voice_session"),
        ):
            write_asr_profile()
            reference = Path(
                "roles/bronya/references/bronya-adult-mandarin.wav"
            ).resolve()
            RoleLibrary()
            reference.touch()
            result = self.runner.invoke(cli.cli, ["--tts-model", model], input="y\n")
            self.assertEqual(result.exit_code, 0, result.output)
            self.assertIn(reference.name, result.output)
            self.assertNotIn("参考音频路径", result.output)
            self.assertEqual(enroll.await_args.args[2], model)
            self.assertEqual(enroll.await_args.args[4], (reference,))

    def test_named_roles_register_and_reuse_distinct_voices(self) -> None:
        async def register(_key, _url, _model, _prefix, references, *, on_created):
            voice = f"voice-for-{references[0].stem}"
            on_created(voice)
            return voice

        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(
                _cli_runtime,
                "enroll_voice",
                new_callable=AsyncMock,
                side_effect=register,
            ) as enroll,
            patch.object(
                _cli_runtime, "run_voice_session", new_callable=AsyncMock
            ) as run_session,
        ):
            write_asr_profile()
            library = RoleLibrary()
            for name, sample in (("北极星", "north"), ("南极星", "south")):
                role = library.create(name)
                (role / "references" / f"{sample}.wav").touch()
                result = self.runner.invoke(cli.cli, ["--role", name], input="y\n")
                self.assertEqual(result.exit_code, 0, result.output)
                self.assertEqual(
                    read_voice_state(DEFAULT_VOICE_STATE, role_id=role.name),
                    VoiceRecord("qwen-audio-3.1-tts-flash", f"voice-for-{sample}"),
                )

            saved = json.loads(DEFAULT_VOICE_STATE.read_text(encoding="utf-8"))
            self.assertEqual(set(saved["roles"]), {"北极星", "南极星"})
            self.assertFalse((DEFAULT_VOICE_STATE.parent / "voices").exists())
            result = self.runner.invoke(cli.cli, ["run", "--role", "北极星"])
            self.assertEqual(result.exit_code, 0, result.output)
            self.assertNotIn("是否将参考音频上传", result.output)

        self.assertEqual(enroll.await_count, 2)
        conversations = [call.args[0] for call in run_session.await_args_list]
        self.assertEqual(
            [(item.role.name, item.tts._voice) for item in conversations],
            [
                ("北极星", "voice-for-north"),
                ("南极星", "voice-for-south"),
                ("北极星", "voice-for-north"),
            ],
        )

    def test_switching_models_preserves_legacy_voice_and_registers_once(self) -> None:
        original_model = "qwen-audio-3.1-tts-flash"
        alternate_model = "cosyvoice-v3-flash"

        async def register(_key, _url, model, _prefix, _references, *, on_created):
            self.assertEqual(model, alternate_model)
            on_created("cosy-fixture")
            return "cosy-fixture"

        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(_cli_runtime, "enroll_voice", side_effect=register) as enroll,
            patch.object(_cli_runtime, "run_voice_session") as run_session,
        ):
            write_asr_profile()
            role = RoleLibrary().create("测试角色")
            (role / "references" / "sample.wav").touch()
            old_state = DEFAULT_VOICE_STATE.parent / "voices" / f"{role.name}.json"
            old_state.parent.mkdir(parents=True)
            old_state.write_text(
                json.dumps({"model": original_model, "voice": "qwen-fixture"}),
                encoding="utf-8",
            )
            DEFAULT_VOICE_STATE.write_text(
                json.dumps({"model": original_model, "voice": "bronya-fixture"}),
                encoding="utf-8",
            )
            arguments = ["--role", role.name, "--tts-model", alternate_model]
            declined = self.runner.invoke(cli.cli, arguments, input="n\n")
            self.assertEqual(declined.exit_code, 1, declined.output)
            enroll.assert_not_awaited()
            for options, answer in (
                (arguments, "y\n"),
                (["--role", role.name], ""),
                (arguments, ""),
            ):
                result = self.runner.invoke(cli.cli, options, input=answer)
                self.assertEqual(result.exit_code, 0, result.output)
            duplicate = self.runner.invoke(cli.cli, ["enroll", *arguments])
            self.assertEqual(duplicate.exit_code, 1, duplicate.output)
            self.assertIn("已有音色配置", duplicate.output)
            self.assertEqual(
                read_voice_state(DEFAULT_VOICE_STATE, role_id=role.name).voice,
                "qwen-fixture",
            )
            self.assertEqual(
                read_voice_state(
                    DEFAULT_VOICE_STATE, alternate_model, role_id=role.name
                ).voice,
                "cosy-fixture",
            )
            self.assertEqual(
                read_voice_state(DEFAULT_VOICE_STATE, role_id="bronya").voice,
                "bronya-fixture",
            )

        enroll.assert_awaited_once()
        providers = [call.args[0].tts for call in run_session.await_args_list]
        self.assertEqual(
            [(provider._model, provider._voice) for provider in providers],
            [
                (alternate_model, "cosy-fixture"),
                (original_model, "qwen-fixture"),
                (alternate_model, "cosy-fixture"),
            ],
        )

    def test_pending_registration_resumes_without_reuploading(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(
                _cli_runtime, "wait_for_voice", new_callable=AsyncMock
            ) as wait,
            patch.object(
                _cli_runtime, "enroll_voice", new_callable=AsyncMock
            ) as enroll,
            patch.object(_cli_runtime, "run_voice_session", new_callable=AsyncMock),
        ):
            write_asr_profile()
            role = RoleLibrary().create("等候中")
            save_voice_state(
                DEFAULT_VOICE_STATE,
                VoiceRecord("qwen-audio-3.1-tts-flash", "pending-id", pending=True),
                role_id=role.name,
            )
            result = self.runner.invoke(cli.cli, ["--role", "等候中"])
            self.assertEqual(result.exit_code, 0, result.output)
            self.assertEqual(
                read_voice_state(DEFAULT_VOICE_STATE, role_id=role.name),
                VoiceRecord("qwen-audio-3.1-tts-flash", "pending-id"),
            )

        wait.assert_awaited_once_with(
            "sk-test", _cli_runtime.VOICE_ENROLLMENT_URL, "pending-id"
        )
        enroll.assert_not_awaited()

    def test_voice_registration_lock_is_exclusive_and_can_be_reacquired(self) -> None:
        with self.runner.isolated_filesystem():
            path = Path("voice.json")
            with (
                VoiceRegistrationLock(path),
                self.assertRaises(RuntimeError),
                VoiceRegistrationLock(path),
            ):
                self.fail("The second registration acquired the same lock")
            with VoiceRegistrationLock(path):
                pass
