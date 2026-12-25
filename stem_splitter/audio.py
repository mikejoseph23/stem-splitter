"""Audio I/O through ffmpeg.

Everything inside the engine is float32, planar ``[channels, samples]`` at
44.1 kHz. ``decode`` turns any ffmpeg-readable file into that shape;
``encode_wav`` and ``encode_mp3`` write it back out.

This module only needs numpy (and scipy for WAV), never torch, so the fast
test lane and the fake separator path stay light.
"""

from __future__ import annotations

import json
import shutil
import subprocess
from pathlib import Path

import numpy as np

SAMPLERATE = 44100
CHANNELS = 2


class AudioError(Exception):
    """Base class for decode and encode failures."""


class FFmpegNotFoundError(AudioError):
    """The ffmpeg binary is not installed or not on PATH."""


class AudioDecodeError(AudioError):
    """The file exists but ffmpeg could not read audio from it."""


def find_ffmpeg(ffmpeg: str = "ffmpeg") -> str:
    """Return the full path of the ffmpeg binary, or raise ``FFmpegNotFoundError``."""
    found = shutil.which(ffmpeg)
    if found is None:
        raise FFmpegNotFoundError(
            f"ffmpeg not found (looked for {ffmpeg!r} on PATH). "
            "Install it with `brew install ffmpeg`."
        )
    return found


def _ffmpeg_message(stderr: bytes) -> str:
    text = stderr.decode(errors="replace").strip()
    lines = [ln for ln in text.splitlines() if ln.strip()]
    return lines[-1] if lines else "no error output"


def _probe_channels(ffmpeg_exe: str, path: Path) -> int:
    """Channel count of the first audio stream, via ffprobe next to ffmpeg."""
    sibling = Path(ffmpeg_exe).with_name("ffprobe")
    probe = str(sibling) if sibling.is_file() else shutil.which("ffprobe")
    if probe is None:
        raise FFmpegNotFoundError(
            "ffprobe not found (it ships with ffmpeg). Install it with `brew install ffmpeg`."
        )
    proc = subprocess.run(
        [probe, "-v", "error", "-select_streams", "a:0",
         "-show_entries", "stream=channels", "-of", "csv=p=0", str(path)],
        capture_output=True, text=True,
    )
    if proc.returncode != 0:
        raise AudioDecodeError(
            f"could not decode {path.name}: {_ffmpeg_message(proc.stderr.encode())}"
        )
    text = proc.stdout.strip().split(",")[0]
    if not text:
        raise AudioDecodeError(f"could not decode {path.name}: no audio stream in file")
    try:
        return int(text)
    except ValueError:
        raise AudioDecodeError(f"could not decode {path.name}: unexpected ffprobe output {text!r}")


def _find_ffprobe(ffmpeg: str = "ffmpeg") -> str | None:
    exe = shutil.which(ffmpeg)
    if exe is not None:
        sibling = Path(exe).with_name("ffprobe")
        if sibling.is_file():
            return str(sibling)
    return shutil.which("ffprobe")


def probe_tags(path: str | Path, *, ffmpeg: str = "ffmpeg") -> dict[str, str]:
    """Return the ``title`` and ``artist`` tags of a media file, where present.

    Reads format-level and stream-level tags (case-insensitive keys, format
    level wins), falls back to ``album_artist`` for the artist, trims
    whitespace and drops empty values. Never raises: any ffprobe failure
    yields an empty dict so a bad tag read can't fail an upload.
    """
    try:
        probe = _find_ffprobe(ffmpeg)
        if probe is None:
            return {}
        proc = subprocess.run(
            [probe, "-v", "error", "-show_entries", "format_tags:stream_tags",
             "-of", "json", str(path)],
            capture_output=True, text=True, timeout=30,
        )
        if proc.returncode != 0:
            return {}
        data = json.loads(proc.stdout or "{}")
        sources = [data.get("format", {}).get("tags")]
        sources += [s.get("tags") for s in data.get("streams", [])]
        merged: dict[str, str] = {}
        for tags in sources:
            if not isinstance(tags, dict):
                continue
            for key, value in tags.items():
                if not isinstance(value, str):
                    continue
                value = value.strip()
                k = str(key).lower()
                if value and k not in merged:
                    merged[k] = value
        out: dict[str, str] = {}
        if "title" in merged:
            out["title"] = merged["title"]
        artist = merged.get("artist") or merged.get("album_artist")
        if artist:
            out["artist"] = artist
        return out
    except Exception:
        return {}


def song_names(path: str | Path, filename: str, *, ffmpeg: str = "ffmpeg") -> dict:
    """``title`` (the tag, else the filename stem), ``source_name``, and ``artist`` when both are tagged."""
    tags = probe_tags(path, ffmpeg=ffmpeg)
    names = {"title": tags.get("title") or Path(filename).stem or "untitled", "source_name": filename}
    if tags.get("title") and tags.get("artist"):
        names["artist"] = tags["artist"]
    return names


def track_label(path: str | Path, filename: str, *, ffmpeg: str = "ffmpeg") -> str:
    """Display title: ``Artist - Title``, the tag title alone, or the filename stem."""
    names = song_names(path, filename, ffmpeg=ffmpeg)
    return f"{names['artist']} - {names['title']}" if "artist" in names else names["title"]


def decode(path: str | Path, *, ffmpeg: str = "ffmpeg") -> np.ndarray:
    """Decode any ffmpeg-readable file to float32 ``[2, N]`` at 44.1 kHz.

    Mono input is duplicated to both channels and anything with more than two
    channels is downmixed, both by ffmpeg. Video, subtitle and data streams are
    ignored, so a video file yields its soundtrack.

    Raises ``FileNotFoundError`` for a missing path, ``FFmpegNotFoundError``
    when ffmpeg is not installed and ``AudioDecodeError`` when the file holds
    no readable audio.
    """
    path = Path(path)
    if not path.is_file():
        raise FileNotFoundError(f"file not found: {path}")
    exe = find_ffmpeg(ffmpeg)
    # ffmpeg's own mono-to-stereo upmix lowers the level by 3 dB, so a mono
    # source is copied to both channels with an explicit pan instead.
    if _probe_channels(exe, path) == 1:
        layout = ["-af", "pan=stereo|c0=c0|c1=c0"]
    else:
        layout = ["-ac", str(CHANNELS)]
    cmd = [
        exe, "-nostdin", "-v", "error",
        "-i", str(path),
        "-map", "0:a:0", "-vn", "-sn", "-dn",
        *layout,
        "-f", "f32le", "-acodec", "pcm_f32le", "-ar", str(SAMPLERATE),
        "-",
    ]
    proc = subprocess.run(cmd, capture_output=True)
    if proc.returncode != 0:
        raise AudioDecodeError(
            f"could not decode {path.name}: {_ffmpeg_message(proc.stderr)}"
        )
    frame = 4 * CHANNELS
    usable = len(proc.stdout) - len(proc.stdout) % frame
    if usable == 0:
        raise AudioDecodeError(f"could not decode {path.name}: no audio in file")
    data = np.frombuffer(proc.stdout[:usable], dtype="<f4").reshape(-1, CHANNELS)
    # .T then copy gives a writable, C-contiguous [2, N] array.
    return np.ascontiguousarray(data.T, dtype=np.float32)


def _check_planar(wav: np.ndarray) -> np.ndarray:
    wav = np.asarray(wav)
    if wav.ndim != 2:
        raise ValueError(f"expected [channels, samples], got shape {wav.shape}")
    return wav.astype(np.float32, copy=False)


def encode_wav(path: str | Path, wav: np.ndarray, samplerate: int = SAMPLERATE) -> None:
    """Write float32 ``[C, N]`` as a 32-bit float WAV (same format as the old CLI)."""
    from scipy.io import wavfile

    wav = _check_planar(wav)
    wavfile.write(str(path), samplerate, np.ascontiguousarray(wav.T))


def encode_mp3(
    path: str | Path,
    wav: np.ndarray,
    samplerate: int = SAMPLERATE,
    *,
    bitrate: str = "320k",
    ffmpeg: str = "ffmpeg",
) -> None:
    """Write float32 ``[C, N]`` as MP3 through ffmpeg's libmp3lame encoder."""
    wav = _check_planar(wav)
    exe = find_ffmpeg(ffmpeg)
    pcm = np.ascontiguousarray(np.clip(wav, -1.0, 1.0).T, dtype="<f4")
    cmd = [
        exe, "-nostdin", "-v", "error", "-y",
        "-f", "f32le", "-ar", str(samplerate), "-ac", str(wav.shape[0]),
        "-i", "-",
        "-codec:a", "libmp3lame", "-b:a", bitrate,
        str(path),
    ]
    proc = subprocess.run(cmd, input=pcm.tobytes(), capture_output=True)
    if proc.returncode != 0:
        raise AudioError(f"could not encode {Path(path).name}: {_ffmpeg_message(proc.stderr)}")
