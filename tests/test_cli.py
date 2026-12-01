import subprocess
import sys
from pathlib import Path
from unittest.mock import patch

import pytest
import torch

from stem_splitter.cli import get_device, MODELS, DEFAULT_MODEL


class TestGetDevice:
    def test_returns_string(self):
        device = get_device()
        assert device in ("mps", "cuda", "cpu")

    def test_mps_on_apple_silicon(self):
        """On this Mac Studio M3 with torch 2.6+, MPS is the recommended device."""
        if torch.backends.mps.is_available():
            assert get_device() == "mps"

    def test_old_torch_does_not_pick_mps(self):
        """torch 2.5.1 reports MPS available but Demucs fails on it."""
        with patch.object(torch.backends.mps, "is_available", return_value=True), \
             patch.object(torch.cuda, "is_available", return_value=False), \
             patch.object(torch, "__version__", "2.5.1"):
            assert get_device() == "cpu"

    def test_fallback_to_cpu(self):
        with patch.object(torch.backends.mps, "is_available", return_value=False), \
             patch.object(torch.cuda, "is_available", return_value=False):
            assert get_device() == "cpu"


class TestModels:
    def test_default_model_in_models(self):
        assert DEFAULT_MODEL in MODELS

    def test_models_not_empty(self):
        assert len(MODELS) > 0


class TestCLI:
    def test_list_models(self, capsys):
        with pytest.raises(SystemExit, match="0|None") if False else patch("sys.argv", ["stem-split", "--list-models"]):
            from stem_splitter.cli import main
            main()
        captured = capsys.readouterr()
        assert "htdemucs_ft" in captured.out
        assert "htdemucs" in captured.out

    def test_missing_file_exits(self, tmp_path):
        fake_file = tmp_path / "nonexistent.wav"
        with patch("sys.argv", ["stem-split", str(fake_file)]):
            from stem_splitter.cli import main
            with pytest.raises(SystemExit) as exc_info:
                main()
            assert exc_info.value.code == 1

    def test_non_audio_file_exits(self, tmp_path, capsys):
        bogus = tmp_path / "notes.txt"
        bogus.write_text("not audio\n" * 20)
        with patch("sys.argv", ["stem-split", str(bogus)]):
            from stem_splitter.cli import main
            with pytest.raises(SystemExit) as exc_info:
                main()
        assert exc_info.value.code == 1
        assert "could not decode" in capsys.readouterr().err

    def test_help_flag(self):
        result = subprocess.run(
            [sys.executable, "-m", "stem_splitter.cli", "--help"],
            capture_output=True, text=True,
        )
        assert result.returncode == 0
        assert "Split audio into stems" in result.stdout


class TestStemSeparation:
    """Integration test that runs actual model inference.

    Marked slow — skipped by default. Run with: pytest -m slow
    Downloads the model on first run (~80MB).
    Uses CPU to avoid MPS compatibility issues with short test audio.
    """

    @pytest.mark.slow
    def test_full_separation(self, synthetic_wav, tmp_path):
        output_dir = tmp_path / "output"
        with patch("sys.argv", [
            "stem-split", str(synthetic_wav),
            "-o", str(output_dir),
            "-m", "htdemucs",
        ]), patch("stem_splitter.cli.get_device", return_value="cpu"):
            from stem_splitter.cli import main
            main()

        stem_dir = output_dir / synthetic_wav.stem
        assert stem_dir.exists()

        expected_stems = ["drums", "bass", "other", "vocals"]
        for stem in expected_stems:
            assert (stem_dir / f"{stem}.wav").exists()

    @pytest.mark.slow
    def test_mp3_output(self, synthetic_wav, tmp_path):
        output_dir = tmp_path / "output"
        with patch("sys.argv", [
            "stem-split", str(synthetic_wav),
            "-o", str(output_dir),
            "-m", "htdemucs",
            "--mp3",
        ]), patch("stem_splitter.cli.get_device", return_value="cpu"):
            from stem_splitter.cli import main
            main()

        stem_dir = output_dir / synthetic_wav.stem
        for stem in ["drums", "bass", "other", "vocals"]:
            assert (stem_dir / f"{stem}.mp3").exists()

    @pytest.mark.slow
    def test_compressed_input(self, synthetic_wav, tmp_path):
        m4a = tmp_path / "song.m4a"
        subprocess.run(["ffmpeg", "-v", "error", "-i", str(synthetic_wav), "-c:a", "aac",
                        str(m4a)], check=True)
        output_dir = tmp_path / "output"
        with patch("sys.argv", [
            "stem-split", str(m4a),
            "-o", str(output_dir),
            "-m", "htdemucs",
        ]), patch("stem_splitter.cli.get_device", return_value="cpu"):
            from stem_splitter.cli import main
            main()

        for stem in ["drums", "bass", "other", "vocals"]:
            assert (output_dir / "song" / f"{stem}.wav").exists()

    @pytest.mark.slow
    def test_mono_input_works(self, mono_wav, tmp_path):
        output_dir = tmp_path / "output"
        with patch("sys.argv", [
            "stem-split", str(mono_wav),
            "-o", str(output_dir),
            "-m", "htdemucs",
        ]), patch("stem_splitter.cli.get_device", return_value="cpu"):
            from stem_splitter.cli import main
            main()

        stem_dir = output_dir / mono_wav.stem
        assert stem_dir.exists()
        assert (stem_dir / "vocals.wav").exists()
