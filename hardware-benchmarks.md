# Hardware Benchmarks

What `stem-splitter bench` measured on real machines. **Only the Mac Studio below has been measured. No other hardware has been run**, so nothing here says what any other Mac, PC or laptop can do, and no hardware requirement should be published from it. To add a row, run `stem-splitter bench` on the machine (see the end of this file) and copy the numbers in.

## Results

| Machine | OS | Engine | Model | Load | Cold 10 s chunk | Warm 10 s chunk | Speed (60 s synthetic clip) | Window p50 / p99 | Peak memory | Tier | Measured |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Mac Studio, Apple M3 Ultra, 32 cores, 512 GB | macOS 27.2.1 | `coreml` (native) | `htdemucs` | 0.37 s | 0.19 s | 0.17 s | 42.3x to 42.5x | 0.081 / 0.082 s | 735 to 957 MB | GPU | 2026-12-02 |

Three consecutive default runs (`bench`, no options), Release build, on temporary library and data roots with the native model installed from the slow-lane fixture. The machine was not idle: its load average was about 7 throughout (other work running on the Mac), so the speed is a floor and not a best case. Earlier figures on this machine are higher because they were taken on other clips or under other conditions: 68x to 69x for the engine alone on a whole real track (`native-benchmark-results.md`, M6), and about 33x to 35x end to end with decode and storage (M8).

Every figure above is a measurement of that one machine. The tier rule (GPU tier needs at least 3x realtime and a warm 10 s chunk in 3 s or less) classified it as GPU with a very wide margin; it says nothing about where other machines fall.

## How to add a row

```text
stem-splitter models install htdemucs     # once, if the model is not installed
stem-splitter bench                       # prints the table and writes a JSON report to the data folder's bench folder
stem-splitter bench --json -o report.json # the same, machine readable
```

Run it with the machine otherwise idle and note its load. Keep the JSON report next to the row if it is worth keeping; the report records the CPU, core count, memory, OS, engine and the per-run chunk times.

## Not measured

- Any Mac other than the Mac Studio M3 Ultra, including every non-Pro and non-Max chip.
- The CPU-only tier on any machine (live capture is refused there by design; the file player splits first and then plays).
- Windows and Linux (no native engine for them yet; the ONNX Runtime CPU route measured 12x in the engine spike, on this Mac, not on other hardware).
