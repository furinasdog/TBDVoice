from __future__ import annotations

import asyncio
import base64
import io
import re
import shutil
import subprocess
import wave
from collections.abc import Callable, Sequence
from pathlib import Path
from typing import Any

import httpx

VOICE_ENROLLMENT_PATH = "/api/v1/services/audio/tts/customization"
REFERENCE_RATE = 24_000
REFERENCE_SAMPLE_WIDTH = 2
MIN_REFERENCE_SECONDS = 5
MAX_REFERENCE_SECONDS = 60
VOICE_READY_TIMEOUT = 60


class VoiceEnrollmentError(RuntimeError):
    pass


def prepare_reference_audio(references: Sequence[Path]) -> bytes:
    """Convert local clips to one 24 kHz mono 16-bit WAV for voice enrollment."""
    if not references:
        raise ValueError("请至少指定一份音色参考音频。")
    for path in references:
        if not path.is_file():
            raise ValueError(f"参考音频文件不存在：{path}")
    ffmpeg = shutil.which("ffmpeg")
    if ffmpeg is None:
        raise ValueError("请在 PATH 中配置 FFmpeg 以处理音色参考音频。")

    bytes_per_second = REFERENCE_RATE * REFERENCE_SAMPLE_WIDTH
    pcm = bytearray()
    for path in references:
        result = subprocess.run(
            [
                ffmpeg,
                "-nostdin",
                "-hide_banner",
                "-loglevel",
                "error",
                "-i",
                str(path),
                "-map",
                "0:a:0",
                "-vn",
                "-af",
                "pan=mono|c0=c0",
                "-ar",
                str(REFERENCE_RATE),
                "-t",
                str(MAX_REFERENCE_SECONDS + 1),
                "-f",
                "s16le",
                "pipe:1",
            ],
            capture_output=True,
            timeout=30,
            check=False,
        )
        if result.returncode or not result.stdout:
            detail = result.stderr.decode("utf-8", errors="replace").strip()
            raise ValueError(f"无法解码参考音频 {path}：{detail or '没有音频数据'}")
        pcm.extend(result.stdout)
        if len(pcm) > MAX_REFERENCE_SECONDS * bytes_per_second:
            raise ValueError(f"参考音频总长不得超过 {MAX_REFERENCE_SECONDS} 秒。")
    if len(pcm) < MIN_REFERENCE_SECONDS * bytes_per_second:
        raise ValueError(f"参考音频至少需要 {MIN_REFERENCE_SECONDS} 秒清晰人声。")

    output = io.BytesIO()
    with wave.open(output, "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(REFERENCE_SAMPLE_WIDTH)
        wav.setframerate(REFERENCE_RATE)
        wav.writeframes(pcm)
    return output.getvalue()


async def enroll_voice(
    api_key: str,
    url: str,
    model: str,
    prefix: str,
    references: Sequence[Path],
    *,
    language: str = "zh",
    on_created: Callable[[str], None] | None = None,
) -> str:
    """Create one cloud voice and return its ID once it is ready to synthesize."""
    if not re.fullmatch(r"[A-Za-z0-9]{1,10}", prefix):
        raise ValueError("音色前缀须为 1–10 个英文字母或数字。")
    wav = await asyncio.to_thread(prepare_reference_audio, references)
    audio = "data:audio/wav;base64," + base64.b64encode(wav).decode("ascii")

    async with httpx.AsyncClient(
        headers={"Authorization": f"Bearer {api_key}"},
        timeout=30,
    ) as client:
        output = await _voice_request(
            client,
            url,
            {
                "action": "create_voice",
                "target_model": model,
                "prefix": prefix,
                "audio": audio,
                "language_hints": [language],
            },
        )
        voice_id = output.get("voice_id")
        if not isinstance(voice_id, str) or not voice_id:
            raise VoiceEnrollmentError("百炼音色复刻接口没有返回音色 ID。")
        if on_created is not None:
            on_created(voice_id)

        await _wait_for_voice(client, url, voice_id)
        return voice_id


async def wait_for_voice(api_key: str, url: str, voice_id: str) -> None:
    """Resume checking an already-created voice without uploading more audio."""
    async with httpx.AsyncClient(
        headers={"Authorization": f"Bearer {api_key}"}, timeout=30
    ) as client:
        await _wait_for_voice(client, url, voice_id)


async def _wait_for_voice(client: httpx.AsyncClient, url: str, voice_id: str) -> None:
    try:
        async with asyncio.timeout(VOICE_READY_TIMEOUT):
            while True:
                details = await _voice_request(
                    client, url, {"action": "query_voice", "voice_id": voice_id}
                )
                status = details.get("status")
                if status == "OK":
                    return
                if status != "DEPLOYING":
                    raise VoiceEnrollmentError(
                        f"百炼音色 {voice_id} 的状态为 {status}。"
                    )
                await asyncio.sleep(2)
    except TimeoutError as exc:
        raise VoiceEnrollmentError(
            f"百炼音色 {voice_id} 仍在处理中，可稍后查询该音色的状态。"
        ) from exc


async def _voice_request(
    client: httpx.AsyncClient, url: str, payload: dict[str, Any]
) -> dict[str, Any]:
    response = await client.post(
        url, json={"model": "voice-enrollment", "input": payload}
    )
    try:
        body = response.json()
    except ValueError as exc:
        raise VoiceEnrollmentError(
            f"百炼音色复刻返回 HTTP {response.status_code}。"
        ) from exc

    if not isinstance(body, dict):
        raise VoiceEnrollmentError("百炼音色复刻返回了无法识别的数据。")
    if response.is_error or body.get("code"):
        code = body.get("code") or response.status_code
        message = str(body.get("message") or "无错误详情")[:240]
        raise VoiceEnrollmentError(f"百炼音色复刻失败 [{code}] {message}")
    output = body.get("output")
    if not isinstance(output, dict):
        raise VoiceEnrollmentError("百炼音色复刻响应缺少 output。")
    return output
