# stemmodel-mac

The native engine's library: a small C ABI over Core ML and Accelerate, written in Swift. `StemSplitter.Engine.Native` (`CoreMLInterop.cs`) P/Invokes it. It is the production form of the engine spike's route 3 (`native/spikes/engine/coreml-shim/`); `docs/native-engine-spike.md` has the measurements and the reasons.

## What it does

| Function | What it is |
|---|---|
| `scm_abi_version` | The ABI number (3). The C# side refuses a library that does not match, with the command to rebuild it. |
| `scm_compile` | Compiles the `.mlpackage` into an `.mlmodelc` (the engine caches it under `<data>/models/<id>/cache/<tree-hash>/`). |
| `scm_load`, `scm_free` | Loads a compiled model with the given compute units (`CPUAndGPU` in production) and checks its four tensors' names and shapes. |
| `scm_predict` | One window: `mix` and `spec` in (read in place), `spec_out` and `wave_out` copied out. Runs in its own autorelease pool, because .NET threads have none. |
| `scm_spectral_create`, `scm_spectral_free` | Tables and buffers for HTDemucs' spectrogram at one window length. |
| `scm_spec`, `scm_ispec` | `_spec` and `_ispec` on vDSP's double-precision DFT, the same arithmetic as the portable `DemucsSpectral` in `StemSplitter.Core/Dsp/`; `scm_ispec` also adds the network's time branch, so the stems come out in one pass. |

Errors come back as one readable sentence in a caller buffer.

## Building

```bash
native/shim/stemmodel-mac/build.sh          # incremental, about 1 s for a full build
native/shim/stemmodel-mac/build.sh --force  # rebuild anyway
```

`swiftc` from the Xcode command line tools, no admin rights. The library goes to `build/osx-arm64/libstemmodel.dylib` (gitignored); `StemSplitter.Engine.Native` copies it next to its assembly. On Linux, Windows or an Intel Mac the script prints why it skipped and exits 0; the engine then reports `Capability(false, reason)` and the app runs the Python engine.

The model is a macOS 15 ML Program, so the library targets macOS 15 on Apple Silicon. A built binary is never committed.
