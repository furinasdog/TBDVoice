import asyncio
import json
import os
from collections.abc import AsyncGenerator, Sequence
from pathlib import Path
from time import monotonic

import httpx

API_ORIGIN = "https://maas.qianwenaiapi.com"
INFERENCE_URL = "wss://maas.qianwenaiapi.com/api-ws/v1/inference"
DEFAULT_LLM_MODEL = "qwen4-35b-a3b"
CHAT_LIMITS = httpx.Limits(
    max_connections=4, max_keepalive_connections=2, keepalive_expiry=60
)
_SSE_DRAIN_TIMEOUT = 0.2
_PRECONNECT_TIMEOUT = 2.5
_PRECONNECT_IDLE_SECONDS = 45


def api_key_from_file(path: Path) -> str:
    key = os.getenv("DASHSCOPE_API_KEY", "").strip()
    if not key:
        try:
            key = path.read_text(encoding="utf-8-sig").strip()
        except FileNotFoundError:
            raise ValueError(
                f"设置 DASHSCOPE_API_KEY 或在 {path} 保存千问 AI 平台 API Key。"
            ) from None
    if (
        not key.startswith("sk-")
        or not key.isascii()
        or any(char.isspace() for char in key)
    ):
        raise ValueError("API Key 格式不正确，请单独保存千问 AI 平台按量付费密钥。")
    if key.startswith("sk-sp-"):
        raise ValueError(
            "此工具使用千问 AI 平台按量付费接口，请换用与该接口配套的 API Key。"
        )
    return key


class ChatClient:
    def __init__(
        self, client: httpx.AsyncClient, api_key: str, model: str, max_tokens: int
    ):
        self.client = client
        self.api_key = api_key
        self.model = model
        self.max_tokens = max_tokens
        self._preconnect_lock = asyncio.Lock()
        self._last_http_activity: float | None = None

    async def preconnect(self) -> None:
        """Warm the HTTP pool with a read-only request while no turn is pending."""
        if self._preconnect_lock.locked():
            return
        async with self._preconnect_lock:
            if self.client.is_closed or (
                self._last_http_activity is not None
                and monotonic() - self._last_http_activity < _PRECONNECT_IDLE_SECONDS
            ):
                return
            try:
                async with asyncio.timeout(_PRECONNECT_TIMEOUT):
                    response = await self.client.get(
                        f"{API_ORIGIN}/compatible-mode/v1/models",
                        headers={"Authorization": f"Bearer {self.api_key}"},
                        follow_redirects=False,
                    )
            except (TimeoutError, httpx.RequestError):
                return
            if response.is_success:
                self._record_http_activity(response)

    def _record_http_activity(self, response: httpx.Response) -> None:
        directives = response.headers.get_list("connection", split_commas=True)
        reusable = "close" not in (directive.lower() for directive in directives)
        self._last_http_activity = monotonic() if reusable else None

    async def reply(
        self, messages: Sequence[dict[str, str]]
    ) -> AsyncGenerator[str, None]:
        payload = {
            "model": self.model,
            "messages": list(messages),
            "stream": True,
            "enable_thinking": False,
            "temperature": 0.4,
            "max_tokens": self.max_tokens,
        }
        async with self.client.stream(
            "POST",
            f"{API_ORIGIN}/compatible-mode/v1/chat/completions",
            headers={
                "Authorization": f"Bearer {self.api_key}",
                "Accept": "text/event-stream",
            },
            json=payload,
        ) as response:
            if not response.is_success:
                try:
                    await response.aread()
                    error = response.json()
                    detail = _error_detail(error.get("error", error))
                except (ValueError, AttributeError):
                    detail = ""
                raise RuntimeError(
                    f"千问 LLM HTTP {response.status_code} {detail}".rstrip()
                )

            data_lines = []
            lines = response.aiter_lines()
            async for line in lines:
                if line.startswith("data:"):
                    data_lines.append(line[5:].removeprefix(" "))
                if line or not data_lines:
                    continue
                data = "\n".join(data_lines)
                data_lines.clear()
                if data == "[DONE]":
                    # Read the HTTP terminator to return this connection to the pool.
                    try:
                        async with asyncio.timeout(_SSE_DRAIN_TIMEOUT):
                            async for _ in lines:
                                pass
                    except (TimeoutError, httpx.RequestError):
                        self._last_http_activity = None
                    else:
                        self._record_http_activity(response)
                    return
                event = json.loads(data)
                if event.get("error"):
                    raise RuntimeError(f"千问 LLM {_error_detail(event['error'])}")
                for choice in event.get("choices", []):
                    delta = choice.get("delta") or {}
                    content = delta.get("content")
                    if isinstance(content, str) and content:
                        yield content

        raise RuntimeError("千问 LLM 文本流提前断开。")


def _error_detail(error: object) -> str:
    if isinstance(error, dict):
        return " ".join(
            str(error.get(field, "")) for field in ("code", "message")
        ).strip()
    return str(error)
