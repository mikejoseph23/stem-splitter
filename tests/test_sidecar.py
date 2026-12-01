"""Sidecar protocol tests (M4): the fake model fast, the real model slow.

The sidecar is started as a real subprocess the way the native app starts it,
so these cover the framing (JSON line plus raw float32 payload), the error
path that keeps the stream in sync, and a clean exit on ``quit`` and on EOF.
"""

import json
import subprocess
import sys

import numpy as np
import pytest

from stem_splitter.engine import FakeSeparator

SEG_SMALL = 1000


def _start(*args: str) -> subprocess.Popen:
    return subprocess.Popen(
        [sys.executable, "-m", "stem_splitter.sidecar", *args],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    )


def _read_line(proc: subprocess.Popen) -> dict:
    return json.loads(proc.stdout.readline())


def _send(proc: subprocess.Popen, message: dict, payload: bytes = b"") -> None:
    proc.stdin.write(json.dumps(message).encode() + b"\n" + payload)
    proc.stdin.flush()


def _read_stems(proc: subprocess.Popen, stems: int, seg: int) -> np.ndarray:
    raw = proc.stdout.read(stems * 2 * seg * 4)
    assert len(raw) == stems * 2 * seg * 4
    return np.frombuffer(raw, dtype="<f4").reshape(stems, 2, seg)


def _window(seg: int, seed: int = 0) -> np.ndarray:
    return np.random.default_rng(seed).standard_normal((2, seg)).astype("<f4")


def _finish(proc: subprocess.Popen) -> None:
    _send(proc, {"op": "quit"})
    assert proc.wait(timeout=30) == 0


@pytest.fixture
def fake():
    proc = _start("--fake", "--segment-samples", str(SEG_SMALL))
    yield proc
    if proc.poll() is None:
        proc.kill()
    proc.stdin.close()
    proc.stdout.close()
    proc.stderr.close()


class TestFakeSidecar:
    def test_hello_describes_the_model(self, fake):
        _send(fake, {"op": "hello"})
        reply = _read_line(fake)
        assert reply == {
            "ok": True, "model": "htdemucs", "sources": ["drums", "bass", "other", "vocals"],
            "samplerate": 44100, "channels": 2, "segment_samples": SEG_SMALL, "device": "fake",
        }
        _finish(fake)

    def test_default_window_is_the_real_one(self):
        proc = _start("--fake")
        try:
            _send(proc, {"op": "hello"})
            assert _read_line(proc)["segment_samples"] == 343980
            _finish(proc)
        finally:
            proc.kill()
            proc.wait()
            for s in (proc.stdin, proc.stdout, proc.stderr):
                s.close()

    def test_infer_round_trip_returns_mix_over_s(self, fake):
        mix = _window(SEG_SMALL)
        _send(fake, {"op": "infer"}, mix.tobytes())
        assert _read_line(fake) == {"ok": True}
        stems = _read_stems(fake, 4, SEG_SMALL)
        for k in range(4):
            assert np.array_equal(stems[k], mix / np.float32(4))
        assert np.allclose(stems.sum(axis=0), mix, atol=1e-6)
        _finish(fake)

    def test_fake_matches_the_python_fake_separator(self, fake):
        # Same rule as FakeSeparator (input / S), so the two fakes agree.
        mix = _window(SEG_SMALL, seed=3)
        _send(fake, {"op": "infer"}, mix.tobytes())
        assert _read_line(fake) == {"ok": True}
        stems = _read_stems(fake, 4, SEG_SMALL)
        sep = FakeSeparator()
        from stem_splitter.engine import ChunkPlan

        out = sep.separate_chunk(sep.prepare(mix), ChunkPlan(SEG_SMALL, SEG_SMALL), 0)
        assert np.array_equal(stems, out)
        _finish(fake)

    def test_requests_are_answered_in_order_on_one_stream(self, fake):
        for seed in range(3):
            mix = _window(SEG_SMALL, seed)
            _send(fake, {"op": "infer"}, mix.tobytes())
            assert _read_line(fake) == {"ok": True}
            assert np.array_equal(_read_stems(fake, 4, SEG_SMALL)[0], mix / np.float32(4))
            _send(fake, {"op": "hello"})
            assert _read_line(fake)["ok"] is True
        _finish(fake)

    def test_bad_requests_get_an_error_and_the_stream_stays_usable(self, fake):
        _send(fake, {"op": "dance"})
        reply = _read_line(fake)
        assert reply["ok"] is False and "dance" in reply["error"]
        fake.stdin.write(b"this is not json\n")
        fake.stdin.flush()
        assert _read_line(fake)["ok"] is False
        _send(fake, {"op": "hello"})
        assert _read_line(fake)["ok"] is True
        _finish(fake)

    def test_stdout_carries_only_protocol_bytes(self, fake):
        # A library that prints must not corrupt the stream: print goes to stderr.
        _send(fake, {"op": "hello"})
        _read_line(fake)
        _finish(fake)
        assert fake.stdout.read() == b""

    def test_end_of_stdin_exits_cleanly(self, fake):
        fake.stdin.close()
        assert fake.wait(timeout=30) == 0

    def test_truncated_infer_payload_exits_nonzero(self, fake):
        _send(fake, {"op": "infer"}, b"\x00" * 100)
        fake.stdin.close()
        assert fake.wait(timeout=30) == 1

    def test_logs_go_to_stderr(self, fake):
        _finish(fake)
        assert b"ready" in fake.stderr.read()


@pytest.mark.slow
class TestRealSidecar:
    """The real model on whatever device is available: protocol and equality with ``apply_model``."""

    def test_round_trip_with_the_real_model(self):
        proc = _start("--model", "htdemucs")
        try:
            _send(proc, {"op": "hello"})
            hello = _read_line(proc)
            assert hello["ok"] is True
            assert hello["model"] == "htdemucs"
            assert hello["sources"] == ["drums", "bass", "other", "vocals"]
            assert hello["segment_samples"] == 343980
            seg = hello["segment_samples"]

            mix = _window(seg, seed=7) * np.float32(0.3)
            _send(proc, {"op": "infer"}, mix.tobytes())
            assert _read_line(proc) == {"ok": True}
            stems = _read_stems(proc, 4, seg)
            assert np.isfinite(stems).all()

            # Same input, same output.
            _send(proc, {"op": "infer"}, mix.tobytes())
            assert _read_line(proc) == {"ok": True}
            assert np.array_equal(_read_stems(proc, 4, seg), stems)

            # And it is what apply_model gives for the window, in this process.
            import torch
            from demucs.apply import apply_model
            from demucs.pretrained import get_model

            net = get_model("htdemucs").eval().to(hello["device"])
            with torch.inference_mode():
                ref = apply_model(net, torch.from_numpy(mix.copy()).unsqueeze(0),
                                  shifts=0, split=False, device=hello["device"])[0].cpu().numpy()
            assert np.abs(ref - stems).max() <= 1e-6

            _finish(proc)
        finally:
            if proc.poll() is None:
                proc.kill()
            proc.wait()
            for s in (proc.stdin, proc.stdout, proc.stderr):
                s.close()
