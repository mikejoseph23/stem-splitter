"""Slow-lane end-to-end test (M9): the real server with the real model.

Starts ``create_app`` with the real ``DemucsSeparator`` on a temp cache,
uploads a 30 s fixture, waits for ``done``, fetches every chunk and checks the
stems add back up to the original, then uploads the same bytes again and
expects an instant cache hit.

The fixture is an excerpt of ``test-tracks/1.m4a`` when that exists (it is not
in git), otherwise a synthetic drum/bass/lead mix.
"""

import shutil
import subprocess
import time
from pathlib import Path

import numpy as np
import pytest
from fastapi.testclient import TestClient
from scipy.io import wavfile

from stem_splitter.audio import decode
from stem_splitter.cache import StemCache
from stem_splitter.server import create_app
from tests.test_api import SSEStream, upload

pytestmark = pytest.mark.slow

SECONDS = 30
MODEL_LOAD_TIMEOUT = 180
SEPARATE_TIMEOUT = 300
REAL_TRACK = Path(__file__).resolve().parent.parent / "test-tracks" / "1.m4a"


def _synthetic(sr=44100) -> np.ndarray:
    t = np.arange(SECONDS * sr) / sr
    rng = np.random.default_rng(1)
    kick = np.sin(2 * np.pi * 60 * t) * np.exp(-8 * (t * 2 % 1))
    bass = np.sin(2 * np.pi * 55 * t) * (np.sin(2 * np.pi * 0.5 * t) > 0)
    lead = np.sin(2 * np.pi * 440 * t + 3 * np.sin(2 * np.pi * 5 * t))
    hats = rng.standard_normal(t.size) * np.exp(-30 * (t * 4 % 1))
    left = 0.3 * kick + 0.25 * bass + 0.2 * lead + 0.05 * hats
    right = 0.3 * kick + 0.25 * bass + 0.15 * lead + 0.05 * hats
    return np.column_stack([left, right]).astype(np.float32)


@pytest.fixture(scope="module")
def fixture_wav(tmp_path_factory) -> Path:
    folder = tmp_path_factory.mktemp("e2e")
    out = folder / "excerpt.wav"
    if REAL_TRACK.is_file() and shutil.which("ffmpeg"):
        subprocess.run(
            ["ffmpeg", "-nostdin", "-v", "error", "-y", "-ss", "60", "-t", str(SECONDS),
             "-i", str(REAL_TRACK), "-ar", "44100", "-ac", "2", str(out)],
            check=True,
        )
    else:
        wavfile.write(out, 44100, _synthetic())
    return out


def _fetch_chunks(client, info):
    """Chunks 0..n-1 as one float32 ``[S, 2, N]`` array."""
    parts = []
    for n in range(info["num_chunks"]):
        res = client.get(f"/api/tracks/{info['id']}/chunks/{n}")
        assert res.status_code == 200, f"chunk {n}: {res.status_code}"
        samples = int(res.headers["X-Chunk-Samples"])
        stems = int(res.headers["X-Stems"])
        assert (stems, int(res.headers["X-Channels"])) == (len(info["sources"]), 2)
        planes = np.frombuffer(res.content, dtype="<f4")
        assert planes.size == stems * 2 * samples
        parts.append(planes.reshape(stems, 2, samples))
    return np.concatenate(parts, axis=2)


def test_real_model_end_to_end(tmp_path, fixture_wav):
    data = fixture_wav.read_bytes()
    app = create_app(cache=StemCache(tmp_path / "cache"))
    with TestClient(app) as client:
        deadline = time.monotonic() + MODEL_LOAD_TIMEOUT
        while not client.get("/api/health").json()["model_ready"]:
            assert time.monotonic() < deadline, "model did not load"
            time.sleep(0.5)

        started = time.monotonic()
        res = upload(client, data, "excerpt.wav")
        assert res.status_code == 200
        info = res.json()
        assert info["sources"] == ["drums", "bass", "other", "vocals"]
        assert info["num_chunks"] >= 3

        stream = SSEStream(client, f"/api/tracks/{info['id']}/events")
        try:
            seen = set()
            while True:
                event, payload = stream.next(timeout=SEPARATE_TIMEOUT)
                if event == "chunk_ready":
                    seen.add(payload["index"])
                elif event == "done":
                    break
                elif event == "error":
                    pytest.fail(f"separation failed: {payload}")
                elif event == "state" and payload["state"] == "done":
                    break
        finally:
            stream.close()
        elapsed = time.monotonic() - started
        print(f"\nseparated {SECONDS}s in {elapsed:.1f}s")

        done = client.get(f"/api/tracks/{info['id']}").json()
        assert done["complete"] is True and all(done["chunks_ready"])

        stems = _fetch_chunks(client, done)
        original = decode(fixture_wav)
        assert stems.shape == (4, 2, original.shape[1])
        assert np.isfinite(stems).all()
        residual = stems.sum(axis=0) - original
        rel = np.linalg.norm(residual) / np.linalg.norm(original)
        print(f"relative residual {rel:.4f}, device {client.get('/api/health').json()['device']}")
        assert rel < 0.15, f"stems differ from the original by {rel:.1%} (relative RMS)"
        assert np.abs(stems).max() < 4.0

        # Same bytes again: no new job, same id, answered from the cache.
        t0 = time.monotonic()
        again = upload(client, data, "excerpt-again.wav")
        quick = time.monotonic() - t0
        assert again.status_code == 200
        second = again.json()
        assert second["id"] == done["id"] and second["complete"] is True
        assert quick < 2.0, f"cache hit took {quick:.2f}s"
        assert len(client.get("/api/tracks").json()) == 1
