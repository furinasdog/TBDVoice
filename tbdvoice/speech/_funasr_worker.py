"""Transcribe PCM16 with the local FunASR checkpoint."""

import argparse
import base64
import json
import logging
import os
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import TextIO

logger = logging.getLogger(__name__)

SAMPLE_RATE = 16_000
SAMPLE_BYTES = 2
MAX_AUDIO_SECONDS = 30
MAX_PCM_BYTES = SAMPLE_RATE * SAMPLE_BYTES * MAX_AUDIO_SECONDS
MAX_REQUEST_BYTES = 4 * ((MAX_PCM_BYTES + 2) // 3) + 65_536


def _write(output: TextIO, **response: bool | str) -> None:
    output.write(json.dumps(response, ensure_ascii=False) + "\n")
    output.flush()


def _parse_request(line: bytes) -> tuple[bytes, list[str]]:
    request = json.loads(line)
    if not isinstance(request, dict) or not isinstance(request.get("pcm"), str):
        raise TypeError("请求须包含 Base64 编码的 pcm。")
    pcm = base64.b64decode(request["pcm"], validate=True)
    if not pcm or len(pcm) % SAMPLE_BYTES:
        raise ValueError("音频须为 16 kHz 单声道 PCM16，且包含完整采样。")
    if len(pcm) > MAX_PCM_BYTES:
        raise ValueError(f"音频最长 {MAX_AUDIO_SECONDS} 秒。")
    hotwords = request.get("hotwords", [])
    if not isinstance(hotwords, list) or any(
        not isinstance(term, str) for term in hotwords
    ):
        raise ValueError("hotwords 须为字符串数组。")
    return pcm, [term.strip() for term in hotwords if term.strip()]


def _load_model(model_dir: Path, output: TextIO):
    import torch

    _write(output, progress="loading_funasr")
    from funasr import AutoModel

    _write(output, progress="loading_model")
    device = "cuda:0"
    options = {
        "model": str(model_dir),
        "ncpu": 4,
        "trust_remote_code": False,
        "disable_update": True,
        # Only request text. Silero handles end-of-turn detection.
        "ctc_decoder": None,
        "ignore_init_mismatch": False,
    }
    try:
        checkpoint = torch.load(
            model_dir / "model.pt", map_location="cpu", weights_only=True, mmap=True
        )
    except RuntimeError as exc:
        if "mmap can only be used" not in str(exc):
            raise
        # Older PyTorch checkpoint archives use FunASR's usual loader.
        return AutoModel.build_model(**options, device=device)

    for key in ("state_dict", "model_state_dict", "model"):
        if isinstance(checkpoint, dict) and key in checkpoint:
            checkpoint = checkpoint[key]
    if not isinstance(checkpoint, dict):
        raise TypeError("Fun-ASR Nano 权重文件没有有效的模型参数。")

    # FunASR's standard loader makes a deep copy of the whole checkpoint.
    # The mmap path copies one tensor at a time into the initialized model.
    state = {}
    for name, value in checkpoint.items():
        name = name.removeprefix("module.")
        if not name.startswith(("ctc.", "ctc_decoder.")):
            if name in state:
                raise ValueError(f"Fun-ASR Nano 权重有重复参数：{name}")
            state[name] = value

    model = None
    try:
        # Initializing the temporary weights directly on CUDA is faster than
        # initializing on the CPU and moving all of them to the GPU afterward.
        with torch.device(device):
            model, model_options = AutoModel.build_model(
                **options, device=device, init_param=None
            )
    except torch.cuda.OutOfMemoryError:
        logger.warning(
            "Fun-ASR CUDA initialization ran out of memory. Trying CPU init."
        )
    if model is None:
        model, model_options = AutoModel.build_model(
            **options, device="cpu", init_param=None
        )

    _write(output, progress="loading_checkpoint")
    model.load_state_dict(state, strict=True)
    model.on_pretrained_model_loaded(frozenset(state))
    model_options["device"] = device
    return model.to(device), model_options


def _serve(model_dir: Path, output: TextIO) -> None:
    _write(output, progress="loading_runtime")
    import numpy as np
    import torch

    if not torch.cuda.is_available():
        raise RuntimeError("Fun-ASR Nano 定稿需要可用的 CUDA 设备。")
    for name in (
        "configuration.json",
        "config.yaml",
        "model.pt",
        "Qwen3-0.6B/config.json",
    ):
        if not (model_dir / name).is_file():
            raise ValueError(f"Fun-ASR Nano 本地模型缺少文件：{model_dir / name}")
    model, model_options = _load_model(model_dir, output)

    def recognize(audio: np.ndarray, hotwords: list[str], max_tokens: int = 512) -> str:
        inference_options = dict(
            model_options,
            hotwords=hotwords,
            language="中文",
            itn=True,
            max_length=max_tokens,
            llm_dtype="bf16",
            llm_kwargs={"do_sample": False},
        )
        with torch.inference_mode():
            # Decode one PCM segment and keep CUDA allocations warm across previews.
            results, _ = model.inference(
                data_in=[torch.from_numpy(audio)], **inference_options
            )
        if (
            len(results) != 1
            or not isinstance(results[0], dict)
            or not isinstance(results[0].get("text"), str)
        ):
            raise RuntimeError("Fun-ASR Nano 没有返回有效文本。")
        return results[0]["text"].strip()

    _write(output, progress="warming_cuda")
    recognize(np.zeros(SAMPLE_RATE, dtype=np.float32), [], max_tokens=8)
    torch.cuda.synchronize()
    _write(output, ready=True)
    source = sys.stdin.buffer
    while line := source.readline(MAX_REQUEST_BYTES + 1):
        if len(line) > MAX_REQUEST_BYTES:
            while line and not line.endswith(b"\n"):
                line = source.readline(MAX_REQUEST_BYTES + 1)
            _write(output, error="Fun-ASR Nano 请求过长。")
            continue
        try:
            pcm, hotwords = _parse_request(line)
            audio = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768
            _write(output, text=recognize(audio, hotwords))
        except Exception as exc:  # noqa: BLE001 - Return one reply for any request failure.
            _write(output, error=str(exc) or type(exc).__name__)


def main() -> int:
    parser = argparse.ArgumentParser(description="本地 Fun-ASR Nano CUDA 工作进程")
    parser.add_argument("model_dir", type=Path)
    args = parser.parse_args()
    for name in (
        "HF_HUB_OFFLINE",
        "TRANSFORMERS_OFFLINE",
        "MODELSCOPE_OFFLINE",
        "HF_DATASETS_OFFLINE",
        "HF_HUB_DISABLE_TELEMETRY",
        "HF_HUB_DISABLE_IMPLICIT_TOKEN",
    ):
        os.environ[name] = "1"

    # Keep model logs out of the protocol even if a dependency writes to fd 1.
    with os.fdopen(os.dup(sys.stdout.fileno()), "w", encoding="utf-8") as output:
        os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
        try:
            with TemporaryDirectory(prefix="tbdvoice-nano-") as tmp:
                os.environ["NUMBA_CACHE_DIR"] = str(Path(tmp) / "numba")
                os.environ["MPLCONFIGDIR"] = str(Path(tmp) / "matplotlib")
                _serve(args.model_dir.resolve(strict=True), output)
        except Exception as exc:  # noqa: BLE001 - Report startup failures on the protocol.
            _write(output, error=str(exc) or type(exc).__name__)
            return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
