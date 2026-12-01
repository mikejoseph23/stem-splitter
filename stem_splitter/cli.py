import argparse
import sys
from pathlib import Path

from stem_splitter.audio import AudioError, decode, encode_mp3, encode_wav
from stem_splitter.engine import SAMPLERATE, get_device

__all__ = ["DEFAULT_MODEL", "MODELS", "get_device", "main"]

MODELS = {
    "htdemucs_ft": "Fine-tuned Hybrid Transformer (best quality, slower)",
    "htdemucs": "Hybrid Transformer (good quality, faster)",
    "htdemucs_6s": "6-stem variant (adds piano + guitar stems)",
    "mdx_extra": "MDX-Net (good alternative)",
}

DEFAULT_MODEL = "htdemucs_ft"

#: Random-shift passes for the CLI's whole-file run. 1 is the Demucs library
#: default the CLI has always used; the player uses 0 for speed.
CLI_SHIFTS = 1


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Split audio into stems using Demucs"
    )
    parser.add_argument("input", type=Path, nargs="?",
                        help="Input audio file (any format ffmpeg can read)")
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
    return parser


def main(argv: list[str] | None = None) -> None:
    parser = build_parser()
    args = parser.parse_args(argv)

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

    try:
        wav = decode(args.input)
    except AudioError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        sys.exit(1)

    # Imported here so --help, --list-models and bad input never load torch.
    from stem_splitter.engine import DemucsSeparator

    device = get_device()
    print(f"Device: {device}")
    print(f"Model: {args.model}")
    print(f"Input: {args.input}")
    print(f"Output: {args.output_dir}/")
    print()

    print("Loading model...")
    separator = DemucsSeparator(args.model, device=device, warmup=False)

    print(f"Separating stems from: {args.input.name}")
    track = separator.prepare(wav)
    stems = separator.separate_whole(track, progress=True, shifts=CLI_SHIFTS)

    # Output directory named after the input file
    stem_dir = args.output_dir / args.input.stem
    stem_dir.mkdir(parents=True, exist_ok=True)

    ext = "mp3" if args.mp3 else "wav"
    encode = encode_mp3 if args.mp3 else encode_wav
    for i, stem_name in enumerate(separator.sources):
        out_path = stem_dir / f"{stem_name}.{ext}"
        encode(out_path, stems[i], SAMPLERATE)
        print(f"  Saved: {out_path}")

    print(f"\nDone! Stems saved to {stem_dir}/")


if __name__ == "__main__":
    main()
