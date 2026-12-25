"""Local HTTP server for the stem player (``stem-player``).

Implements the HTTP API contract from the stem player plan on top of
``StemCache`` and ``JobManager``. The model loads on a background thread so the
server answers at once; uploads that arrive earlier are registered and queued,
and separation begins when the model is ready.

Threading: ``JobManager.submit`` decodes on the calling thread, so async
handlers call it through a threadpool. Job events fire on the worker thread and
are bridged into each SSE connection's ``asyncio.Queue`` with
``loop.call_soon_threadsafe``.

SSE wire format (``GET /api/tracks/{id}/events``), standard ``event:`` and
``data:`` lines with one JSON object per event::

    event: state        data: {"track": TrackInfo, "state": "...", "error": null | "..."}
    event: chunk_ready  data: {"index": 3}
    event: done         data: {}
    event: error        data: {"message": "..."}

``state`` is sent first on every connection. Its ``state`` field is one of
``active``, ``queued``, ``done``, ``error``, ``idle``. Lines starting with
``:`` are keepalive comments. The server never ends the stream on its own
(except at shutdown), so clients should close their ``EventSource`` after
``done`` or ``error`` to avoid automatic reconnects.
"""

from __future__ import annotations

import argparse
import asyncio
import json
import logging
import mimetypes
import re
import shutil
import tempfile
import threading
import uuid
import webbrowser
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Optional
from urllib.parse import quote

import numpy as np
import uvicorn
from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse, Response, StreamingResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field
from python_multipart.multipart import MultipartParser, parse_options_header

from stem_splitter.audio import AudioDecodeError, AudioError, FFmpegNotFoundError, song_names
from stem_splitter.cache import (
    DEFAULT_CHUNK_SAMPLES,
    ChunkNotReady,
    LibraryUnavailable,
    StemCache,
    TrackIncomplete,
    TrackNotFound,
    WriterLockHeld,
    make_track_id,
)
from stem_splitter.engine import DEMUCS_SOURCES, PLAYER_MODEL, FakeSeparator
from stem_splitter.jobs import CHUNK_READY, DONE, ERROR, JobEvent, JobManager
from stem_splitter.library import source_name_for

log = logging.getLogger("stem_splitter.server")

DEFAULT_PORT = 8377
DEFAULT_HOST = "127.0.0.1"
MAX_UPLOAD_BYTES = 500 * 1024 * 1024
WEB_DIR = Path(__file__).parent / "web"
SSE_KEEPALIVE_SECONDS = 15

# Some systems map .js to odd types; ES modules need a JavaScript MIME type.
mimetypes.add_type("text/javascript", ".js")
mimetypes.add_type("text/javascript", ".mjs")

_KNOWN_SOURCES = {"htdemucs_6s": ["drums", "bass", "other", "vocals", "guitar", "piano"]}

_PLACEHOLDER_HTML = """<!doctype html>
<meta charset="utf-8"><title>Stem Player</title>
<body style="font-family: system-ui; margin: 3rem">
<h1>Stem Player</h1>
<p>The UI is not built yet. The API is running: <a href="/api/health">/api/health</a>.</p>
"""


class _PendingSeparator:
    """Stands in for the real separator until the model has loaded.

    ``JobManager.submit`` only needs the name and source list to register a
    track; the worker thread does not start until the real separator replaces
    this object, so ``prepare`` and ``separate_chunk`` are never reached.
    """

    def __init__(self, name: str):
        self.name = name
        self.sources = list(_KNOWN_SOURCES.get(name, DEMUCS_SOURCES))

    def prepare(self, wav):  # pragma: no cover - guarded by JobManager.start()
        raise RuntimeError("model is not loaded yet")

    separate_chunk = prepare


class PlayerState:
    """Everything the endpoints share: cache, job manager and model status."""

    def __init__(
        self,
        *,
        cache: StemCache,
        model: str = PLAYER_MODEL,
        separator=None,
        fake_delay: float = 0.0,
        chunk_samples: int = DEFAULT_CHUNK_SAMPLES,
    ):
        self.cache = cache
        self.model = separator.name if separator is not None else model
        self.model_ready = threading.Event()
        self.model_error: Optional[str] = None
        self.device: Optional[str] = "fake" if isinstance(separator, FakeSeparator) else None
        self.shutting_down = threading.Event()
        self._lock = threading.Lock()
        self._closed = False
        self._loader: Optional[threading.Thread] = None
        self._real_separator = separator
        initial = separator if separator is not None else _PendingSeparator(self.model)
        self.jobs = JobManager(cache, initial, chunk_samples=chunk_samples)

    # -- model lifecycle

    def start(self) -> None:
        if self._real_separator is not None:
            self._mark_ready(self._real_separator)
        elif self._loader is None:
            self._loader = threading.Thread(target=self._load_model, name="stem-model-loader", daemon=True)
            self._loader.start()

    def _load_model(self) -> None:
        try:
            from stem_splitter.engine import DemucsSeparator, get_device

            self.device = get_device()
            separator = DemucsSeparator(name=self.model, device=self.device)  # built exactly once
            if list(separator.sources) != list(self.jobs.separator.sources):
                raise RuntimeError(
                    f"{self.model} has sources {separator.sources}, expected {self.jobs.separator.sources}"
                )
        except Exception as exc:
            log.exception("model load failed")
            self.model_error = str(exc) or exc.__class__.__name__
            return
        self._mark_ready(separator)

    def _mark_ready(self, separator) -> None:
        with self._lock:
            if self._closed:
                return
            self.jobs.separator = separator
            self.model_ready.set()
            self.jobs.start()
        log.info("model %s ready on %s", self.model, self.device)

    def close(self) -> None:
        """Begin shutdown: end SSE streams, then let the chunk in flight finish."""
        self.shutting_down.set()
        with self._lock:
            self._closed = True
        self.jobs.stop()


# ---------------------------------------------------------------- upload parsing


class _TooLarge(Exception):
    pass


class _UploadParser:
    """Streaming multipart reader: writes the ``file`` part to disk while hashing it."""

    def __init__(self, request: Request, dest_dir: Path, limit: int):
        import hashlib

        self.request = request
        self.dest_dir = dest_dir
        self.limit = limit
        self.sha = hashlib.sha256()
        self.size = 0
        self.filename: Optional[str] = None
        self.path: Optional[Path] = None
        self._out = None
        self._done = False  # the file part has been fully read
        self._field = b""
        self._value = b""
        self._headers: dict[bytes, bytes] = {}
        self._writing = False

    def _on_header_field(self, data, start, end):
        self._field += data[start:end]

    def _on_header_value(self, data, start, end):
        self._value += data[start:end]

    def _on_header_end(self):
        self._headers[self._field.lower()] = self._value
        self._field = b""
        self._value = b""

    def _on_headers_finished(self):
        disposition = self._headers.get(b"content-disposition", b"")
        _, params = parse_options_header(disposition)
        self._headers = {}
        if self._done or params.get(b"name") != b"file" or b"filename" not in params:
            return
        self.filename = params[b"filename"].decode("utf-8", "replace")
        suffix = Path(source_name_for(Path(self.filename).name)).suffix
        self.dest_dir.mkdir(parents=True, exist_ok=True)
        self.path = self.dest_dir / f"{uuid.uuid4().hex}{suffix}"
        self._out = open(self.path, "wb")
        self._writing = True

    def _on_part_data(self, data, start, end):
        if not self._writing:
            return
        block = data[start:end]
        self.size += len(block)
        if self.size > self.limit:
            raise _TooLarge()
        self.sha.update(block)
        self._out.write(block)

    def _on_part_end(self):
        if self._writing:
            self._out.close()
            self._out = None
            self._writing = False
            self._done = True

    async def run(self) -> None:
        _, ctype = parse_options_header(self.request.headers.get("content-type", ""))
        boundary = ctype.get(b"boundary")
        if not boundary:
            raise HTTPException(422, "expected a multipart/form-data upload with a 'file' field")
        parser = MultipartParser(
            boundary,
            {
                "on_header_field": self._on_header_field,
                "on_header_value": self._on_header_value,
                "on_header_end": self._on_header_end,
                "on_headers_finished": self._on_headers_finished,
                "on_part_data": self._on_part_data,
                "on_part_end": self._on_part_end,
            },
        )
        try:
            async for block in self.request.stream():
                parser.write(block)
            parser.finalize()
        finally:
            if self._out is not None:
                self._out.close()

    def discard(self) -> None:
        if self.path is not None:
            self.path.unlink(missing_ok=True)


# ------------------------------------------------------------------------ app


class PriorityBody(BaseModel):
    chunk: int = Field(ge=0)


def _sse(event: str, data: dict) -> str:
    return f"event: {event}\ndata: {json.dumps(data)}\n\n"


def _event_frame(ev: JobEvent) -> str:
    if ev.type == CHUNK_READY:
        return _sse("chunk_ready", {"index": ev.index})
    if ev.type == DONE:
        return _sse("done", {})
    return _sse("error", {"message": ev.message or "separation failed"})


def create_app(
    *,
    cache: Optional[StemCache] = None,
    cache_dir: Optional[str | Path] = None,
    model: str = PLAYER_MODEL,
    separator=None,
    fake: bool = False,
    fake_delay: float = 0.0,
    chunk_samples: int = DEFAULT_CHUNK_SAMPLES,
    max_upload_bytes: int = MAX_UPLOAD_BYTES,
) -> FastAPI:
    """Build the app. Pass ``separator`` (or ``fake=True``) to skip loading Demucs."""
    if cache is None:
        cache = StemCache(cache_dir)
    if fake and separator is None:
        separator = FakeSeparator(delay=fake_delay)
    state = PlayerState(
        cache=cache, model=model, separator=separator, chunk_samples=chunk_samples
    )
    if not cache.can_write():
        log.warning("%s is open for reading at most: library.json asks for a newer version or is damaged", cache.root)
    # A format 3 library belongs to several apps, so uploads wait outside it.
    uploads_dir = Path(tempfile.gettempdir()) / f"stem-player-{uuid.uuid4().hex}" if cache.shared else cache.root / ".uploads"

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        shutil.rmtree(uploads_dir, ignore_errors=True)  # leftovers from a crash
        state.start()
        yield
        await run_in_threadpool(state.close)
        shutil.rmtree(uploads_dir, ignore_errors=True)

    app = FastAPI(title="Stem Player", lifespan=lifespan)
    app.state.player = state

    # -- error mapping

    @app.exception_handler(TrackNotFound)
    async def _not_found(request: Request, exc: TrackNotFound):
        return JSONResponse({"detail": f"track not found: {exc.args[0]}"}, status_code=404)

    @app.exception_handler(ChunkNotReady)
    async def _not_ready(request: Request, exc: ChunkNotReady):
        return JSONResponse({"detail": "chunk is not separated yet"}, status_code=409)

    @app.exception_handler(TrackIncomplete)
    async def _incomplete(request: Request, exc: TrackIncomplete):
        return JSONResponse({"detail": "track is not fully separated yet"}, status_code=409)

    @app.exception_handler(LibraryUnavailable)
    async def _library_unavailable(request: Request, exc: LibraryUnavailable):
        return JSONResponse({"detail": str(exc)}, status_code=409)

    @app.exception_handler(WriterLockHeld)
    async def _in_use(request: Request, exc: WriterLockHeld):
        return JSONResponse({"detail": "another program is working on this track"}, status_code=409)

    # -- health and library

    @app.get("/api/health")
    async def health():
        body = {"model": state.model, "model_ready": state.model_ready.is_set(), "device": state.device}
        if state.model_error:
            body["model_error"] = state.model_error
        return body

    @app.get("/api/tracks")
    async def list_tracks():
        return await run_in_threadpool(cache.list_tracks)

    @app.get("/api/tracks/{track_id}")
    async def get_track(track_id: str):
        return cache.info(track_id)

    @app.delete("/api/tracks/{track_id}", status_code=204)
    async def delete_track(track_id: str):
        await run_in_threadpool(state.jobs.delete_track, track_id)
        return Response(status_code=204)

    # -- upload

    @app.post("/api/tracks")
    async def upload(request: Request):
        declared = request.headers.get("content-length")
        if declared and declared.isdigit() and int(declared) > max_upload_bytes + 64 * 1024:
            raise HTTPException(413, f"file is larger than {max_upload_bytes // (1024 * 1024)} MB")
        upload = _UploadParser(request, uploads_dir, max_upload_bytes)
        try:
            try:
                await upload.run()
            except _TooLarge:
                raise HTTPException(413, f"file is larger than {max_upload_bytes // (1024 * 1024)} MB")
            if upload.path is None:
                raise HTTPException(422, "no file in the upload (expected a multipart field named 'file')")
            if upload.size == 0:
                raise HTTPException(422, "the uploaded file is empty")
            filename = Path(upload.filename or "").name or "untitled"
            names = await run_in_threadpool(song_names, upload.path, filename)
            title = f"{names['artist']} - {names['title']}" if "artist" in names else names["title"]
            track_id = make_track_id(upload.sha.hexdigest(), state.jobs.separator.name)
            try:
                return await run_in_threadpool(state.jobs.submit, upload.path, title, track_id, names)
            except FFmpegNotFoundError as exc:
                raise HTTPException(503, str(exc))
            except AudioError as exc:
                detail = str(exc).replace(str(upload.path), filename).replace(upload.path.name, filename)
                if isinstance(exc, AudioDecodeError):
                    reason = detail.removeprefix(f"could not decode {filename}: ").removeprefix(f"{filename}: ")
                    detail = f"The file {filename} is not a readable audio file ({reason})"
                raise HTTPException(422, detail)
        finally:
            upload.discard()

    # -- events

    @app.get("/api/tracks/{track_id}/events")
    async def events(track_id: str, request: Request):
        if not cache.has(track_id):
            raise TrackNotFound(track_id)
        loop = asyncio.get_running_loop()

        async def stream():
            queue: asyncio.Queue = asyncio.Queue()

            def on_event(ev: JobEvent) -> None:
                try:
                    loop.call_soon_threadsafe(queue.put_nowait, ev)
                except RuntimeError:  # loop already closed during shutdown
                    pass

            # Subscribe before reading state so no event falls in the gap.
            unsubscribe = state.jobs.subscribe(track_id, on_event)
            try:
                try:
                    info = cache.info(track_id)
                except TrackNotFound:
                    return
                status = state.jobs.status(track_id)
                yield _sse("state", {"track": info, "state": status["state"], "error": status["error"]})
                idle = 0
                while not state.shutting_down.is_set():
                    try:
                        ev = await asyncio.wait_for(queue.get(), timeout=1.0)
                    except asyncio.TimeoutError:
                        idle += 1
                        if await request.is_disconnected():
                            return
                        if idle >= SSE_KEEPALIVE_SECONDS:
                            idle = 0
                            yield ": keepalive\n\n"
                        continue
                    idle = 0
                    yield _event_frame(ev)
            finally:
                unsubscribe()

        return StreamingResponse(
            stream(),
            media_type="text/event-stream",
            headers={"Cache-Control": "no-cache", "X-Accel-Buffering": "no"},
        )

    # -- audio data

    @app.get("/api/tracks/{track_id}/chunks/{n}")
    async def get_chunk(track_id: str, n: int):
        try:
            stems = await run_in_threadpool(cache.read_chunk, track_id, n)
        except IndexError:
            raise HTTPException(404, f"chunk {n} does not exist")
        # [S, 2, n] C-order is already stem0.L, stem0.R, stem1.L, ... planar.
        payload = np.ascontiguousarray(stems, dtype="<f4").tobytes()
        return Response(
            payload,
            media_type="application/octet-stream",
            headers={
                "X-Chunk-Samples": str(stems.shape[2]),
                "X-Stems": str(stems.shape[0]),
                "X-Channels": str(stems.shape[1]),
            },
        )

    @app.post("/api/tracks/{track_id}/priority")
    async def set_priority(track_id: str, body: PriorityBody):
        await run_in_threadpool(state.jobs.set_priority, track_id, body.chunk)
        return cache.info(track_id)

    @app.get("/api/tracks/{track_id}/peaks")
    async def get_peaks(track_id: str):
        try:
            return await run_in_threadpool(cache.read_peaks, track_id)
        except FileNotFoundError:
            raise HTTPException(404, "no waveform peaks for this track")

    @app.get("/api/tracks/{track_id}/stems/{name}.wav")
    async def get_stem_wav(track_id: str, name: str):
        try:
            size = cache.stem_wav_size(track_id, name)
        except KeyError as exc:
            if isinstance(exc, TrackNotFound):
                raise
            raise HTTPException(404, f"no stem named {name!r}")
        if not cache.is_complete(track_id):  # check first: headers go out before the generator runs
            raise TrackIncomplete(track_id)
        title = cache.info(track_id)["title"]
        download = f"{title}-{name}.wav"
        ascii_name = re.sub(r"[^A-Za-z0-9._-]+", "_", download)
        return StreamingResponse(
            cache.iter_stem_wav(track_id, name),
            media_type="audio/wav",
            headers={
                "Content-Length": str(size),
                "Content-Disposition": f"attachment; filename=\"{ascii_name}\"; filename*=UTF-8''{quote(download)}",
            },
        )

    # -- static UI

    @app.get("/", include_in_schema=False)
    async def index():
        index_file = WEB_DIR / "index.html"
        if index_file.is_file():
            return FileResponse(index_file, media_type="text/html")
        return HTMLResponse(_PLACEHOLDER_HTML)

    app.mount("/", StaticFiles(directory=WEB_DIR, check_dir=False), name="web")
    return app


# ------------------------------------------------------------------------ CLI


class _Server(uvicorn.Server):
    """uvicorn server that ends SSE streams on Ctrl+C and opens the browser."""

    def __init__(self, config: uvicorn.Config, state: PlayerState, url: Optional[str]):
        super().__init__(config)
        self._state = state
        self._url = url

    def handle_exit(self, sig, frame) -> None:
        # Open SSE connections would otherwise keep graceful shutdown waiting.
        self._state.shutting_down.set()
        super().handle_exit(sig, frame)

    async def startup(self, sockets=None) -> None:
        await super().startup(sockets=sockets)
        if self._url and self.started and not self.should_exit:
            try:
                webbrowser.open(self._url)
            except Exception:
                log.warning("could not open a browser; visit %s", self._url)


def build_parser() -> argparse.ArgumentParser:
    from stem_splitter.cli import MODELS

    parser = argparse.ArgumentParser(description="Local stem player server")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT, help=f"port (default {DEFAULT_PORT})")
    parser.add_argument("--host", default=DEFAULT_HOST, help=f"bind address (default {DEFAULT_HOST})")
    parser.add_argument("--model", default=PLAYER_MODEL, choices=list(MODELS), help=f"model (default {PLAYER_MODEL})")
    parser.add_argument("--cache-dir", type=Path, default=None, help="stem cache folder")
    parser.add_argument("--fake", action="store_true", help="use the instant fake separator (UI work)")
    parser.add_argument("--fake-delay", type=float, default=0.0, help="seconds per chunk for --fake")
    parser.add_argument("--no-browser", action="store_true", help="do not open a browser")
    return parser


def main(argv: list[str] | None = None) -> None:
    args = build_parser().parse_args(argv)
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(name)s: %(message)s")
    app = create_app(
        cache_dir=args.cache_dir,
        model=args.model,
        fake=args.fake,
        fake_delay=args.fake_delay,
    )
    host = "127.0.0.1" if args.host in ("0.0.0.0", "::") else args.host
    url = f"http://{host}:{args.port}/"
    config = uvicorn.Config(app, host=args.host, port=args.port, log_level="info")
    server = _Server(config, app.state.player, None if args.no_browser else url)
    print(f"Stem player at {url}")
    server.run()


if __name__ == "__main__":
    main()
