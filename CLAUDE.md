# CLAUDE.md

## Project Overview

Audio stem splitter app using Demucs (Meta) for music source separation.
Runs locally on Mac Studio M3 Ultra with MPS (Metal) acceleration.

## Tech Stack

- Python 3.11+
- Demucs for stem separation
- PyTorch with MPS backend (Apple Silicon)

## Commands

- Install: `pip install -e .`
- Run: `stem-split <input_file> [--output-dir output/] [--model htdemucs_ft]`

## Markdown Formatting Guidelines

- Always add a blank line after headings
- Escape dollar signs with backslash (`\$`) to prevent LaTeX math rendering
- Add blank lines before and after lists and code blocks
