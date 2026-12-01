"""Fast-lane integration: real ffmpeg decode -> JobManager -> StemCache, FakeSeparator as model.

Covers what the unit modules cannot on their own: the default decode path on
every fixture format, peaks computed from decoded audio, and crash recovery
driven through the job manager rather than the cache alone.
"""

import numpy as np
import pytest

from stem_splitter.audio import decode
from stem_splitter.cache import StemCache
from stem_splitter.engine import SAMPLERATE, ChunkPlan, FakeSeparator
from stem_splitter.jobs import JobManager

TIMEOUT = 20
CHUNK_SECONDS = 0.25  # 8 chunks for the 2 s fixtures
CHUNK = int(CHUNK_SECONDS * SAMPLERATE)


def make_manager(tmp_path, sep=None, cache_dir="cache"):
    cache = StemCache(tmp_path / cache_dir)
    jm = JobManager(cache, sep or FakeSeparator(), chunk_samples=CHUNK)  # default decode: ffmpeg
    return jm, cache


def run(jm):
    jm.start()
    assert jm.wait_idle(TIMEOUT)


class CountingSeparator(FakeSeparator):
    def __init__(self):
        super().__init__()
        self.computed: list[int] = []

    def separate_chunk(self, track, plan, index):
        self.computed.append(index)
        return super().separate_chunk(track, plan, index)


@pytest.mark.parametrize("name", ["wav", "mp3", "flac", "mono_wav", "wav_48k"])
def test_each_format_flows_through_decode_split_and_cache(tmp_path, audio_fixtures, name):
    jm, cache = make_manager(tmp_path)
    try:
        info = jm.submit(audio_fixtures[name])
        run(jm)
    finally:
        jm.stop(TIMEOUT)

    source = decode(audio_fixtures[name])
    final = cache.info(info["id"])
    assert final["complete"] and all(final["chunks_ready"])
    assert final["num_samples"] == source.shape[1]
    assert final["num_chunks"] == -(-source.shape[1] // CHUNK)

    stems = np.concatenate(
        [cache.read_chunk(info["id"], i) for i in range(final["num_chunks"])], axis=2
    )
    assert stems.shape == (4, 2, source.shape[1])
    np.testing.assert_allclose(stems.sum(axis=0), source, atol=4 / 32767)  # int16 storage

    peaks = cache.read_peaks(info["id"])
    mix = source.mean(axis=0)
    assert peaks["buckets"] == len(peaks["min"]) == len(peaks["max"])
    assert max(peaks["max"]) == pytest.approx(mix.max(), abs=1e-4)
    assert min(peaks["min"]) == pytest.approx(mix.min(), abs=1e-4)


def test_same_bytes_hit_the_cache_and_a_new_model_misses(tmp_path, audio_fixtures):
    sep = CountingSeparator()
    jm, cache = make_manager(tmp_path, sep)
    try:
        first = jm.submit(audio_fixtures["wav"])
        assert first["complete"] is False  # miss
        run(jm)
        computed = list(sep.computed)
        assert computed == list(range(first["num_chunks"]))

        copy = tmp_path / "renamed-copy.wav"
        copy.write_bytes(audio_fixtures["wav"].read_bytes())
        hit = jm.submit(copy)  # same bytes under another name
        assert hit["id"] == first["id"] and hit["complete"] is True
        assert jm.wait_idle(TIMEOUT)
        assert sep.computed == computed  # nothing recomputed

        other = JobManager(cache, FakeSeparator(name="other-model"), chunk_samples=CHUNK)
        assert other.submit(audio_fixtures["wav"])["id"] != first["id"]
    finally:
        jm.stop(TIMEOUT)


def test_resume_recomputes_unflagged_chunk_and_never_a_flagged_one(tmp_path, audio_fixtures):
    """Crash safety through the job manager.

    Chunks 0 and 1 are committed. Chunk 2's samples reached the disk but the
    process died before its flag: it must be computed again, 0 and 1 must not.
    """
    sep1 = CountingSeparator()
    jm1, cache1 = make_manager(tmp_path, sep1)
    info = jm1.submit(audio_fixtures["wav"])
    tid = info["id"]
    assert info["num_chunks"] >= 5
    # Commit chunks 0 and 1 by hand, as a finished worker would have.
    plan_sep = FakeSeparator()
    wav = decode(audio_fixtures["wav"])
    track = plan_sep.prepare(wav)
    plan = ChunkPlan(track.num_samples, CHUNK)
    for i in (0, 1):
        cache1.write_chunk(tid, i, plan_sep.separate_chunk(track, plan, i))
    stems_file = cache1.root / tid / "stems.i16"

    # Garbage samples for chunk 2 with no flag (crash mid-commit).
    mm = np.memmap(stems_file, dtype=np.int16, mode="r+",
                   shape=(4, 2, info["num_samples"]))
    flagged_samples = np.array(mm[:, :, : 2 * CHUNK])
    mm[:, :, 2 * CHUNK : 3 * CHUNK] = 4321
    mm.flush()
    del mm
    jm1.stop(TIMEOUT)

    sep2 = CountingSeparator()
    jm2, cache2 = make_manager(tmp_path, sep2)
    try:
        assert cache2.missing_chunks(tid)[0] == 2
        jm2.submit(audio_fixtures["wav"])
        run(jm2)
    finally:
        jm2.stop(TIMEOUT)

    assert 0 not in sep2.computed and 1 not in sep2.computed  # flagged: never recomputed
    assert sep2.computed[0] == 2  # unflagged: recomputed first
    assert sorted(sep2.computed) == list(range(2, info["num_chunks"]))
    mm = np.memmap(cache2.root / tid / "stems.i16", dtype=np.int16, mode="r",
                   shape=(4, 2, info["num_samples"]))
    np.testing.assert_array_equal(mm[:, :, : 2 * CHUNK], flagged_samples)  # flagged bytes untouched
    assert not np.any(mm[:, :, 2 * CHUNK : 3 * CHUNK] == 4321)  # garbage replaced
    del mm
    assert cache2.info(tid)["complete"]
