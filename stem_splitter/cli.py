import argparse
import sys
from pathlib import Path

import torch
import torchaudio
from demucs.apply import apply_model
from demucs.pretrained import get_model
from demucs.audio import save_audio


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


def main():
    parser = argparse.ArgumentParser(
        description="Split audio into stems using Demucs"
    )
    parser.add_argument("input", type=Path, help="Input audio file")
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
    wav, sr = torchaudio.load(str(args.input))

    # Resample if needed
    if sr != model.samplerate:
        print(f"  Resampling {sr} -> {model.samplerate} Hz")
        wav = torchaudio.functional.resample(wav, sr, model.samplerate)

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
        save_audio(stem_audio, str(out_path), samplerate=model.samplerate)
        print(f"  Saved: {out_path}")

    print(f"\nDone! Stems saved to {stem_dir}/")


if __name__ == "__main__":
    main()
