# M6 Testing: API, worker summary

**Status:** Completed. Commit `731db15`.

## Work completed

- [x] Upload returns a valid `TrackInfo`; same bytes return same id with no recompute: `test_upload_returns_track_info`, `test_same_bytes_again_is_a_cache_hit_with_no_recompute`, `test_same_bytes_while_in_flight_adds_no_second_job`, `test_different_bytes_are_different_tracks`
- [x] Chunk fetch (length, planar order, short final chunk, headers): `test_chunk_payload_is_planar_float32_and_exact`, `test_planar_order_is_stem_major_then_channel`, `test_final_short_chunk`
- [x] 409 / 404: `test_chunk_not_ready_is_409_then_200_once_released`, `test_stem_wav_on_incomplete_track_is_409`, `test_unknown_ids_and_chunks_are_404`, `test_unknown_stem_on_incomplete_track_is_404_not_409`
- [x] SSE state, order, done: `test_sse_state_then_chunks_in_order_then_done`, `test_sse_connected_after_done_reports_done`, `test_sse_state_mid_way_shows_chunks_already_ready`, `test_sse_state_is_queued_for_a_paused_track`, `test_sse_reports_separation_error`
- [x] Priority changes event order: `test_priority_reorders_later_chunk_ready_events` (order 0,4,5,1,2,3), `test_priority_can_move_back_to_an_earlier_chunk`, `test_priority_beyond_the_end_is_clamped`, `test_priority_on_a_complete_track_is_a_no_op`
- [x] Library order and DELETE: `test_library_is_most_recently_used_first`, `test_empty_library_is_an_empty_list`, `test_delete_removes_the_track_and_its_files`, `test_delete_while_separating_stops_the_job_cleanly`
- [x] Non-audio upload 422 with message: `test_non_audio_upload_is_422_with_message`, `test_failed_upload_leaves_no_temp_file`
- [x] Peaks and stem WAV: `test_peaks_are_well_formed`, `test_peaks_are_available_before_separation_finishes`, `test_stem_wav_is_a_valid_16_bit_stereo_wav_with_the_right_samples` (parsed with scipy, per-chunk sample check, Content-Disposition with non-ASCII title), `test_each_stem_wav_has_its_own_audio`, `test_stem_wav_ends_with_the_final_short_chunk`
- [x] Orchestrator extras: 413 (`test_upload_over_limit_is_413_while_streaming`, `test_upload_far_over_limit_is_413_from_content_length`, `test_upload_at_the_limit_is_accepted`); multipart edges (`..._without_file_field_...`, `..._plain_form_field_named_file_...`, `..._not_multipart_...`, `test_empty_upload_is_422`, `test_first_file_part_wins`, filename path traversal); priority bad body (9 parametrized cases, 422, and the bad request changes nothing); shutdown with an open SSE stream (`test_sse_stream_ends_on_server_shutdown`, `test_app_shutdown_with_an_open_sse_stream_does_not_hang`)
- [x] Fast lane green and under 60 s

## Design

`GatedSeparator` blocks each chunk on a semaphore and records the call order; the test releases chunks one at a time. Stem `s`, channel `c`, chunk `i` is filled with a known constant, so layout and chunk mapping are exact. No sleeps decide any outcome (only deadline-bounded polling for completion). `TestClient` buffers whole responses, so `SSEStream` drives the ASGI app directly on the client's event loop (`client.portal`) and parses frames incrementally.

## Files modified

- `/Users/michaeljosephwork/git/stem-splitter/tests/test_api.py` (new, 50 tests)
- `/Users/michaeljosephwork/git/stem-splitter/tests/test_server.py` (removed the 0.5 s delay based 409 test, now covered deterministically; docstring updated)

## Test status

Fast lane: 191 passed (141 before), 16 deselected, about 15 s wall for pytest in this shared tree. `test_api.py` plus `test_server.py` ran 10 times in a row: 57 passed every time, about 7.4 s each. JS lane is M8's and was not touched.

## Issues or blockers

None. No bugs found in `server.py`; I did not modify it.

## Notes for orchestrator

- `TestClient` cannot stream SSE (it waits for the response to end), so the plan's hint to use `client.stream(...)` does not work here; `SSEStream` in `test_api.py` is the replacement and M9 can reuse it.
- Behaviours pinned that M9 may rely on: priority is clamped to the last chunk; priority on a complete track is a no-op returning `TrackInfo`; an unknown stem on an incomplete track is 404 not 409; re-uploading a cached track keeps its original title; the first `file` part wins.
- No contract change needed.

## Review Materials

none

## Start time and end time

2026-12-01 12:48 to 2026-12-01 12:53
