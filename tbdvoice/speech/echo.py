"""Suppress microphone audio that matches recently played PCM."""

from collections import deque
from threading import Lock

import numpy as np

_LOOKBEHIND_SECONDS = 0.240
_CLOCK_MARGIN_SECONDS = 0.025
_MIN_CORRELATION = 0.68
_QUIET_RMS = 80


class PlaybackEchoFilter:
    """Use the output-device clock to search for acoustic delay and estimate echo gain."""

    def __init__(self, input_rate: int, output_rate: int) -> None:
        self._input_rate = input_rate
        self._output_rate = output_rate
        self._frames: deque[tuple[float, bytes]] = deque()
        self._lock = Lock()

    def record(self, dac_start: float, pcm: bytes) -> None:
        # The PortAudio thread keeps a small reference to the samples sent to the DAC.
        with self._lock:
            self._frames.append((dac_start, pcm))
            while self._frames[0][0] < dac_start - 1.0:
                self._frames.popleft()

    def suppress(self, pcm: bytes, captured_at: float) -> bytes:
        with self._lock:
            frames = tuple(self._frames)
        if not frames or not pcm:
            return pcm

        samples = np.frombuffer(pcm, dtype="<i2").astype(np.float32)
        # Center the signals so a DC offset cannot count as matching speech.
        centered = samples - samples.mean()
        input_power = float(centered @ centered)
        if input_power < len(samples) * _QUIET_RMS**2:
            return pcm

        before = round(_LOOKBEHIND_SECONDS * self._input_rate)
        after = round(_CLOCK_MARGIN_SECONDS * self._input_rate)
        start = captured_at - before / self._input_rate
        reference = np.zeros(before + len(samples) + after, dtype=np.float32)
        for dac_start, output in frames:
            start_index = round((dac_start - start) * self._input_rate)
            sample_count = len(output) // 2
            stop_index = start_index + round(
                sample_count * self._input_rate / self._output_rate
            )
            left, right = max(0, start_index), min(len(reference), stop_index)
            if left < right:
                played = np.frombuffer(output, dtype="<i2")
                positions = (np.arange(left, right) - start_index) * (
                    self._output_rate / self._input_rate
                )
                reference[left:right] = np.interp(
                    positions, np.arange(sample_count), played
                )
        if not reference.any():
            return pcm

        # Compare the mic frame with every possible delay in the playback window.
        count = len(samples)
        total = np.concatenate(([0.0], np.cumsum(reference, dtype=np.float64)))
        energy = np.concatenate(([0.0], np.cumsum(reference**2, dtype=np.float64)))
        sums = total[count:] - total[:-count]
        power = energy[count:] - energy[:-count] - sums**2 / count
        dots = np.correlate(reference, centered, mode="valid")
        similarity = np.abs(dots) / np.sqrt(input_power * np.maximum(power, 1.0))
        delay = int(np.argmax(similarity))
        if similarity[delay] < _MIN_CORRELATION or power[delay] < count * _QUIET_RMS**2:
            return pcm

        echo = reference[delay : delay + count] - sums[delay] / count
        residual = centered - echo * (dots[delay] / power[delay])
        if float(residual @ residual) < count * _QUIET_RMS**2:
            return bytes(len(pcm))
        return np.clip(residual, -32768, 32767).astype("<i2").tobytes()
