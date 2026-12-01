"""Integration tests for the HTTP API (M6).

Everything runs in-process with ``TestClient``, a temp cache and a test
separator that the test controls chunk by chunk, so nothing here depends on
timing. ``GatedSeparator`` blocks every chunk until the test releases it and
fills stem ``s``, channel ``c``, chunk ``i`` with a known constant, which makes
the planar layout and chunk mapping exact.

Audio is a few thousand samples with ``chunk_samples=1000``: six chunks, the
last one short, and each upload decodes in a few milliseconds.
"""

import asyncio
import hashlib
import io
import json
import threading
import time

import numpy as np
import pytest
from fastapi.testclient import TestClient
from scipy.io import wavfile

from stem_splitter.audio import encode_wav
from stem_splitter.cache import StemCache
from stem_splitter.engine import ChunkPlan, FakeSeparator
from stem_splitter.server import create_app

CHUNK = 1000
SAMPLES = 5500  # chunks 0..4 of 1000 samples and a final chunk of 500
NUM_CHUNKS = 6
SOURCES = ["drums", "bass", "other", "vocals"]
TRACK_INFO_KEYS = {
    "id", "title", "model", "sources", "samplerate", "channels", "num_samples",
    "duration", "chunk_samples", "num_chunks", "chunks_ready", "complete",
}
WAIT = 10.0  # generous upper bound for anything that should happen "now"


def stem_value(stem: int, channel: int, chunk: int) -> float:
    """The constant ``GatedSeparator`` writes for one stem, channel and chunk."""
    return (stem * 10 + channel + 1) / 100 + chunk / 1000


class GatedSeparator:
    """Separator that computes exactly the chunks the test lets it.

    Each ``separate_chunk`` call records itself, then waits for a permit from
    ``release``. ``open()`` removes the gate for good. ``fail_at`` raises on
    that chunk index (after any permit), to exercise the error path.
    """

    name = "gated"

    def __init__(self, fail_at=None):
        self.sources = list(SOURCES)
        self.fail_at = fail_at
        self.prepare_calls = 0
        self.calls: list[int] = []  # chunk indexes, in the order they started
        self._permits = threading.Semaphore(0)
        self._cond = threading.Condition()
        self._open = False

    # -- test controls

    def release(self, n: int = 1) -> None:
        for _ in range(n):
            self._permits.release()

    def open(self) -> None:
        self._open = True
        self.release(1000)

    def wait_for_calls(self, count: int) -> None:
        with self._cond:
            assert self._cond.wait_for(lambda: len(self.calls) >= count, WAIT), (
                f"worker did not reach chunk call #{count}; calls so far: {self.calls}"
            )

    # -- Separator protocol

    def prepare(self, wav):
        self.prepare_calls += 1
        return wav

    def separate_chunk(self, prepared, plan: ChunkPlan, index: int):
        with self._cond:
            self.calls.append(index)
            self._cond.notify_all()
        if not self._open and not self._permits.acquire(timeout=WAIT):
            raise AssertionError(f"chunk {index} was never released")
        if self.fail_at == index:
            raise RuntimeError(f"boom on chunk {index}")
        start, end = plan.bounds(index)
        out = np.empty((len(self.sources), 2, end - start), dtype=np.float32)
        for s in range(len(self.sources)):
            for c in range(2):
                out[s, c] = stem_value(s, c, index)
        return out


# ------------------------------------------------------------------ helpers


def wav_bytes(tmp_path, freq=440.0, samples=SAMPLES, name="src.wav") -> bytes:
    t = np.arange(samples, dtype=np.float32) / 44100
    wav = np.stack([0.5 * np.sin(2 * np.pi * freq * t), 0.4 * np.sin(2 * np.pi * freq * 1.5 * t)])
    path = tmp_path / name
    encode_wav(path, wav.astype(np.float32))
    return path.read_bytes()


def upload(client, data: bytes, name="song.wav"):
    return client.post("/api/tracks", files={"file": (name, data, "audio/wav")})


def wait_complete(client, track_id):
    deadline = time.monotonic() + WAIT
    while time.monotonic() < deadline:
        info = client.get(f"/api/tracks/{track_id}").json()
        if info["complete"]:
            return info
        time.sleep(0.01)
    raise AssertionError("track did not complete")


def make_client(tmp_path, separator, **kwargs):
    kwargs.setdefault("chunk_samples", CHUNK)
    app = create_app(cache=StemCache(tmp_path / "cache"), separator=separator, **kwargs)
    return TestClient(app)


@pytest.fixture
def gate():
    return GatedSeparator()


@pytest.fixture
def gated_client(tmp_path, gate):
    """A client whose chunks only compute when the test releases them."""
    with make_client(tmp_path, gate) as c:
        try:
            yield c
        finally:
            gate.open()  # never leave the worker blocked at shutdown


@pytest.fixture
def free_client(tmp_path):
    """A client with an ungated separator (the gate is open from the start)."""
    sep = GatedSeparator()
    sep.open()
    with make_client(tmp_path, sep) as c:
        c.sep = sep
        yield c


@pytest.fixture
def audio(tmp_path):
    return wav_bytes(tmp_path)


# ---------------------------------------------------------------------- SSE


class SSEStream:
    """Read ``GET .../events`` incrementally.

    ``TestClient`` buffers a whole response, which never ends for SSE, so this
    calls the ASGI app directly on the client's own event loop and hands frames
    to the test thread through a queue.
    """

    def __init__(self, client: TestClient, path: str):
        self.client = client
        self.queue: asyncio.Queue | None = None
        self.task = None
        self.status, self.headers = client.portal.call(self._start, path)

    async def _start(self, path):
        self.queue = asyncio.Queue()
        self._disconnect = asyncio.Event()
        started: asyncio.Future = asyncio.get_running_loop().create_future()
        scope = {
            "type": "http", "asgi": {"version": "3.0"}, "http_version": "1.1", "method": "GET",
            "path": path, "raw_path": path.encode(), "query_string": b"", "root_path": "",
            "scheme": "http", "headers": [(b"host", b"testserver")],
            "client": ("testclient", 50000), "server": ("testserver", 80),
        }
        sent_request = False

        async def receive():
            nonlocal sent_request
            if not sent_request:
                sent_request = True
                return {"type": "http.request", "body": b"", "more_body": False}
            await self._disconnect.wait()
            return {"type": "http.disconnect"}

        async def send(message):
            if message["type"] == "http.response.start":
                headers = {k.decode().lower(): v.decode() for k, v in message["headers"]}
                started.set_result((message["status"], headers))
            elif message["type"] == "http.response.body":
                await self.queue.put(message)

        self.task = asyncio.ensure_future(self.client.app(scope, receive, send))
        self.task.add_done_callback(lambda t: started.done() or started.set_exception(
            t.exception() or RuntimeError("app finished without a response")))
        return await started

    async def _next_frame(self, timeout):
        buf = ""
        while True:
            message = await asyncio.wait_for(self.queue.get(), timeout)
            buf += message.get("body", b"").decode()
            while "\n\n" in buf:
                frame, buf = buf.split("\n\n", 1)
                if frame.startswith(":"):  # keepalive comment
                    continue
                fields = dict(line.split(": ", 1) for line in frame.splitlines())
                return fields["event"], json.loads(fields["data"])
            if not message.get("more_body", False):
                raise EOFError("stream ended")

    def next(self, timeout=WAIT):
        """The next ``(event, data)`` frame."""
        return self.client.portal.call(self._next_frame, timeout)

    def events(self, count: int):
        return [self.next() for _ in range(count)]

    async def _close(self):
        self._disconnect.set()
        await asyncio.wait_for(self.task, WAIT)

    def close(self):
        self.client.portal.call(self._close)

    def ended(self, timeout=WAIT) -> bool:
        async def wait():
            await asyncio.wait_for(asyncio.shield(self.task), timeout)
        try:
            self.client.portal.call(wait)
        except (TimeoutError, asyncio.TimeoutError):
            return False
        return True


@pytest.fixture
def sse():
    streams = []

    def open_stream(client, track_id):
        s = SSEStream(client, f"/api/tracks/{track_id}/events")
        streams.append(s)
        return s

    yield open_stream
    for s in streams:
        if not s.task.done():
            s.close()


# ------------------------------------------------------------------- upload


def test_upload_returns_track_info(gated_client, gate, audio):
    res = upload(gated_client, audio, "My Song.wav")
    assert res.status_code == 200
    info = res.json()
    assert set(info) == TRACK_INFO_KEYS
    assert info["id"] == hashlib.sha256(audio).hexdigest()[:16] + "-gated"
    assert info["title"] == "My Song"
    assert info["model"] == "gated"
    assert info["sources"] == SOURCES
    assert (info["samplerate"], info["channels"]) == (44100, 2)
    assert info["num_samples"] == SAMPLES
    assert info["duration"] == pytest.approx(SAMPLES / 44100)
    assert (info["chunk_samples"], info["num_chunks"]) == (CHUNK, NUM_CHUNKS)
    assert info["chunks_ready"] == [False] * NUM_CHUNKS  # the gate is closed
    assert info["complete"] is False
    assert gated_client.get(f"/api/tracks/{info['id']}").json() == info


def test_upload_filename_cannot_escape_the_title(free_client, audio):
    info = upload(free_client, audio, "../../etc/evil name.wav").json()
    assert info["title"] == "evil name"


def test_upload_title_comes_from_tags_when_present(free_client, tmp_path):
    import shutil
    import subprocess

    if shutil.which("ffmpeg") is None:
        pytest.skip("ffmpeg is not installed")
    src = tmp_path / "plain.wav"
    src.write_bytes(wav_bytes(tmp_path, name="plain.wav"))
    tagged = tmp_path / "tagged.flac"
    subprocess.run(
        ["ffmpeg", "-nostdin", "-v", "error", "-y", "-i", str(src),
         "-metadata", "title=Real Title", "-metadata", "artist=Real Band", str(tagged)],
        check=True,
    )
    res = upload(free_client, tagged.read_bytes(), "ignored-filename.flac")
    assert res.status_code == 200
    assert res.json()["title"] == "Real Band - Real Title"


def test_same_bytes_again_is_a_cache_hit_with_no_recompute(free_client, audio):
    first = upload(free_client, audio).json()
    wait_complete(free_client, first["id"])
    calls = list(free_client.sep.calls)
    prepares = free_client.sep.prepare_calls
    assert len(calls) == NUM_CHUNKS

    again = upload(free_client, audio, "renamed.wav")
    assert again.status_code == 200
    second = again.json()
    assert second["id"] == first["id"]
    assert second["complete"] is True
    assert second["title"] == first["title"]  # the cached track keeps its title
    assert free_client.sep.calls == calls
    assert free_client.sep.prepare_calls == prepares
    assert len(free_client.get("/api/tracks").json()) == 1


def test_same_bytes_while_in_flight_adds_no_second_job(gated_client, gate, audio):
    first = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    second = upload(gated_client, audio).json()
    assert second["id"] == first["id"]
    gate.open()
    wait_complete(gated_client, first["id"])
    assert sorted(gate.calls) == list(range(NUM_CHUNKS))  # every chunk computed once
    assert gate.prepare_calls == 1


def test_different_bytes_are_different_tracks(free_client, tmp_path):
    a = upload(free_client, wav_bytes(tmp_path, 440.0)).json()["id"]
    b = upload(free_client, wav_bytes(tmp_path, 660.0)).json()["id"]
    assert a != b


def test_non_audio_upload_is_422_with_message(free_client):
    res = upload(free_client, b"definitely not audio", "notes.txt")
    assert res.status_code == 422
    detail = res.json()["detail"]
    assert "notes.txt" in detail and "not a readable audio file" in detail
    assert free_client.get("/api/tracks").json() == []


def test_failed_upload_leaves_no_temp_file(free_client, tmp_path):
    upload(free_client, b"definitely not audio", "notes.txt")
    leftovers = list((tmp_path / "cache" / ".uploads").glob("*"))
    assert leftovers == []


def test_upload_over_limit_is_413_while_streaming(tmp_path):
    with make_client(tmp_path, FakeSeparator(), max_upload_bytes=1024) as c:
        res = upload(c, b"x" * 5000, "big.wav")  # over the limit, under the header slack
        assert res.status_code == 413
        assert "larger than" in res.json()["detail"]
        assert c.get("/api/tracks").json() == []
        assert list((tmp_path / "cache" / ".uploads").glob("*")) == []


def test_upload_far_over_limit_is_413_from_content_length(tmp_path):
    with make_client(tmp_path, FakeSeparator(), max_upload_bytes=1024) as c:
        res = upload(c, b"x" * 200_000, "huge.wav")
        assert res.status_code == 413
        assert c.get("/api/tracks").json() == []


def test_upload_at_the_limit_is_accepted(tmp_path, audio):
    with make_client(tmp_path, FakeSeparator(), max_upload_bytes=len(audio)) as c:
        assert upload(c, audio).status_code == 200


def test_upload_without_file_field_is_422(free_client):
    res = free_client.post("/api/tracks", files={"other": ("a.wav", b"data", "audio/wav")})
    assert res.status_code == 422
    assert "file" in res.json()["detail"]


def test_upload_with_plain_form_field_named_file_is_422(free_client):
    """A ``file`` field with no filename is a form value, not an upload."""
    res = free_client.post("/api/tracks", data={"file": "just text"}, files={"x": ("x.bin", b"1")})
    assert res.status_code == 422


def test_upload_that_is_not_multipart_is_422(free_client):
    assert free_client.post("/api/tracks", content=b"RIFF....").status_code == 422
    assert free_client.post("/api/tracks", json={"file": "x"}).status_code == 422


def test_empty_upload_is_422(free_client):
    res = upload(free_client, b"", "empty.wav")
    assert res.status_code == 422
    assert "empty" in res.json()["detail"]
    assert free_client.get("/api/tracks").json() == []


def test_first_file_part_wins(free_client, audio):
    res = free_client.post(
        "/api/tracks",
        files=[("file", ("a.wav", audio, "audio/wav")), ("file", ("b.wav", b"junk", "audio/wav"))],
    )
    assert res.status_code == 200
    assert res.json()["title"] == "a"


# ------------------------------------------------------------------- chunks


def test_chunk_payload_is_planar_float32_and_exact(free_client, audio):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    for index in range(NUM_CHUNKS - 1):
        res = free_client.get(f"/api/tracks/{info['id']}/chunks/{index}")
        assert res.status_code == 200
        n = int(res.headers["x-chunk-samples"])
        assert (n, res.headers["x-stems"], res.headers["x-channels"]) == (CHUNK, "4", "2")
        assert res.headers["content-type"] == "application/octet-stream"
        assert len(res.content) == 4 * 2 * n * 4
        planes = np.frombuffer(res.content, dtype="<f4").reshape(4, 2, n)
        for s in range(4):
            for c in range(2):
                # int16 storage rounds to within 1/32767.
                np.testing.assert_allclose(planes[s, c], stem_value(s, c, index), atol=1e-4)


def test_planar_order_is_stem_major_then_channel(free_client, audio):
    """Read the raw bytes as one flat array: s0.L, s0.R, s1.L, s1.R, ..."""
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    flat = np.frombuffer(free_client.get(f"/api/tracks/{info['id']}/chunks/2").content, dtype="<f4")
    expected = [stem_value(s, c, 2) for s in range(4) for c in range(2)]
    np.testing.assert_allclose(flat[::CHUNK], expected, atol=1e-4)
    np.testing.assert_allclose(flat[CHUNK - 1 :: CHUNK], expected, atol=1e-4)


def test_final_short_chunk(free_client, audio):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    res = free_client.get(f"/api/tracks/{info['id']}/chunks/{NUM_CHUNKS - 1}")
    assert res.status_code == 200
    short = SAMPLES - (NUM_CHUNKS - 1) * CHUNK
    assert short == 500
    assert int(res.headers["x-chunk-samples"]) == short
    assert len(res.content) == 4 * 2 * short * 4
    planes = np.frombuffer(res.content, dtype="<f4").reshape(4, 2, short)
    np.testing.assert_allclose(planes[3, 1], stem_value(3, 1, NUM_CHUNKS - 1), atol=1e-4)


def test_chunk_not_ready_is_409_then_200_once_released(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    url = f"/api/tracks/{info['id']}/chunks"
    gate.wait_for_calls(1)  # chunk 0 is in flight, nothing is committed
    for index in (0, 1, NUM_CHUNKS - 1):
        res = gated_client.get(f"{url}/{index}")
        assert res.status_code == 409, index
        assert "not separated" in res.json()["detail"]

    gate.release()  # chunk 0 only
    gate.wait_for_calls(2)  # the worker moved on, so chunk 0 is committed
    assert gated_client.get(f"{url}/0").status_code == 200
    assert gated_client.get(f"{url}/1").status_code == 409


def test_stem_wav_on_incomplete_track_is_409(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    res = gated_client.get(f"/api/tracks/{info['id']}/stems/drums.wav")
    assert res.status_code == 409
    assert "not fully separated" in res.json()["detail"]
    gate.open()
    wait_complete(gated_client, info["id"])
    assert gated_client.get(f"/api/tracks/{info['id']}/stems/drums.wav").status_code == 200


def test_unknown_ids_and_chunks_are_404(free_client, audio):
    missing = "0123456789abcdef-gated"
    for method, path in [
        ("get", f"/api/tracks/{missing}"),
        ("get", f"/api/tracks/{missing}/chunks/0"),
        ("get", f"/api/tracks/{missing}/events"),
        ("get", f"/api/tracks/{missing}/peaks"),
        ("get", f"/api/tracks/{missing}/stems/drums.wav"),
        ("post", f"/api/tracks/{missing}/priority"),
        ("delete", f"/api/tracks/{missing}"),
    ]:
        kwargs = {"json": {"chunk": 0}} if method == "post" else {}
        res = getattr(free_client, method)(path, **kwargs)
        assert res.status_code == 404, (method, path)
        assert missing in res.json()["detail"]

    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    base = f"/api/tracks/{info['id']}"
    assert free_client.get(f"{base}/chunks/{NUM_CHUNKS}").status_code == 404
    assert free_client.get(f"{base}/chunks/999").status_code == 404
    assert free_client.get(f"{base}/chunks/-1").status_code == 404
    assert free_client.get(f"{base}/chunks/abc").status_code == 422
    assert free_client.get(f"{base}/stems/kazoo.wav").status_code == 404


def test_unknown_stem_on_incomplete_track_is_404_not_409(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    assert gated_client.get(f"/api/tracks/{info['id']}/stems/kazoo.wav").status_code == 404


# ---------------------------------------------------------------------- SSE


def test_sse_state_then_chunks_in_order_then_done(gated_client, gate, audio, sse):
    info = upload(gated_client, audio).json()
    stream = sse(gated_client, info["id"])
    assert stream.status == 200
    assert stream.headers["content-type"].startswith("text/event-stream")
    assert stream.headers["cache-control"] == "no-cache"

    event, data = stream.next()
    assert event == "state"
    assert data["state"] == "active"
    assert data["error"] is None
    assert data["track"]["id"] == info["id"]
    assert data["track"]["chunks_ready"] == [False] * NUM_CHUNKS

    for index in range(NUM_CHUNKS):
        gate.release()
        assert stream.next() == ("chunk_ready", {"index": index})
    assert stream.next() == ("done", {})
    stream.close()  # the server never ends the stream by itself after done
    assert gate.calls == list(range(NUM_CHUNKS))


def test_sse_connected_after_done_reports_done(free_client, audio, sse):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    stream = sse(free_client, info["id"])
    event, data = stream.next()
    assert event == "state"
    assert data["state"] == "done"
    assert data["track"]["complete"] is True
    assert data["track"]["chunks_ready"] == [True] * NUM_CHUNKS


def test_sse_state_mid_way_shows_chunks_already_ready(gated_client, gate, audio, sse):
    info = upload(gated_client, audio).json()
    gate.release(2)
    gate.wait_for_calls(3)  # chunks 0 and 1 are committed, 2 is in flight
    stream = sse(gated_client, info["id"])
    _, data = stream.next()
    assert data["state"] == "active"
    assert data["track"]["chunks_ready"][:3] == [True, True, False]
    gate.release()
    assert stream.next() == ("chunk_ready", {"index": 2})


def test_sse_state_is_queued_for_a_paused_track(gated_client, gate, tmp_path, sse):
    first = upload(gated_client, wav_bytes(tmp_path, 300.0)).json()
    second = upload(gated_client, wav_bytes(tmp_path, 500.0)).json()
    assert sse(gated_client, first["id"]).next()[1]["state"] == "queued"
    assert sse(gated_client, second["id"]).next()[1]["state"] == "active"


def test_sse_reports_separation_error(tmp_path, audio, sse):
    sep = GatedSeparator(fail_at=1)
    with make_client(tmp_path, sep) as c:
        try:
            info = upload(c, audio).json()
            stream = sse(c, info["id"])
            assert stream.next()[0] == "state"
            sep.release(2)
            assert stream.next() == ("chunk_ready", {"index": 0})
            assert stream.next() == ("error", {"message": "boom on chunk 1"})
            stream.close()
            late = sse(c, info["id"]).next()
            assert late[0] == "state"
            assert late[1]["state"] == "error" and late[1]["error"] == "boom on chunk 1"
        finally:
            sep.open()


def test_sse_stream_ends_on_server_shutdown(gated_client, gate, audio, sse):
    info = upload(gated_client, audio).json()
    stream = sse(gated_client, info["id"])
    assert stream.next()[0] == "state"
    gate.open()  # let the worker drain so close() cannot block on a held chunk
    gated_client.app.state.player.shutting_down.set()
    # The stream loop notices within about a second; anything past WAIT is a hang.
    deadline = time.monotonic() + WAIT
    while time.monotonic() < deadline:
        try:
            stream.next(timeout=2.0)
        except EOFError:
            break
    else:
        pytest.fail("the SSE stream did not end after shutdown was requested")
    assert stream.ended()


def test_app_shutdown_with_an_open_sse_stream_does_not_hang(tmp_path, audio):
    sep = GatedSeparator()
    client = make_client(tmp_path, sep)
    client.__enter__()
    try:
        info = upload(client, audio).json()
        stream = SSEStream(client, f"/api/tracks/{info['id']}/events")
        assert stream.next()[0] == "state"
        sep.open()
    finally:
        closer = threading.Thread(target=client.__exit__, args=(None, None, None), daemon=True)
        started = time.monotonic()
        closer.start()
        closer.join(WAIT)
    assert not closer.is_alive(), "shutdown hung with an SSE stream open"
    assert time.monotonic() - started < WAIT


# ----------------------------------------------------------------- priority


def test_priority_reorders_later_chunk_ready_events(gated_client, gate, audio, sse):
    info = upload(gated_client, audio).json()
    stream = sse(gated_client, info["id"])
    assert stream.next()[0] == "state"
    gate.wait_for_calls(1)  # chunk 0 is computing; priority applies after it commits

    res = gated_client.post(f"/api/tracks/{info['id']}/priority", json={"chunk": 4})
    assert res.status_code == 200
    assert res.json()["id"] == info["id"] and set(res.json()) == TRACK_INFO_KEYS

    gate.release(NUM_CHUNKS)
    got = [stream.next() for _ in range(NUM_CHUNKS)]
    assert [e for e, _ in got] == ["chunk_ready"] * NUM_CHUNKS
    # 0 was in flight; then 4 and 5 (from the priority onward), then wrap to 1, 2, 3.
    assert [d["index"] for _, d in got] == [0, 4, 5, 1, 2, 3]
    assert stream.next() == ("done", {})
    assert gate.calls == [0, 4, 5, 1, 2, 3]


def test_priority_can_move_back_to_an_earlier_chunk(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    gated_client.post(f"/api/tracks/{info['id']}/priority", json={"chunk": 3})
    gate.release()
    gate.wait_for_calls(2)
    assert gate.calls == [0, 3]
    gated_client.post(f"/api/tracks/{info['id']}/priority", json={"chunk": 1})
    gate.release()
    gate.wait_for_calls(3)
    assert gate.calls == [0, 3, 1]  # jumped back past the chunk it had just done


def test_priority_beyond_the_end_is_clamped(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    assert gated_client.post(f"/api/tracks/{info['id']}/priority", json={"chunk": 99}).status_code == 200
    gate.release()
    gate.wait_for_calls(2)
    assert gate.calls == [0, NUM_CHUNKS - 1]


def test_priority_on_a_complete_track_is_a_no_op(free_client, audio):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    calls = list(free_client.sep.calls)
    res = free_client.post(f"/api/tracks/{info['id']}/priority", json={"chunk": 2})
    assert res.status_code == 200 and res.json()["complete"] is True
    assert free_client.sep.calls == calls


@pytest.mark.parametrize(
    "kwargs",
    [
        {"json": {"chunk": -1}},
        {"json": {"chunk": "two"}},
        {"json": {"chunk": 1.5}},
        {"json": {"chunk": None}},
        {"json": {}},
        {"json": {"index": 1}},
        {"json": [1]},
        {"content": b"not json", "headers": {"content-type": "application/json"}},
        {},
    ],
    ids=["negative", "string", "float", "null", "empty-object", "wrong-key", "list", "bad-json", "no-body"],
)
def test_priority_with_a_bad_body_is_422(gated_client, gate, audio, kwargs):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    res = gated_client.post(f"/api/tracks/{info['id']}/priority", **kwargs)
    assert res.status_code == 422
    gate.release()
    gate.wait_for_calls(2)
    assert gate.calls == [0, 1]  # the bad request changed nothing


# ------------------------------------------------------- library and delete


def test_library_is_most_recently_used_first(free_client, tmp_path):
    ids = []
    for freq in (300.0, 400.0, 500.0):
        info = upload(free_client, wav_bytes(tmp_path, freq)).json()
        wait_complete(free_client, info["id"])
        ids.append(info["id"])
    listing = free_client.get("/api/tracks").json()
    assert [t["id"] for t in listing] == ids[::-1]
    assert all(set(t) == TRACK_INFO_KEYS for t in listing)

    free_client.get(f"/api/tracks/{ids[0]}/chunks/0")  # playing a track refreshes it
    assert [t["id"] for t in free_client.get("/api/tracks").json()] == [ids[0], ids[2], ids[1]]

    upload(free_client, wav_bytes(tmp_path, 300.0))  # re-uploading does too
    assert free_client.get("/api/tracks").json()[0]["id"] == ids[0]


def test_empty_library_is_an_empty_list(free_client):
    res = free_client.get("/api/tracks")
    assert res.status_code == 200 and res.json() == []


def test_delete_removes_the_track_and_its_files(free_client, audio, tmp_path):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    folder = tmp_path / "cache" / info["id"]
    assert (folder / "stems.i16").exists() and (folder / "meta.json").exists()

    res = free_client.delete(f"/api/tracks/{info['id']}")
    assert res.status_code == 204 and res.content == b""
    assert not folder.exists()
    assert free_client.get("/api/tracks").json() == []
    assert free_client.get(f"/api/tracks/{info['id']}").status_code == 404
    assert free_client.get(f"/api/tracks/{info['id']}/chunks/0").status_code == 404
    assert free_client.delete(f"/api/tracks/{info['id']}").status_code == 404

    again = upload(free_client, audio)  # the same bytes can be added again
    assert again.status_code == 200 and again.json()["id"] == info["id"]
    assert wait_complete(free_client, info["id"])["complete"]


def test_delete_while_separating_stops_the_job_cleanly(gated_client, gate, audio, tmp_path):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    assert gated_client.delete(f"/api/tracks/{info['id']}").status_code == 204
    gate.open()
    assert gated_client.app.state.player.jobs.wait_idle(WAIT)
    assert not (tmp_path / "cache" / info["id"]).exists()  # the in-flight chunk did not resurrect it
    assert gated_client.get("/api/tracks").json() == []
    assert gate.calls == [0]  # no further chunks were computed


# ------------------------------------------------------ peaks and stem WAVs


def test_peaks_are_well_formed(free_client, audio):
    info = upload(free_client, audio).json()
    res = free_client.get(f"/api/tracks/{info['id']}/peaks")
    assert res.status_code == 200
    peaks = res.json()
    assert peaks["buckets"] == 2000
    assert len(peaks["min"]) == len(peaks["max"]) == peaks["buckets"]
    assert all(-1.0 <= lo <= hi <= 1.0 for lo, hi in zip(peaks["min"], peaks["max"]))
    assert max(peaks["max"]) > 0.3 and min(peaks["min"]) < -0.3  # the 0.5 / 0.4 sines


def test_peaks_are_available_before_separation_finishes(gated_client, gate, audio):
    info = upload(gated_client, audio).json()
    gate.wait_for_calls(1)
    assert gated_client.get(f"/api/tracks/{info['id']}/peaks").json()["buckets"] > 0


def test_stem_wav_is_a_valid_16_bit_stereo_wav_with_the_right_samples(free_client, audio):
    info = upload(free_client, audio, "Café – Song.wav").json()
    wait_complete(free_client, info["id"])
    res = free_client.get(f"/api/tracks/{info['id']}/stems/other.wav")
    assert res.status_code == 200
    assert res.headers["content-type"] == "audio/wav"
    assert len(res.content) == int(res.headers["content-length"]) == 44 + SAMPLES * 2 * 2
    disposition = res.headers["content-disposition"]
    assert disposition.startswith("attachment;")
    assert 'filename="Caf_' in disposition and "-other.wav" in disposition
    assert "filename*=UTF-8''Caf%C3%A9%20%E2%80%93%20Song-other.wav" in disposition

    rate, data = wavfile.read(io.BytesIO(res.content))
    assert rate == 44100 and data.dtype == np.int16 and data.shape == (SAMPLES, 2)
    for chunk in range(NUM_CHUNKS):
        lo, hi = chunk * CHUNK, min((chunk + 1) * CHUNK, SAMPLES)
        for c in range(2):
            expected = round(stem_value(2, c, chunk) * 32767)  # stem 2 is "other"
            assert np.all(data[lo:hi, c] == expected), (chunk, c)


def test_each_stem_wav_has_its_own_audio(free_client, audio):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    firsts = []
    for name in SOURCES:
        _, data = wavfile.read(io.BytesIO(free_client.get(f"/api/tracks/{info['id']}/stems/{name}.wav").content))
        firsts.append(int(data[0, 0]))
    assert len(set(firsts)) == 4


def test_stem_wav_ends_with_the_final_short_chunk(free_client, audio):
    info = upload(free_client, audio).json()
    wait_complete(free_client, info["id"])
    res = free_client.get(f"/api/tracks/{info['id']}/stems/vocals.wav")
    _, data = wavfile.read(io.BytesIO(res.content))
    assert data[-1, 0] == round(stem_value(3, 0, NUM_CHUNKS - 1) * 32767)
