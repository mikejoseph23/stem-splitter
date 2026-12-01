import subprocess
import sys
import time

import numpy as np
import pytest

from stem_splitter.engine import (
    CHANNELS,
    DEMUCS_SOURCES,
    SAMPLERATE,
    ChunkPlan,
    FakeSeparator,
    PreparedTrack,
    Separator,
    _version_tuple,
    normalize,
)


def _noise(n: int, seed: int = 0) -> np.ndarray:
    return np.random.default_rng(seed).standard_normal((CHANNELS, n)).astype(np.float32) * 0.2


class TestChunkPlan:
    def test_exact_multiple(self):
        plan = ChunkPlan(num_samples=300, chunk_samples=100)
        assert plan.num_chunks == 3
        assert [plan.bounds(i) for i in range(3)] == [(0, 100), (100, 200), (200, 300)]

    def test_short_final_chunk(self):
        plan = ChunkPlan(num_samples=250, chunk_samples=100)
        assert plan.num_chunks == 3
        assert plan.bounds(2) == (200, 250)

    def test_track_shorter_than_one_chunk(self):
        plan = ChunkPlan(num_samples=42, chunk_samples=100)
        assert plan.num_chunks == 1
        assert plan.bounds(0) == (0, 42)

    def test_one_extra_sample_makes_a_one_sample_chunk(self):
        plan = ChunkPlan(num_samples=101, chunk_samples=100)
        assert plan.num_chunks == 2
        assert plan.bounds(1) == (100, 101)

    def test_empty_track_has_no_chunks(self):
        assert ChunkPlan(num_samples=0, chunk_samples=100).num_chunks == 0

    def test_bounds_tile_the_track(self):
        plan = ChunkPlan(num_samples=10_584_123, chunk_samples=441_000)
        edges = [plan.bounds(i) for i in range(plan.num_chunks)]
        assert edges[0][0] == 0
        assert edges[-1][1] == plan.num_samples
        assert all(a[1] == b[0] for a, b in zip(edges, edges[1:]))

    @pytest.mark.parametrize("index", [-1, 3, 100])
    def test_out_of_range_index(self, index):
        with pytest.raises(IndexError):
            ChunkPlan(num_samples=300, chunk_samples=100).bounds(index)

    def test_accepts_numpy_int_index(self):
        assert ChunkPlan(300, 100).bounds(np.int64(1)) == (100, 200)

    @pytest.mark.parametrize("num, chunk", [(100, 0), (100, -5), (-1, 100)])
    def test_rejects_bad_sizes(self, num, chunk):
        with pytest.raises(ValueError):
            ChunkPlan(num_samples=num, chunk_samples=chunk)

    def test_for_track_uses_ten_second_chunks(self):
        plan = ChunkPlan.for_track(240 * SAMPLERATE)
        assert plan.chunk_samples == 441_000
        assert plan.num_chunks == 24

    def test_chunk_at(self):
        plan = ChunkPlan(num_samples=250, chunk_samples=100)
        assert [plan.chunk_at(s) for s in (0, 99, 100, 249)] == [0, 0, 1, 2]
        with pytest.raises(IndexError):
            plan.chunk_at(250)

    def test_is_frozen(self):
        plan = ChunkPlan(300, 100)
        with pytest.raises(AttributeError):
            plan.num_samples = 5


class TestNormalize:
    def test_matches_cli_formula(self):
        wav = _noise(10_000) + 0.05
        mix, mean, std = normalize(wav)
        ref = wav.mean(0).astype(np.float64)
        assert mean == pytest.approx(ref.mean())
        assert std == pytest.approx(ref.std(ddof=1))
        np.testing.assert_allclose(mix, (wav - mean) / std, rtol=1e-5, atol=1e-6)
        assert mix.dtype == np.float32

    def test_silence_does_not_divide_by_zero(self):
        mix, _mean, std = normalize(np.zeros((2, 1000), dtype=np.float32))
        assert std == 1.0
        assert np.isfinite(mix).all()


class TestFakeSeparator:
    def test_satisfies_protocol(self):
        assert isinstance(FakeSeparator(), Separator)

    def test_sources_match_demucs(self):
        assert FakeSeparator().sources == ["drums", "bass", "other", "vocals"]
        assert FakeSeparator().sources is not DEMUCS_SOURCES

    def test_chunk_shape_and_values(self):
        wav = _noise(250)
        sep = FakeSeparator()
        track = sep.prepare(wav)
        plan = ChunkPlan(num_samples=250, chunk_samples=100)

        out = sep.separate_chunk(track, plan, 2)

        assert out.shape == (4, 2, 50)
        assert out.dtype == np.float32
        np.testing.assert_allclose(out[0], wav[:, 200:250] * 0.25)

    def test_stems_sum_to_input(self):
        wav = _noise(1000)
        sep = FakeSeparator()
        track = sep.prepare(wav)
        plan = ChunkPlan(1000, 300)
        whole = np.concatenate(
            [sep.separate_chunk(track, plan, i) for i in range(plan.num_chunks)], axis=2
        )
        np.testing.assert_allclose(whole.sum(axis=0), wav, atol=1e-6)

    def test_order_independent(self):
        wav = _noise(1000)
        sep = FakeSeparator()
        track = sep.prepare(wav)
        plan = ChunkPlan(1000, 100)
        first = sep.separate_chunk(track, plan, 7)
        for i in range(plan.num_chunks):
            sep.separate_chunk(track, plan, i)
        np.testing.assert_array_equal(first, sep.separate_chunk(track, plan, 7))

    def test_custom_sources_still_sum_to_input(self):
        sep = FakeSeparator(sources=["a", "b", "c", "d", "e", "f"])
        wav = _noise(100)
        out = sep.separate_chunk(sep.prepare(wav), ChunkPlan(100, 100), 0)
        assert out.shape == (6, 2, 100)
        np.testing.assert_allclose(out.sum(axis=0), wav, atol=1e-6)

    def test_delay(self):
        sep = FakeSeparator(delay=0.05)
        track = sep.prepare(_noise(100))
        t0 = time.perf_counter()
        sep.separate_chunk(track, ChunkPlan(100, 100), 0)
        assert time.perf_counter() - t0 >= 0.05

    def test_rejects_mono_input(self):
        with pytest.raises(ValueError):
            FakeSeparator().prepare(np.zeros((1, 100), dtype=np.float32))

    def test_rejects_plan_for_another_track(self):
        sep = FakeSeparator()
        track = sep.prepare(_noise(100))
        with pytest.raises(ValueError, match="plan covers"):
            sep.separate_chunk(track, ChunkPlan(200, 100), 0)

    def test_prepared_track_length(self):
        assert PreparedTrack(mix=_noise(123)).num_samples == 123


class TestDeviceRule:
    @pytest.mark.parametrize("version, ok", [
        ("2.5.1", False), ("2.6.0", True), ("2.6.0+cpu", True), ("2.10.1", True),
        ("1.13.1", False), ("3.0.0", True),
    ])
    def test_mps_needs_torch_2_6(self, version, ok):
        assert (_version_tuple(version) >= (2, 6)) is ok


def test_fake_path_does_not_import_torch():
    code = (
        "import sys\n"
        "from stem_splitter.engine import ChunkPlan, FakeSeparator\n"
        "from stem_splitter.audio import decode\n"
        "import numpy as np\n"
        "s = FakeSeparator(); t = s.prepare(np.zeros((2, 10), np.float32))\n"
        "s.separate_chunk(t, ChunkPlan(10, 5), 1)\n"
        "assert 'torch' not in sys.modules, 'torch was imported'\n"
        "assert 'demucs' not in sys.modules, 'demucs was imported'\n"
    )
    result = subprocess.run([sys.executable, "-c", code], capture_output=True, text=True)
    assert result.returncode == 0, result.stderr
