# Worker Summary: M4 Testing: Engine and Cache

**Status:** Completed

## Work completed (coverage map: checklist item -> test)

Fast lane:

- ChunkPlan (bounds, exact multiple, short final chunk, shorter than one chunk): already covered, `tests/test_engine.py::TestChunkPlan` (`test_exact_multiple`, `test_short_final_chunk`, `test_track_shorter_than_one_chunk`, `test_bounds_tile_the_track`, plus one-sample and empty cases).
- Decode WAV/MP3/FLAC/mono/48 kHz from session fixtures, non-audio error: NEW `audio_fixtures` session fixture in `tests/conftest.py` (ffmpeg, generated once) and `tests/test_audio.py::TestDecodeFixtures` (`test_every_format_decodes_to_the_same_stereo_tone`, `test_lossless_formats_match_the_source_exactly`, `test_mp3_is_close_to_the_source`, `test_mono_keeps_its_level_and_fills_both_channels`, `test_48k_is_resampled_to_the_same_duration`, `test_non_audio_file_with_an_audio_extension_raises_decode_error`, `test_header_only_file_raises_decode_error`). Existing `TestDecode::test_non_audio_file` kept.
- Cache miss then hit, different id for different model: `tests/test_cache.py::test_track_id_depends_on_bytes_and_model_not_name`, `test_create_existing_track_is_a_hit`; end to end with real decode in NEW `tests/test_pipeline.py::test_same_bytes_hit_the_cache_and_a_new_model_misses`.
- int16 round trip and clamping: already covered, `test_cache.py::test_int16_roundtrip_within_tolerance`, `test_int16_clamps_out_of_range`, `test_write_clamps_loud_chunks`.
- Crash safety (unflagged recomputed, flagged never): cache level `test_cache.py::test_samples_without_flag_are_treated_as_missing`, `test_failed_meta_replace_leaves_no_flag`, `test_jobs.py::test_resume_after_restart_only_computes_missing_chunks`; NEW job-level `test_pipeline.py::test_resume_recomputes_unflagged_chunk_and_never_a_flagged_one` (garbage samples without flag are recomputed first, flagged chunks neither recomputed nor modified).
- LRU eviction (oldest first, cap, never the active track): already covered, `test_cache.py::test_eviction_removes_oldest_first_until_under_cap`, `test_eviction_respects_recent_use`, `test_eviction_never_removes_protected_tracks`, `test_jobs.py::test_eviction_runs_after_completion_and_spares_the_active_track`, `test_unfinished_tracks_are_not_evicted`.
- JobManager (default order, set_priority, wrap-around, switching and auto-resume, event sequence, error isolation): already covered, `test_jobs.py::test_default_order_and_event_sequence`, `test_priority_before_start_jumps_then_wraps`, `test_priority_takes_effect_after_the_chunk_in_flight`, `test_new_track_preempts_and_previous_resumes_with_progress_kept`, `test_prioritizing_another_track_switches_active`, `test_model_error_is_isolated_to_its_track`, `test_a_raising_subscriber_does_not_stop_delivery_or_worker`. Added: every fixture format flows through the real decode path, `test_pipeline.py::test_each_format_flows_through_decode_split_and_cache`.
- Peaks bucket count and bounds: already covered, `test_cache.py::test_peaks_bucket_count_and_bounds`, `test_peaks_short_track_has_no_empty_buckets`; NEW from decoded audio in `test_pipeline.py::test_each_format_flows_through_decode_split_and_cache`.

Slow lane (all NEW in `tests/test_chunked_quality.py`, 60 s excerpt of `test-tracks/1.m4a`, synthetic fallback):

- Chunked vs whole-file, SNR reported: `test_chunked_reassembly_matches_whole_file` (allclose atol 1e-5, SNR table printed to the terminal; all four stems infinite SNR, i.e. bit-identical).
- Seam criterion relative to the reference (seam and local ratios within 1.5x of the reference's): `test_seam_discontinuity_is_no_worse_than_the_reference`, reusing `scripts/seam_quality.py` helpers.
- Out-of-order equals in-order: `test_out_of_order_chunks_equal_in_order` (shuffled order, whole track compared). Existing `test_engine.py::TestDemucsSeparator::test_order_independent` kept.
- `stem-split` end to end on MP3 input: `test_stem_split_cli_on_mp3_input_writes_four_full_length_stems` (20 s MP3, four WAVs of exactly the decoded length).

Gate:

- Fast lane green: 134 passed, 7 s (limit 60 s).
- Slow lane green: 16 passed, 30 s on the Mac Studio (MPS).

## Files modified

`tests/conftest.py`, `tests/test_audio.py`, `tests/test_pipeline.py` (new), `tests/test_chunked_quality.py` (new). Commit `871d440`.

## Issues or blockers

None. No bugs found in `audio.py`, `engine.py`, `cache.py` or `jobs.py`; no source files changed.

## Notes for orchestrator

- The plan's literal seam criterion is not asserted; the relative one is (per the M2 note). Output is bit-identical, so the ratio test is a regression guard for a future change to the seam scheme.
- The slow CLI test runs on the real device (MPS), not patched to CPU, using `htdemucs` to avoid downloading the four `htdemucs_ft` models.
- `tests/test_chunked_quality.py` imports `scripts/seam_quality.py` by path, so renaming those helpers (`snr_db`, `seam_steps`, `local_ratios`, `synthetic`, `default_input`) breaks it.

## Review Materials

none

## Start time and end time

Start 2026-12-01 12:42, end 2026-12-01 12:45
