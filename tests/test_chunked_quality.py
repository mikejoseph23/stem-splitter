"""Slow lane: chunked separation with the real model against a whole-file pass.

Uses a 60 s excerpt of the first file in ``test-tracks/`` when there is one
(from 60 s in, where a song is usually fully playing) and synthetic music
otherwise. Run with ``pytest -m slow -s tests/test_chunked_quality.py`` to see
the per-stem SNR table; it is also printed straight to the terminal when run
without ``-s``.

The seam criterion is relative to the whole-file reference: the plan's literal
"seam step within 1.5x of the track median" also fails on the reference itself
on some songs (docs/seam-quality.md), so it measures the music. The shipped
crossfade scheme matches the reference exactly, which the first test asserts;
the second applies the ratio test to the same numbers, as
``scripts/seam_quality.py`` does.
"""

import importlib.util
import random
import subprocess
import sys
from pathlib import Path
from unittest.mock import patch

import numpy as np
import pytest

from stem_splitter.audio import decode
from stem_splitter.engine import SAMPLERATE, ChunkPlan, DemucsSeparator

REPO_ROOT = Path(__file__).resolve().parent.parent
EXCERPT_SECONDS = 60
SEAM_LIMIT = 1.5

pytestmark = pytest.mark.slow


def _load_seam_script():
    spec = importlib.util.spec_from_file_location(
        "seam_quality", REPO_ROOT / "scripts" / "seam_quality.py"
    )
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


seam_quality = _load_seam_script()


def _excerpt() -> tuple[np.ndarray, str]:
    audio = seam_quality.default_input()
    if audio is None:
        return seam_quality.synthetic(EXCERPT_SECONDS), "synthetic music"
    wav = decode(audio)
    start = min(60 * SAMPLERATE, max(0, wav.shape[1] - EXCERPT_SECONDS * SAMPLERATE))
    return wav[:, start : start + EXCERPT_SECONDS * SAMPLERATE].copy(), f"{audio.name} excerpt"


@pytest.fixture(scope="module")
def separator():
    return DemucsSeparator()


@pytest.fixture(scope="module")
def excerpt():
    return _excerpt()


@pytest.fixture(scope="module")
def reference(separator, excerpt):
    """(track, plan, whole-file stems, in-order chunked stems)."""
    track = separator.prepare(excerpt[0])
    plan = ChunkPlan.for_track(track.num_samples)
    whole = separator.separate_whole(track)
    chunked = np.concatenate(
        [separator.separate_chunk(track, plan, i) for i in range(plan.num_chunks)], axis=2
    )
    return track, plan, whole, chunked


def test_chunked_reassembly_matches_whole_file(separator, excerpt, reference, capsys):
    track, plan, whole, chunked = reference
    assert plan.num_chunks == EXCERPT_SECONDS // 10
    assert chunked.shape == whole.shape == (4, 2, track.num_samples)

    snrs = {name: seam_quality.snr_db(whole[s], chunked[s]) for s, name in enumerate(separator.sources)}
    with capsys.disabled():
        print(f"\n[{excerpt[1]}, {plan.num_chunks} chunks of 10 s] chunked vs whole-file SNR:")
        for name, snr in snrs.items():
            print(f"  {name:<7} {snr:6.1f} dB")

    np.testing.assert_allclose(chunked, whole, rtol=0, atol=1e-5)
    for name, snr in snrs.items():
        assert snr > 80, f"{name} SNR {snr:.1f} dB"


def test_seam_discontinuity_is_no_worse_than_the_reference(separator, reference):
    _, plan, whole, chunked = reference
    for s, name in enumerate(separator.sources):
        seam, other = seam_quality.seam_steps(chunked[s], plan)
        ref_seam, ref_other = seam_quality.seam_steps(whole[s], plan)
        ratio = np.median(seam) / np.median(other)
        ref_ratio = np.median(ref_seam) / np.median(ref_other)
        local = np.median(seam_quality.local_ratios(chunked[s], plan))
        ref_local = np.median(seam_quality.local_ratios(whole[s], plan))
        assert ratio <= SEAM_LIMIT * ref_ratio, f"{name}: seam ratio {ratio:.2f} vs reference {ref_ratio:.2f}"
        assert local <= SEAM_LIMIT * ref_local, f"{name}: local ratio {local:.2f} vs reference {ref_local:.2f}"


def test_out_of_order_chunks_equal_in_order(separator, reference):
    track, plan, _, in_order = reference
    indices = list(range(plan.num_chunks))
    random.Random(7).shuffle(indices)
    assert indices != sorted(indices)
    pieces = {i: separator.separate_chunk(track, plan, i) for i in indices}
    shuffled = np.concatenate([pieces[i] for i in range(plan.num_chunks)], axis=2)
    np.testing.assert_allclose(shuffled, in_order, rtol=0, atol=1e-5)


def test_stem_split_cli_on_mp3_input_writes_four_full_length_stems(tmp_path, excerpt):
    import shutil

    from scipy.io import wavfile

    if shutil.which("ffmpeg") is None:
        pytest.skip("ffmpeg is not installed")
    wav16 = (np.clip(excerpt[0][:, : 20 * SAMPLERATE], -1, 1) * 32767).astype(np.int16)
    src_wav, mp3 = tmp_path / "in.wav", tmp_path / "song.mp3"
    wavfile.write(src_wav, SAMPLERATE, wav16.T)
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-y", "-i", str(src_wav),
                    "-c:a", "libmp3lame", "-b:a", "192k", str(mp3)], check=True)
    expected = decode(mp3).shape[1]
    out = tmp_path / "output"

    from stem_splitter.cli import main

    with patch.object(sys, "argv", ["stem-split", str(mp3), "-o", str(out), "-m", "htdemucs"]):
        main()

    for stem in ["drums", "bass", "other", "vocals"]:
        written = decode(out / "song" / f"{stem}.wav")
        assert written.shape == (2, expected), stem
        assert np.isfinite(written).all()
