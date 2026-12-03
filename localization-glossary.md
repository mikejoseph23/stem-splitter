# Localization glossary

Read in full before drafting. The `localize` skill parses two parts of this file: the **Never translated** table (first column) and each **Terms (<locale>)** section's tables (columns English, translation, notes). Everything else is guidance for the translator.

Drafts are marked needs review until a native speaker approves them through the review CSV.

## Never translated

First-party names stay as written in every language; inflect around them, never change them.

| Term | What it is (for translators; never shown in the UI) |
| --- | --- |
| Stem Splitter | The product name. |
| Interapp Development, Inc. | The publisher's company name, as Windows shows it on the installer. |
| Alexandre Défossez | The author of Demucs, quoted in the model setup. |

Also kept as-is: Demucs, htdemucs, Meta, Core ML, ONNX Runtime, ONNX, DirectML, MCP, ffmpeg, ffprobe, libmp3lame, Python, macOS, Mac, Windows, Linux, Ubuntu, Debian, Fedora, Apple Silicon, Intel, AppImage, MSI, GitHub, Homebrew, Sparkle, PulseAudio, PipeWire, MIT, SHA-256, Ed25519, base64, JSON, PATH, STEM_TIER, WinVerifyTrust, MP3, WAV, FLAC, M4A, AIFF, OGG.

Not on this list on purpose, because the platform translates them: Finder (访达 in Chinese), File Explorer, System Settings and every setting, menu and button name of macOS or Windows (use the name the system shows in the language; each Terms section lists them), key names (Space, Esc, Shift), and units (MB and GB are Mo and Go in French).

A term must stand as its own word: write "the server of Meta" in a language that would otherwise fuse an ending onto it (German `Metas` is refused; `Meta-Server` and `Server von Meta` pass).

## Register and style

- Tone matches the source: short, plain, friendly. Do not lengthen it.
- Formal address (vous, Sie, usted) unless a language section says otherwise.
- Sentence case for buttons, menus and headings in languages that use it.
- Placeholders are never altered; with two or more, use positional forms where the format has them.
- Ellipsis is the single character `…`, never three dots.
- Code stays code: text in backticks, option names (`--force`), file names, keys and URLs are copied unchanged.
- A developer's note on a string (its comment) outranks this file for that string.
- Space limits in a comment ("about 8 characters") are real: the label sits in a fixed-width control. Count the characters; a CJK character is about two Latin ones wide.
- English says both "split" and "separate" for the same thing; each language uses one verb for both (see its Terms).
- Fragments: some keys are pieces inserted into other sentences (their comments say so: `Model.ServerName.*`, `Model.Size.*`, `Platform.*`, `Capture.MicrophoneSettings.*`, `Capture.Linux.SystemName`, the `Model.Manifest.*` reasons). The app re-inserts the translated piece into the translated sentence, so write the piece and the sentences around it so every combination is grammatical (the Terms sections say how for each language).
- A sentence that names a button, switch or menu item of the app uses that control's translation, word for word (the Terms tables list them).
- Technical text handed over from the system or a tool (`{0}` described as "the system's error message", "a technical message") stays where the source puts it; do not build grammar that depends on it.

## Typography

Machine-checked rules live in the skill's `typography.json` (fr, de, ja, zh-Hans and more); a repo adds or replaces a language's rules under `typography` in `localization.json`. Note any house exceptions here.

## Terms (fr)

French. Fill this before drafting so every batch uses the same words.

| English | French | Notes |
| --- | --- | --- |
| <term> | <translation> | <gender, platform wording, why> |

Typography and register: vous; « guillemets » with a narrow no-break space (U+202F) inside them and before ; : ! ?; sentence case (only the first word capitalised).

## Terms (de)

German. Fill this before drafting so every batch uses the same words.

| English | German | Notes |
| --- | --- | --- |
| <term> | <translation> | <gender, platform wording, why> |

Typography and register: Sie; „Anführungszeichen“; no space before punctuation; a spaced en dash, never an em dash.

## Terms (es)

Spanish. Fill this before drafting so every batch uses the same words.

| English | Spanish | Notes |
| --- | --- | --- |
| <term> | <translation> | <gender, platform wording, why> |

Typography and register: tú or usted: <decide once for the product>; opening ¿ and ¡; « » or “ ” quotes; sentence case.

## Terms (ja)

Japanese. Fill this before drafting so every batch uses the same words.

| English | Japanese | Notes |
| --- | --- | --- |
| <term> | <translation> | <gender, platform wording, why> |

Typography and register: です・ます polite form, no honorific excess; full-width punctuation 、。！？： and 「 」 quotes; katakana for established loanwords; no trailing 。 on buttons, menus and labels.

## Terms (zh-Hans)

Chinese (Simplified). Fill this before drafting so every batch uses the same words.

| English | Chinese (Simplified) | Notes |
| --- | --- | --- |
| <term> | <translation> | <gender, platform wording, why> |

Typography and register: 您 or 你: <decide once>; full-width punctuation ，。！？： and “ ” quotes; no 。 on buttons and labels; a space between Chinese and Latin words or numbers: <decide once>.
