"""Leading digital silence and audible onset in PCM16 replies."""

from struct import iter_unpack

PCM_SAMPLE_BYTES = 2
STARTUP_DITHER_MS = 2
STARTUP_DITHER_PEAK = 8


class PcmOnset:
    """Timestamp the first 2 ms PCM block at or above roughly -48 dBFS RMS."""

    def __init__(self, sample_rate: int) -> None:
        self._sample_rate = sample_rate
        self._window = max(1, sample_rate * 2 // 1000)
        self._window_seconds = self._window / sample_rate
        self._threshold = 128**2 * self._window
        self.reset()

    def reset(self) -> None:
        self._count = 0
        self._energy = 0
        self._start = 0.0

    def observe(self, pcm: memoryview, dac_start: float) -> float | None:
        if self._count and dac_start - self._start >= self._window_seconds:
            self.reset()
        for offset, (sample,) in enumerate(iter_unpack("<h", pcm)):
            if not self._count:
                self._start = dac_start + offset / self._sample_rate
            self._count += 1
            self._energy += sample * sample
            if self._count == self._window:
                if self._energy >= self._threshold:
                    return self._start
                self._count = self._energy = 0
        return None


class LeadingSilenceTrimmer:
    """Pass the first quiet samples through, then skip a bounded run of zeros.

    Every nonzero PCM16 sample is preserved. Within the first 2 ms only, samples
    up to 8 counts in either direction are treated as possible startup dither
    and do not prevent trimming later zeros. Each call returns complete samples
    ready for playback without lookahead.
    """

    def __init__(
        self, sample_rate: int = 24_000, *, keep_ms: int = 40, max_trim_ms: int = 180
    ) -> None:
        if sample_rate <= 0 or min(keep_ms, max_trim_ms) < 0:
            raise ValueError("Invalid leading-silence trim settings")
        self._keep_bytes = sample_rate * keep_ms // 1000 * PCM_SAMPLE_BYTES
        self._trim_bytes = sample_rate * max_trim_ms // 1000 * PCM_SAMPLE_BYTES
        self._startup_bytes = min(
            self._keep_bytes, sample_rate * STARTUP_DITHER_MS // 1000 * PCM_SAMPLE_BYTES
        )
        self._partial = b""
        self._done_trimming = self._trim_bytes == 0
        self.trimmed_samples = 0

    def feed(self, pcm: bytes) -> bytes:
        if self._partial:
            pcm = self._partial + pcm
        full_bytes = len(pcm) - len(pcm) % PCM_SAMPLE_BYTES
        self._partial = pcm[full_bytes:]
        pcm = pcm[:full_bytes]
        if not pcm or self._done_trimming:
            return pcm

        startup = min(len(pcm), self._startup_bytes)
        if startup:
            self._startup_bytes -= startup
            self._keep_bytes -= startup
            if any(
                abs(value) > STARTUP_DITHER_PEAK
                for (value,) in iter_unpack("<h", pcm[:startup])
            ):
                self._done_trimming = True
                return pcm

        remainder = pcm[startup:]
        zero_bytes = len(remainder) - len(remainder.lstrip(b"\x00"))
        zero_bytes -= zero_bytes % PCM_SAMPLE_BYTES
        keep = min(zero_bytes, self._keep_bytes)
        trim = min(zero_bytes - keep, self._trim_bytes)
        self._keep_bytes -= keep
        self._trim_bytes -= trim
        self.trimmed_samples += trim // PCM_SAMPLE_BYTES
        self._done_trimming = self._trim_bytes == 0 or zero_bytes < len(remainder)
        cut = startup + keep
        return pcm[:cut] + pcm[cut + trim :] if trim else pcm

    def finish(self) -> None:
        if self._partial:
            raise ValueError("PCM16 stream ended with an incomplete sample")
