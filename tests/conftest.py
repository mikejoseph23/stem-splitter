import numpy as np
import pytest
from pathlib import Path
from scipy.io import wavfile

# PYTORCH_ENABLE_MPS_FALLBACK is deliberately not set: with torch 2.6.0 Demucs
# runs fully on MPS (docs/benchmark-results.md).


@pytest.fixture(autouse=True)
def never_the_real_library(monkeypatch, tmp_path_factory):
    """No test may open the library of whoever runs it, not even one that forgets to name its own."""
    home = tmp_path_factory.mktemp("home")
    monkeypatch.setenv("STEM_CACHE_DIR", str(home / "library"))
    monkeypatch.delenv("STEM_LIBRARY_DIR", raising=False)


@pytest.fixture
def synthetic_wav(tmp_path: Path) -> Path:
    """Generate a short synthetic stereo WAV file (2 seconds of sine wave)."""
    sample_rate = 44100
    duration = 2.0
    t = np.linspace(0, duration, int(sample_rate * duration), dtype=np.float32)

    left = np.sin(2 * np.pi * 440 * t) * 0.5
    right = np.sin(2 * np.pi * 554 * t) * 0.5
    stereo = np.column_stack([left, right])

    path = tmp_path / "test_input.wav"
    wavfile.write(str(path), sample_rate, stereo)
    return path


@pytest.fixture
def mono_wav(tmp_path: Path) -> Path:
    """Generate a short mono WAV file."""
    sample_rate = 44100
    duration = 1.0
    t = np.linspace(0, duration, int(sample_rate * duration), dtype=np.float32)
    wav = np.sin(2 * np.pi * 440 * t) * 0.5

    path = tmp_path / "test_mono.wav"
    wavfile.write(str(path), sample_rate, wav)
    return path


# --------------------------------------------------------------------------
# Decode fixtures: one short file per format, generated once per test session
# with ffmpeg and shared by every test that asks for them.
# --------------------------------------------------------------------------

FIXTURE_SECONDS = 2.0
FIXTURE_FREQ = 440.0


def _fixture_source(sample_rate: int, channels: int) -> np.ndarray:
    """Deterministic sine at FIXTURE_FREQ Hz, float32 ``[N, channels]`` (right channel a fifth up)."""
    t = np.arange(int(FIXTURE_SECONDS * sample_rate), dtype=np.float64) / sample_rate
    cols = [0.5 * np.sin(2 * np.pi * FIXTURE_FREQ * t)]
    if channels == 2:
        cols.append(0.5 * np.sin(2 * np.pi * FIXTURE_FREQ * 1.5 * t))
    return np.column_stack(cols).astype(np.float32)


@pytest.fixture(scope="session")
def audio_fixtures(tmp_path_factory) -> dict[str, Path]:
    """name -> file for ``wav``, ``mp3``, ``flac``, ``mono_wav`` and ``wav_48k``.

    All are 2 s of the same 440 Hz tone (see FIXTURE_SECONDS / FIXTURE_FREQ).
    The WAVs are written directly, the MP3 and FLAC are encoded by ffmpeg from
    the stereo WAV. Skips the session's users when ffmpeg is missing.
    """
    import shutil
    import subprocess

    if shutil.which("ffmpeg") is None:
        pytest.skip("ffmpeg is not installed")
    folder = tmp_path_factory.mktemp("audio-fixtures")
    files = {
        "wav": folder / "stereo.wav",
        "mono_wav": folder / "mono.wav",
        "wav_48k": folder / "stereo-48k.wav",
        "mp3": folder / "stereo.mp3",
        "flac": folder / "stereo.flac",
    }
    wavfile.write(files["wav"], 44100, _fixture_source(44100, 2))
    wavfile.write(files["mono_wav"], 44100, _fixture_source(44100, 1)[:, 0])
    wavfile.write(files["wav_48k"], 48000, _fixture_source(48000, 2))
    for name, codec in (("mp3", "libmp3lame"), ("flac", "flac")):
        subprocess.run(
            ["ffmpeg", "-nostdin", "-v", "error", "-y", "-i", str(files["wav"]),
             "-c:a", codec, str(files[name])],
            check=True,
        )
    return files
