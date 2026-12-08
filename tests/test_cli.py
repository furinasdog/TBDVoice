import json
import unittest
from contextlib import redirect_stderr
from io import StringIO
from pathlib import Path
from unittest.mock import AsyncMock, patch

from click.testing import CliRunner

from tbdvoice import _cli_runtime, cli


class CliTests(unittest.TestCase):
    def setUp(self) -> None:
        self.runner = CliRunner()

    def test_help_describes_commands_without_reading_credentials(self) -> None:
        with patch.object(cli, "api_key_from_file") as read_key:
            result = self.runner.invoke(cli.cli, ["--help"])

        self.assertEqual(result.exit_code, 0, result.output)
        for name in ("run", "enroll", "devices"):
            self.assertIn(name, result.output)
        read_key.assert_not_called()

    def test_main_reports_errors_when_click_console_handle_is_invalid(self) -> None:
        for arguments, expected_code, message in (
            (["--voice", "fixture"], 1, "设置 DASHSCOPE_API_KEY"),
            (["invalid-command"], 2, "No such command"),
        ):
            output = StringIO()
            invalid_handle = OSError("Windows error: 6")
            with (
                self.subTest(arguments=arguments),
                self.runner.isolated_filesystem(),
                redirect_stderr(output),
                patch.dict("os.environ", {"DASHSCOPE_API_KEY": ""}),
                patch("click.utils._default_text_stderr", side_effect=invalid_handle),
                patch("click.exceptions.get_text_stderr", side_effect=invalid_handle),
            ):
                self.assertEqual(cli.main(arguments), expected_code)
                self.assertIn(message, output.getvalue())

    def test_implicit_run_and_explicit_run_use_the_same_settings(self) -> None:
        options = [
            "--asr-refiner",
            "local-asr.json",
            "--llm-model",
            "qwen3.6-flash",
            "--input-device",
            "2",
            "--output-device",
            "Speakers",
            "--direct-cloud",
            "--timings",
        ]
        with (
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(cli, "run_dialogue", new_callable=AsyncMock) as run,
        ):
            for arguments in (options, ["run", *options]):
                result = self.runner.invoke(cli.cli, arguments)
                self.assertEqual(result.exit_code, 0, result.output)

        self.assertEqual(run.await_count, 2)
        implicit, explicit = (call.args[0] for call in run.await_args_list)
        self.assertEqual(implicit, explicit)
        settings = implicit
        self.assertEqual(settings.asr_profile, Path("local-asr.json"))
        self.assertEqual(settings.llm_model, "qwen3.6-flash")
        self.assertEqual(settings.input_device, 2)
        self.assertEqual(settings.output_device, "Speakers")
        self.assertTrue(settings.direct_cloud)
        self.assertTrue(settings.timings)

    def test_legacy_valueless_asr_flag_uses_default_profile(self) -> None:
        with (
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(cli, "run_dialogue", new_callable=AsyncMock) as run,
        ):
            for flag in ("--asr-profile", "--asr-refiner"):
                result = self.runner.invoke(cli.cli, ["run", flag, "--timings"])
                self.assertEqual(result.exit_code, 0, result.output)

        for call in run.await_args_list:
            self.assertEqual(
                call.args[0].asr_profile, Path(".tbdvoice/asr-refiner.json")
            )
            self.assertTrue(call.args[0].timings)

    def test_conflicting_options_fail_before_loading_the_key(self) -> None:
        pairs = (
            ["--role", "role.json", "--prompt", "prompt.md"],
            ["--asr-hotwords", "terms.txt", "--no-asr-hotwords"],
        )
        with patch.object(cli, "api_key_from_file") as read_key:
            for options in pairs:
                result = self.runner.invoke(cli.cli, ["run", *options])
                self.assertEqual(result.exit_code, 2, result.output)
                self.assertIn(options[0], result.output)
        read_key.assert_not_called()

    def test_devices_does_not_load_credentials(self) -> None:
        with (
            patch.object(cli, "api_key_from_file") as read_key,
            patch.object(cli.sd, "query_devices", return_value="Test device"),
        ):
            result = self.runner.invoke(cli.cli, ["devices"])

        self.assertEqual(result.exit_code, 0, result.output)
        self.assertIn("Test device", result.output)
        read_key.assert_not_called()

    def test_run_assembles_the_session_from_default_cache_paths(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch("click.get_text_stream", side_effect=OSError("Windows error: 6")),
            patch.object(
                _cli_runtime, "run_voice_session", new_callable=AsyncMock
            ) as run_session,
        ):
            cache = Path(".tbdvoice")
            weights = cache / "models" / "Fun-ASR-Nano-2512"
            weights.mkdir(parents=True)
            profile = {"model_dir": "models/Fun-ASR-Nano-2512"}
            (cache / "asr-refiner.json").write_text(
                json.dumps(profile), encoding="utf-8"
            )
            voice = {"model": "qwen-audio-3.1-tts-flash", "voice": "test-voice"}
            (cache / "voice.json").write_text(json.dumps(voice), encoding="utf-8")

            result = self.runner.invoke(cli.cli, [])

            self.assertEqual(result.exit_code, 0, result.output)
            run_session.assert_awaited_once()
            conversation, recognizer, *_ = run_session.await_args.args
            self.assertEqual(conversation.role.name, "Bronya")
            self.assertEqual(conversation.llm.model, "qwen4-35b-a3b")
            self.assertEqual(conversation.tts._model, "qwen-audio-3.1-tts-flash")
            self.assertTrue(Path("roles/bronya/role.json").is_file())
            self.assertEqual(recognizer._model, weights.resolve())
            self.assertEqual(
                run_session.await_args.kwargs["vad_model"],
                cache / "models" / "silero_vad.onnx",
            )

    def test_enroll_forwards_reference_files_in_order(self) -> None:
        references = [Path("first.wav"), Path("second.wav")]
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(cli, "create_voice", new_callable=AsyncMock) as enroll,
        ):
            for reference in references:
                reference.touch()
            result = self.runner.invoke(
                cli.cli, ["enroll", "--prefix", "test", *map(str, references)]
            )

        self.assertEqual(result.exit_code, 0, result.output)
        enroll.assert_awaited_once()
        settings, key = enroll.await_args.args
        self.assertEqual(tuple(settings.references), tuple(references))
        self.assertEqual(settings.prefix, "test")
        self.assertEqual(key, "sk-test")

    def test_run_renders_custom_prompt_with_cli_parameters(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(_cli_runtime, "run_voice_session") as run_session,
        ):
            weights = Path(".tbdvoice/models/asr")
            weights.mkdir(parents=True)
            Path(".tbdvoice/asr-refiner.json").write_text(
                json.dumps({"model_dir": "models/asr"}), encoding="utf-8"
            )
            Path("prompt.md").write_text(
                "{{ date }} / {{ time }} / {{ topic }}",
                encoding="utf-8",
            )
            result = self.runner.invoke(
                cli.cli,
                [
                    "--prompt",
                    "prompt.md",
                    "--prompt-template",
                    "jinja2",
                    "--param",
                    "topic=相机",
                    "--voice",
                    "test-voice",
                ],
            )
            self.assertEqual(result.exit_code, 0, result.output)
            conversation = run_session.await_args.args[0]
            self.assertRegex(
                conversation.role.prompt,
                r"^\d{4}-\d{2}-\d{2} / \d{2}:\d{2}:\d{2} / 相机$",
            )

    def test_run_replaces_only_the_configured_prompt_section(self) -> None:
        with (
            self.runner.isolated_filesystem(),
            patch.object(cli, "api_key_from_file", return_value="sk-test"),
            patch.object(
                _cli_runtime, "run_voice_session", new_callable=AsyncMock
            ) as run,
        ):
            weights = Path(".tbdvoice/models/asr")
            weights.mkdir(parents=True)
            Path(".tbdvoice/asr-refiner.json").write_text(
                json.dumps({"model_dir": "models/asr"}), encoding="utf-8"
            )
            directory = Path("roles/demo")
            directory.mkdir(parents=True)
            (directory / "prompt.md").write_text("你认识列车长。", encoding="utf-8")
            manifest = {
                "formatVersion": 2,
                "id": "demo",
                "name": "测试角色",
                "prompt": "prompt.md",
                "promptTemplate": "jinja2",
            }
            for field, text, expected, excluded in (
                ("dialogue", "在 {{ scene }} 接话。", "只输出能直接朗读", "用第一人称"),
                (
                    "output",
                    "用 {{ scene }} 的播报格式。",
                    "用第一人称",
                    "只输出能直接朗读",
                ),
            ):
                with self.subTest(field=field):
                    (directory / "role.json").write_text(
                        json.dumps({**manifest, "promptOverrides": {field: text}}),
                        encoding="utf-8",
                    )
                    result = self.runner.invoke(
                        cli.cli,
                        [
                            "--role",
                            "demo",
                            "--voice",
                            "test-voice",
                            "--param",
                            "scene=列车",
                        ],
                    )
                    self.assertEqual(result.exit_code, 0, result.output)
                    conversation = run.await_args.args[0]
                    system = conversation.system["content"]
                    self.assertIn(text.replace("{{ scene }}", "列车"), system)
                    self.assertIn(expected, system)
                    self.assertNotIn(excluded, system)
                    self.assertIn("<exit>", system)
                    self.assertIn("你认识列车长。", system)

    def test_provider_errors_redact_the_loaded_key(self) -> None:
        secret = "sk-fixture-key"

        async def fail(_settings, load_key):
            raise ExceptionGroup("provider", [RuntimeError(f"failed: {load_key()}")])

        with (
            patch.object(cli, "api_key_from_file", return_value=secret),
            patch.object(
                cli,
                "run_dialogue",
                new_callable=AsyncMock,
                side_effect=fail,
            ),
        ):
            result = self.runner.invoke(cli.cli, ["run"])

        self.assertEqual(result.exit_code, 1, result.output)
        self.assertIn("failed:", result.output)
        self.assertIn("[已隐藏]", result.output)
        self.assertNotIn(secret, result.output)
