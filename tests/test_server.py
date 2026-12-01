"""Smoke tests for the local server. The full API suite lives in test_api.py (M6)."""

import time

import numpy as np
import pytest
from fastapi.testclient import TestClient

from stem_splitter.cache import StemCache
from stem_splitter.engine import FakeSeparator
from stem_splitter.server import create_app


@pytest.fixture
def client(tmp_path):
    app = create_app(
        cache=StemCache(tmp_path / "cache"),
        separator=FakeSeparator(),
        chunk_samples=44100,  # 1 s chunks: the 2 s fixture has 2 chunks
    )
    with TestClient(app) as c:
        yield c


def _upload(client, path, name=None):
    with open(path, "rb") as f:
        return client.post("/api/tracks", files={"file": (name or path.name, f, "audio/wav")})


def _wait_complete(client, track_id, timeout=10.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        info = client.get(f"/api/tracks/{track_id}").json()
        if info["complete"]:
            return info
        time.sleep(0.05)
    raise AssertionError("track did not complete")


def test_health_reports_ready_fake_model(client):
    body = client.get("/api/health").json()
    assert body["model"] == "fake"
    assert body["model_ready"] is True


def test_upload_separates_and_serves_a_chunk(client, synthetic_wav):
    res = _upload(client, synthetic_wav)
    assert res.status_code == 200
    info = res.json()
    assert info["id"].endswith("-fake")
    assert info["title"] == "test_input"
    assert info["num_chunks"] == 2
    _wait_complete(client, info["id"])

    chunk = client.get(f"/api/tracks/{info['id']}/chunks/0")
    assert chunk.status_code == 200
    n = int(chunk.headers["x-chunk-samples"])
    stems = int(chunk.headers["x-stems"])
    assert (n, stems, chunk.headers["x-channels"]) == (44100, 4, "2")
    assert len(chunk.content) == stems * 2 * n * 4
    # Stems sum back to the input (FakeSeparator), up to int16 cache rounding.
    planes = np.frombuffer(chunk.content, dtype="<f4").reshape(stems, 2, n)
    assert np.abs(planes.sum(axis=0)).max() > 0.1

    assert client.get(f"/api/tracks/{info['id']}/chunks/9").status_code == 404
    peaks = client.get(f"/api/tracks/{info['id']}/peaks").json()
    assert peaks["buckets"] > 0


def test_same_file_twice_is_a_cache_hit(client, synthetic_wav):
    first = _upload(client, synthetic_wav).json()
    _wait_complete(client, first["id"])
    second = _upload(client, synthetic_wav).json()
    assert second["id"] == first["id"]
    assert second["complete"] is True
    assert len(client.get("/api/tracks").json()) == 1


def test_non_audio_upload_is_422_and_leaves_no_track(client, tmp_path):
    bad = tmp_path / "notes.txt"
    bad.write_text("this is not audio")
    res = _upload(client, bad)
    assert res.status_code == 422
    assert "notes.txt" in res.json()["detail"]
    assert client.get("/api/tracks").json() == []


def test_unknown_track_and_unready_chunk_status_codes(client):
    assert client.get("/api/tracks/nope-fake").status_code == 404
    assert client.get("/api/tracks/nope-fake/chunks/0").status_code == 404
    assert client.get("/api/tracks/nope-fake/events").status_code == 404


def test_stem_wav_and_delete(client, synthetic_wav):
    info = _upload(client, synthetic_wav).json()
    _wait_complete(client, info["id"])
    wav = client.get(f"/api/tracks/{info['id']}/stems/drums.wav")
    assert wav.status_code == 200
    assert wav.content[:4] == b"RIFF"
    assert len(wav.content) == int(wav.headers["content-length"])
    assert client.get(f"/api/tracks/{info['id']}/stems/kazoo.wav").status_code == 404

    assert client.delete(f"/api/tracks/{info['id']}").status_code == 204
    assert client.get(f"/api/tracks/{info['id']}").status_code == 404


def test_unseparated_chunk_and_stem_wav_are_409(tmp_path, synthetic_wav):
    app = create_app(
        cache=StemCache(tmp_path / "cache"),
        separator=FakeSeparator(delay=0.5),
        chunk_samples=44100,
    )
    with TestClient(app) as c:
        info = _upload(c, synthetic_wav).json()
        # Chunk 1 cannot be done before ~1 s of work has passed.
        assert c.get(f"/api/tracks/{info['id']}/chunks/1").status_code == 409
        assert c.get(f"/api/tracks/{info['id']}/stems/bass.wav").status_code == 409
