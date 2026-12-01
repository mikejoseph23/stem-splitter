import subprocess

import numpy as np
import pytest
from scipy.io import wavfile

from stem_splitter import audio
from stem_splitter.audio import (
    AudioDecodeError,
    FFmpegNotFoundError,
    decode,
    encode_mp3,
    encode_wav,
)


def _tone(seconds: float, sr: int, freq: float = 440.0) -> np.ndarray:
    t = np.arange(int(seconds * sr), dtype=np.float32) / sr
    return (0.5 * np.sin(2 * np.pi * freq * t)).astype(np.float32)


class TestDecode:
    def test_stereo_wav_round_trips(self, tmp_path):
        left, right = _tone(1.0, 44100, 440), _tone(1.0, 44100, 554)
        path = tmp_path / "stereo.wav"
        wavfile.write(path, 44100, np.column_stack([left, right]))

        wav = decode(path)

        assert wav.dtype == np.float32
        assert wav.shape == (2, 44100)
        assert wav.flags.c_contiguous and wav.flags.writeable
        np.testing.assert_allclose(wav[0], left, atol=1e-6)
        np.testing.assert_allclose(wav[1], right, atol=1e-6)

    def test_mono_is_duplicated(self, tmp_path):
        mono = _tone(0.5, 44100)
        path = tmp_path / "mono.wav"
        wavfile.write(path, 44100, mono)

        wav = decode(path)

        assert wav.shape == (2, mono.size)
        np.testing.assert_array_equal(wav[0], wav[1])
        np.testing.assert_allclose(wav[0], mono, atol=1e-6)

    def test_surround_is_downmixed_to_stereo(self, tmp_path):
        six = np.column_stack([_tone(0.5, 44100)] * 6)
        path = tmp_path / "six.wav"
        wavfile.write(path, 44100, six)

        wav = decode(path)

        assert wav.shape == (2, six.shape[0])
        assert np.abs(wav).max() > 0.1

    def test_resamples_to_44100(self, tmp_path):
        path = tmp_path / "48k.wav"
        wavfile.write(path, 48000, _tone(1.0, 48000))

        wav = decode(path)

        assert wav.shape[0] == 2
        assert abs(wav.shape[1] - 44100) <= 64

    def test_int16_is_scaled_to_unit_range(self, tmp_path):
        pcm = (_tone(0.5, 44100) * 32767).astype(np.int16)
        path = tmp_path / "int16.wav"
        wavfile.write(path, 44100, pcm)

        wav = decode(path)

        assert 0.45 < np.abs(wav).max() <= 0.51

    def test_compressed_format(self, tmp_path):
        src = tmp_path / "src.wav"
        wavfile.write(src, 44100, _tone(1.0, 44100))
        m4a = tmp_path / "song.m4a"
        subprocess.run(["ffmpeg", "-v", "error", "-i", str(src), "-c:a", "aac", str(m4a)],
                       check=True)

        wav = decode(m4a)

        assert wav.shape[0] == 2
        assert abs(wav.shape[1] - 44100) < 4096  # encoder padding

    def test_missing_file(self, tmp_path):
        with pytest.raises(FileNotFoundError):
            decode(tmp_path / "nope.wav")

    def test_non_audio_file(self, tmp_path):
        path = tmp_path / "notes.txt"
        path.write_text("definitely not audio\n" * 50)
        with pytest.raises(AudioDecodeError, match="notes.txt"):
            decode(path)

    def test_media_without_audio_stream(self, tmp_path):
        png = tmp_path / "cover.png"
        subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=16x16",
                        "-frames:v", "1", str(png)], check=True)
        with pytest.raises(AudioDecodeError, match="no audio stream"):
            decode(png)

    def test_empty_file(self, tmp_path):
        path = tmp_path / "empty.mp3"
        path.write_bytes(b"")
        with pytest.raises(AudioDecodeError):
            decode(path)

    def test_missing_ffmpeg(self, tmp_path):
        path = tmp_path / "x.wav"
        wavfile.write(path, 44100, _tone(0.1, 44100))
        with pytest.raises(FFmpegNotFoundError, match="brew install ffmpeg"):
            decode(path, ffmpeg="ffmpeg-does-not-exist")

    def test_errors_share_a_base_class(self):
        assert issubclass(FFmpegNotFoundError, audio.AudioError)
        assert issubclass(AudioDecodeError, audio.AudioError)


def _dominant_hz(channel: np.ndarray, sr: int = 44100) -> float:
    spectrum = np.abs(np.fft.rfft(channel * np.hanning(channel.size)))
    return float(np.argmax(spectrum) * sr / channel.size)


class TestDecodeFixtures:
    """The shared session fixtures (tests/conftest.py): one file per format, same 2 s tone."""

    @pytest.mark.parametrize("name", ["wav", "mp3", "flac", "mono_wav", "wav_48k"])
    def test_every_format_decodes_to_the_same_stereo_tone(self, audio_fixtures, name):
        wav = decode(audio_fixtures[name])

        assert wav.dtype == np.float32
        assert wav.shape[0] == 2
        # Lossy encoders pad, resampling rounds: allow a frame or two of slack.
        assert abs(wav.shape[1] - 2 * 44100) < 4096
        assert 0.3 < np.abs(wav).max() <= 0.6
        assert abs(_dominant_hz(wav[0]) - 440.0) < 2.0

    @pytest.mark.parametrize("name", ["wav", "flac"])
    def test_lossless_formats_match_the_source_exactly(self, audio_fixtures, name):
        ref, wav = decode(audio_fixtures["wav"]), decode(audio_fixtures[name])
        assert wav.shape == ref.shape
        # FLAC is 16 bit, the WAV fixture is float32: a quantization step of error.
        np.testing.assert_allclose(wav, ref, atol=1 / 32767)

    def test_mp3_is_close_to_the_source(self, audio_fixtures):
        ref, wav = decode(audio_fixtures["wav"]), decode(audio_fixtures["mp3"])
        # The encoder delay shifts the signal; compare level, not samples.
        assert np.sqrt(np.mean(wav**2)) == pytest.approx(np.sqrt(np.mean(ref**2)), rel=0.1)

    def test_mono_keeps_its_level_and_fills_both_channels(self, audio_fixtures):
        wav = decode(audio_fixtures["mono_wav"])
        np.testing.assert_array_equal(wav[0], wav[1])
        # No 3 dB drop from a naive upmix: peak stays near the source's 0.5.
        assert np.abs(wav).max() == pytest.approx(0.5, abs=0.01)

    def test_48k_is_resampled_to_the_same_duration(self, audio_fixtures):
        wav = decode(audio_fixtures["wav_48k"])
        assert abs(wav.shape[1] - 2 * 44100) <= 64

    @pytest.mark.parametrize("suffix", [".mp3", ".flac", ".wav"])
    def test_non_audio_file_with_an_audio_extension_raises_decode_error(self, tmp_path, suffix):
        path = tmp_path / f"fake{suffix}"
        path.write_text("these bytes are not audio\n" * 100)
        with pytest.raises(AudioDecodeError, match=f"fake{suffix}"):
            decode(path)

    def test_header_only_file_raises_decode_error(self, audio_fixtures, tmp_path):
        data = audio_fixtures["flac"].read_bytes()
        path = tmp_path / "cut.flac"
        path.write_bytes(data[:100])  # header only, no frames
        with pytest.raises(AudioDecodeError):
            decode(path)


class TestEncode:
    def test_wav_round_trip(self, tmp_path):
        wav = np.stack([_tone(0.5, 44100, 440), _tone(0.5, 44100, 660)])
        path = tmp_path / "out.wav"

        encode_wav(path, wav)

        np.testing.assert_allclose(decode(path), wav, atol=1e-6)

    def test_mp3_round_trip(self, tmp_path):
        wav = np.stack([_tone(1.0, 44100, 440), _tone(1.0, 44100, 440)])
        path = tmp_path / "out.mp3"

        encode_mp3(path, wav)

        assert path.read_bytes()[:3] in (b"ID3", b"\xff\xfb", b"\xff\xf3")
        back = decode(path)
        assert back.shape[0] == 2
        assert abs(back.shape[1] - wav.shape[1]) < 4096
        assert 0.4 < np.abs(back).max() < 0.6

    def test_encode_rejects_wrong_shape(self, tmp_path):
        with pytest.raises(ValueError):
            encode_wav(tmp_path / "x.wav", np.zeros(10, dtype=np.float32))


def _tagged(tmp_path, name="tagged.m4a", **tags):
    """A 1 s tone with ``-metadata`` tags, encoded by ffmpeg."""
    import shutil

    if shutil.which("ffmpeg") is None:
        pytest.skip("ffmpeg is not installed")
    src = tmp_path / "src.wav"
    wavfile.write(src, 44100, _tone(1.0, 44100))
    out = tmp_path / name
    cmd = ["ffmpeg", "-nostdin", "-v", "error", "-y", "-i", str(src)]
    for key, value in tags.items():
        cmd += ["-metadata", f"{key}={value}"]
    subprocess.run([*cmd, str(out)], check=True)
    return out


class TestTrackTags:
    def test_title_and_artist(self, tmp_path):
        f = _tagged(tmp_path, title="Roundabout", artist="Yes")
        assert audio.probe_tags(f) == {"title": "Roundabout", "artist": "Yes"}
        assert audio.track_label(f, "whatever.m4a") == "Yes - Roundabout"

    def test_title_only_uses_the_tag_title_alone(self, tmp_path):
        f = _tagged(tmp_path, title="Roundabout")
        assert audio.probe_tags(f) == {"title": "Roundabout"}
        assert audio.track_label(f, "whatever.m4a") == "Roundabout"

    def test_artist_without_title_falls_back_to_filename(self, tmp_path):
        f = _tagged(tmp_path, artist="Yes")
        assert audio.track_label(f, "My Song.m4a") == "My Song"

    def test_no_tags_falls_back_to_filename_without_extension(self, tmp_path):
        f = _tagged(tmp_path)
        assert audio.probe_tags(f) == {}
        assert audio.track_label(f, "My Song.v2.m4a") == "My Song.v2"

    def test_album_artist_is_the_fallback_artist(self, tmp_path):
        f = _tagged(tmp_path, title="Song", album_artist="Band")
        assert audio.track_label(f, "x.m4a") == "Band - Song"

    def test_keys_are_case_insensitive_and_values_are_trimmed(self, tmp_path):
        f = _tagged(tmp_path, name="t.mp3", TITLE="  Song  ", ARTIST="  Band ")
        assert audio.track_label(f, "x.mp3") == "Band - Song"

    def test_blank_tags_count_as_missing(self, tmp_path):
        f = _tagged(tmp_path, title="   ", artist="Band")
        assert audio.track_label(f, "Real Name.m4a") == "Real Name"

    def test_ffprobe_failure_falls_back_to_filename(self, tmp_path):
        junk = tmp_path / "junk.m4a"
        junk.write_bytes(b"not audio at all")
        assert audio.probe_tags(junk) == {}
        assert audio.track_label(junk, "junk.m4a") == "junk"
        assert audio.track_label(tmp_path / "missing.m4a", "missing.m4a") == "missing"

    def test_missing_ffprobe_falls_back_to_filename(self, tmp_path, monkeypatch):
        f = _tagged(tmp_path, title="Song", artist="Band")
        monkeypatch.setattr(audio, "_find_ffprobe", lambda ffmpeg="ffmpeg": None)
        assert audio.track_label(f, "plain.m4a") == "plain"

    def test_unexpected_probe_output_never_raises(self, tmp_path, monkeypatch):
        f = _tagged(tmp_path, title="Song")

        class Proc:
            returncode, stdout = 0, "not json"

        monkeypatch.setattr(audio.subprocess, "run", lambda *a, **k: Proc())
        assert audio.probe_tags(f) == {}
