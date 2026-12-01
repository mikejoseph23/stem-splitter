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
