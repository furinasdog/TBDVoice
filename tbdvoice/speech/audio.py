"""Low-latency mono PCM16 capture and playback using PortAudio."""

import asyncio
from collections import deque
from threading import Lock
from time import perf_counter

import sounddevice as sd

from .echo import PlaybackEchoFilter
from .playback import PcmOnset
from .recognition import ASR_SAMPLE_RATE

PCM_SAMPLE_BYTES = 2
INPUT_FRAME_MS = 40
INPUT_FRAME_BYTES = ASR_SAMPLE_RATE * INPUT_FRAME_MS * PCM_SAMPLE_BYTES // 1000
OUTPUT_BUFFER_SECONDS = 1


def _open_audio_stream(stream_type, kind, device, **kwargs):
    hosts = sd.query_hostapis()
    preferred = next(
        (
            host[f"default_{kind}_device"]
            for host in hosts
            if host["name"] == "Windows WASAPI"
        ),
        -1,
    )
    candidates = [preferred, None] if device is None and preferred >= 0 else [device]

    for candidate in candidates:
        stream = None
        try:
            selected = sd.query_devices(candidate, kind)
            host_name = hosts[selected["hostapi"]]["name"]
            settings = (
                sd.WasapiSettings(auto_convert=True)
                if host_name == "Windows WASAPI"
                else None
            )
            stream = stream_type(
                device=candidate,
                channels=1,
                dtype="int16",
                latency="low",
                extra_settings=settings,
                **kwargs,
            )
            stream.start()
            return stream
        except sd.PortAudioError:
            if stream is not None:
                stream.close()
            if candidate == candidates[-1]:
                raise


class Microphone:
    """Async iterator of microphone frames. Muting sends same-length silence."""

    def __init__(self, *, device: int | str | None = None):
        self._device = device
        self._stream = None
        self._muted = False
        self._capture_origin = None
        self._timing_valid = True

    # 让会话只读取得有效的录音起点。
    @property
    def capture_origin(self) -> float | None:
        """Estimated perf_counter time of the first delivered PCM sample."""
        return self._capture_origin if self._timing_valid else None

    def set_muted(self, muted: bool) -> None:
        self._muted = muted

    def reset_timing(self) -> None:
        """Align the capture clock to the next recognition task's first frame."""
        self._capture_origin = None
        self._timing_valid = True

    async def __aenter__(self):
        self._loop = asyncio.get_running_loop()
        self._frames = asyncio.Queue(maxsize=1000 // INPUT_FRAME_MS)
        self._input_pending = bytearray()
        self._input_start = 0.0
        self._input_overflow = False
        self.reset_timing()
        self._stream = _open_audio_stream(
            sd.RawInputStream,
            "input",
            self._device,
            samplerate=ASR_SAMPLE_RATE,
            callback=self._capture,
            finished_callback=self._stopped,
        )
        return self

    async def __aexit__(self, *_exc):
        stream, self._stream = self._stream, None
        stream.close()
        self._enqueue(None)

    def __aiter__(self):
        return self

    async def __anext__(self) -> bytes:
        if self._stream is None:
            raise StopAsyncIteration
        packet = await self._frames.get()
        if packet is None:
            if self._stream is None:
                raise StopAsyncIteration
            raise RuntimeError("Microphone stream stopped")
        pcm, captured_at = packet
        if self._capture_origin is None:
            self._capture_origin = captured_at
        return bytes(len(pcm)) if self._muted else pcm

    def _enqueue(self, packet, overflow=False):
        full = self._frames.full()
        if full:
            self._frames.get_nowait()
        if (full or overflow) and self._capture_origin is not None:
            self._timing_valid = False
        self._frames.put_nowait(packet)

    def _capture(self, data, _frames, timing, status):
        if status.input_overflow:
            self._input_pending.clear()
            self._input_overflow = True
        if not self._input_pending:
            self._input_start = (
                perf_counter() + timing.inputBufferAdcTime - timing.currentTime
            )
        self._input_pending.extend(bytes(len(data)) if self._muted else data)
        while len(self._input_pending) >= INPUT_FRAME_BYTES:
            frame = bytes(self._input_pending[:INPUT_FRAME_BYTES])
            del self._input_pending[:INPUT_FRAME_BYTES]
            self._loop.call_soon_threadsafe(
                self._enqueue, (frame, self._input_start), self._input_overflow
            )
            self._input_start += INPUT_FRAME_MS / 1000
            self._input_overflow = False

    def _stopped(self):
        self._loop.call_soon_threadsafe(self._enqueue, None)


class PcmPlayer:
    """Keeps the output device warm and plays arriving audio as soon as possible."""

    def __init__(self, *, sample_rate: int = 24_000, device: int | str | None = None):
        self.sample_rate = sample_rate
        self._device = device
        self._stream = None
        self.first_playback_at: float | None = None
        self.first_audible_at: float | None = None
        self._onset = PcmOnset(sample_rate)
        self._buffer_lock = Lock()
        self._echo = PlaybackEchoFilter(ASR_SAMPLE_RATE, sample_rate)

    async def __aenter__(self):
        self._loop = asyncio.get_running_loop()
        self._echo = PlaybackEchoFilter(ASR_SAMPLE_RATE, self.sample_rate)
        self._changed = asyncio.Event()
        self._chunks = deque()
        self._pending = memoryview(b"")
        self._queued_bytes = 0
        self._copied_bytes = 0
        self._utterance_start = 0
        self._dac_end = 0.0
        self._finished = False
        self.first_playback_at = None
        self.first_audible_at = None
        self._stream = _open_audio_stream(
            sd.RawOutputStream,
            "output",
            self._device,
            samplerate=self.sample_rate,
            callback=self._play,
            finished_callback=self._stopped,
        )
        return self

    async def __aexit__(self, *_exc):
        stream, self._stream = self._stream, None
        stream.close()
        self._mark_finished()

    async def write(self, pcm: bytes) -> None:
        self._check_active()
        if not pcm:
            return
        if len(pcm) % PCM_SAMPLE_BYTES:
            raise ValueError("PCM16 playback requires complete samples")
        buffer_limit = self.sample_rate * PCM_SAMPLE_BYTES * OUTPUT_BUFFER_SECONDS
        while True:
            with self._buffer_lock:
                if self._queued_bytes - self._copied_bytes < buffer_limit:
                    self._queued_bytes += len(pcm)
                    self._chunks.append(pcm)
                    return
            await self._await_callback()

    async def drain(self) -> None:
        """Wait until all queued audio has reached its estimated device playback time."""
        self._check_active()
        while True:
            with self._buffer_lock:
                if self._copied_bytes == self._queued_bytes:
                    remaining = self._dac_end - perf_counter()
                    break
            await self._await_callback()
        if remaining > 0:
            await asyncio.sleep(remaining)
        with self._buffer_lock:
            self._utterance_start = self._copied_bytes

    def discard(self) -> float:
        """Drop queued PCM and estimate when samples already given to the DAC end."""
        with self._buffer_lock:
            self._chunks.clear()
            self._pending = memoryview(b"")
            self._queued_bytes = self._copied_bytes
            self._utterance_start = self._copied_bytes
            stopped_at = max(self._dac_end, perf_counter())
        self._changed.set()
        return stopped_at

    def suppress_echo(self, pcm: bytes, captured_at: float) -> bytes:
        return self._echo.suppress(pcm, captured_at)

    def _check_active(self) -> None:
        if self._stream is None or self._finished:
            raise RuntimeError("Audio output stream stopped")

    async def _await_callback(self) -> None:
        await self._changed.wait()
        self._changed.clear()
        self._check_active()

    def _play(self, data, _frames, timing, _status):
        output = memoryview(data).cast("B")
        with self._buffer_lock:
            copied, dac_start = self._fill_output(output, timing)
        if copied:
            self._echo.record(dac_start, bytes(output[:copied]))
            self._loop.call_soon_threadsafe(self._changed.set)

    def _fill_output(self, output: memoryview, timing) -> tuple[int, float]:
        copied = 0
        while copied < len(output):
            if not self._pending:
                try:
                    self._pending = memoryview(self._chunks.popleft())
                except IndexError:
                    break
            size = min(len(output) - copied, len(self._pending))
            output[copied : copied + size] = self._pending[:size]
            self._pending = self._pending[size:]
            copied += size
        output[copied:] = bytes(len(output) - copied)

        if not copied:
            return 0, 0.0
        device_delay = max(0.0, timing.outputBufferDacTime - timing.currentTime)
        dac_start = perf_counter() + device_delay
        if self._copied_bytes == self._utterance_start:
            self.first_playback_at = dac_start
            self.first_audible_at = None
            self._onset.reset()
        if self.first_audible_at is None:
            self.first_audible_at = self._onset.observe(output[:copied], dac_start)
        self._dac_end = dac_start + copied / (self.sample_rate * PCM_SAMPLE_BYTES)
        self._copied_bytes += copied
        return copied, dac_start

    def _stopped(self):
        self._loop.call_soon_threadsafe(self._mark_finished)

    def _mark_finished(self):
        self._finished = True
        self._changed.set()
