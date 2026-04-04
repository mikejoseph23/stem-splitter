import argparse
import sys
from pathlib import Path

import numpy as np
import torch
from scipy.io import wavfile
from demucs.apply import apply_model
from demucs.pretrained import get_model


MODELS = {
    "htdemucs_ft": "Fine-tuned Hybrid Transformer (best quality, slower)",
    "htdemucs": "Hybrid Transformer (good quality, faster)",
    "htdemucs_6s": "6-stem variant (adds piano + guitar stems)",
    "mdx_extra": "MDX-Net (good alternative)",
}

DEFAULT_MODEL = "htdemucs_ft"


def get_device() -> str:
    if torch.backends.mps.is_available():
        return "mps"
    if torch.cuda.is_available():
        return "cuda"
    return "cpu"


def load_audio(path: Path) -> tuple[torch.Tensor, int]:
    """Load audio file and return (channels, samples) tensor + sample rate."""
    sr, data = wavfile.read(str(path))

    # Convert to float32 in [-1, 1]
    if data.dtype == np.int16:
        data = data.astype(np.float32) / 32768.0
    elif data.dtype == np.int32:
        data = data.astype(np.float32) / 2147483648.0
    elif data.dtype == np.float64:
        data = data.astype(np.float32)

    wav = torch.from_numpy(data)

    # Ensure shape is (channels, samples)
    if wav.ndim == 1:
        wav = wav.unsqueeze(0)  # mono -> (1, samples)
    else:
        wav = wav.T  # (samples, channels) -> (channels, samples)

    return wav, sr


def save_audio(wav: torch.Tensor, path: str, samplerate: int):
    """Save audio tensor to WAV or MP3. wav shape: (channels, samples)."""
    if path.endswith(".mp3"):
        import lameenc
        encoder = lameenc.Encoder()
        encoder.set_bit_rate(320)
        encoder.set_in_sample_rate(samplerate)
        encoder.set_channels(wav.shape[0])
        encoder.set_quality(2)
        # lameenc expects interleaved int16
        pcm = (wav.T.clamp(-1, 1).numpy() * 32767).astype(np.int16)
        mp3_data = encoder.encode(pcm.tobytes())
        mp3_data += encoder.flush()
        with open(path, "wb") as f:
            f.write(mp3_data)
    else:
        # WAV via scipy
        pcm = wav.T.numpy()  # (samples, channels)
        wavfile.write(path, samplerate, pcm)


def resample(wav: torch.Tensor, orig_sr: int, target_sr: int) -> torch.Tensor:
    """Simple linear interpolation resample."""
    if orig_sr == target_sr:
        return wav
    ratio = target_sr / orig_sr
    length = int(wav.shape[1] * ratio)
    return torch.nn.functional.interpolate(
        wav.unsqueeze(0), size=length, mode="linear", align_corners=False
    ).squeeze(0)


def main():
    parser = argparse.ArgumentParser(
        description="Split audio into stems using Demucs"
    )
    parser.add_argument("input", type=Path, nargs="?", help="Input audio file")
    parser.add_argument(
        "-o", "--output-dir",
        type=Path,
        default=Path("output"),
        help="Output directory (default: output/)",
    )
    parser.add_argument(
        "-m", "--model",
        default=DEFAULT_MODEL,
        choices=list(MODELS.keys()),
        help=f"Model to use (default: {DEFAULT_MODEL})",
    )
    parser.add_argument(
        "--list-models",
        action="store_true",
        help="List available models and exit",
    )
    parser.add_argument(
        "--mp3",
        action="store_true",
        help="Output MP3 instead of WAV",
    )

    args = parser.parse_args()

    if args.list_models:
        print("Available models:\n")
        for name, desc in MODELS.items():
            marker = " (default)" if name == DEFAULT_MODEL else ""
            print(f"  {name}{marker}\n    {desc}")
        return

    if args.input is None:
        parser.error("the following arguments are required: input")

    if not args.input.exists():
        print(f"Error: file not found: {args.input}", file=sys.stderr)
        sys.exit(1)

    device = get_device()
    print(f"Device: {device}")
    print(f"Model: {args.model}")
    print(f"Input: {args.input}")
    print(f"Output: {args.output_dir}/")
    print()

    print("Loading model...")
    model = get_model(name=args.model)
    model.to(device)

    print(f"Separating stems from: {args.input.name}")
    wav, sr = load_audio(args.input)

    # Resample if needed
    if sr != model.samplerate:
        print(f"  Resampling {sr} -> {model.samplerate} Hz")
        wav = resample(wav, sr, model.samplerate)

    # Ensure stereo
    if wav.shape[0] == 1:
        wav = wav.repeat(2, 1)
    elif wav.shape[0] > 2:
        wav = wav[:2]

    # Add batch dimension and move to device
    ref = wav.mean(0)
    wav = (wav - ref.mean()) / ref.std()
    mix = wav.unsqueeze(0).to(device)

    with torch.no_grad():
        sources = apply_model(model, mix, device=device, progress=True)

    # sources shape: (batch, num_sources, channels, length)
    sources = sources[0]  # remove batch dim
    sources = sources * ref.std() + ref.mean()

    # Create output directory named after the input file
    stem_dir = args.output_dir / args.input.stem
    stem_dir.mkdir(parents=True, exist_ok=True)

    ext = "mp3" if args.mp3 else "wav"
    for i, stem_name in enumerate(model.sources):
        out_path = stem_dir / f"{stem_name}.{ext}"
        stem_audio = sources[i].cpu()
        save_audio(stem_audio, str(out_path), model.samplerate)
        print(f"  Saved: {out_path}")

    print(f"\nDone! Stems saved to {stem_dir}/")


if __name__ == "__main__":
    main()
