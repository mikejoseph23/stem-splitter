import os
import numpy as np
import pytest
from pathlib import Path
from scipy.io import wavfile

# Allow MPS fallback to CPU for unsupported ops (e.g. large conv1d in short audio)
os.environ["PYTORCH_ENABLE_MPS_FALLBACK"] = "1"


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
