# stemcapture-win

`stemcapturewin.dll`: app and whole-system capture on Windows through WASAPI process loopback (Windows 10 version 2004, build 19041, or later). The C# side is `src/StemSplitter.Platform/Windows/Capture/` (`WindowsCaptureNative.cs` holds the P/Invoke surface and the ABI number).

## Build

From the Mac, on a Windows box with MSVC (BEAST by default, nothing installed there):

```bash
native/shim/stemcapture-win/build-win.sh          # STEM_WIN_BUILD_HOST, STEM_WIN_BUILD_DIR as for stemaudio
```

The DLL lands in `native/src/StemSplitter.Platform/runtimes/win-x64/native/` (gitignored; built binaries are never committed) and `capctl.exe`, a probe, in `native/artifacts/stemcapture-win/`. On Windows itself run `build.ps1`.

## Why not miniaudio

miniaudio 0.11.26 activates process loopback through `IMMDevice::Activate`, which Windows 11 refuses with `E_INVALIDARG`; it has to be `ActivateAudioInterfaceAsync("VAD\\Process_Loopback")` with an agile completion handler. Its plain loopback also delivered the device rate (48 kHz) when 44.1 kHz was asked for. This shim asks for 44.1 kHz float stereo with `AUTOCONVERTPCM`, so the capture needs no resampler.

## ABI (version 1)

- `scw_open(pid, exclude, ring_seconds, err, errcap)`: include mode captures the process and its children; exclude mode captures everything else (the whole system minus Stem Splitter's own tree).
- `scw_start`, `scw_stop`, `scw_close`, `scw_read` (non-blocking, from an SPSC ring), `scw_get_stats`, `scw_poll_events` (`STOPPED` when the client dies, `DISCONTINUITY`).
- `scw_set_gain(c, gain, settle_ms)`: multiplies every sample (clamped to full scale) and writes silence for `settle_ms`.
- `scw_list_sessions`, `scw_app_volume(pid, set, &previous)`, `scw_set_app_mute`: the audio sessions on active output devices and their Volume Mixer level.
- `scw_stats` is 64 bytes, `scw_session` 16; `WindowsCaptureNative` refuses a DLL whose version or sizes differ.

## Measured on BEAST (Windows 11 build 26300)

- An app's tone at -70 dBFS arrives at 44,100 frames/s at the same level; capturing a parent captures its children.
- A pid that has exited still opens and delivers zeros, so quitting is noticed from the process list, not the capture.
- Loopback hears an app after its Volume Mixer level: muting it silences the capture, and a level of 0.01 or 0.001 scales the capture by exactly that. So "mute the source" is done by turning it down to 0.001 (-60 dB) and the capture up by 1000 (`SessionDucker`), with the original level kept in `capture-volumes.json` in the data folder until it is put back.

## Smoke check

`native/build/windows-seams-lane.sh beast --hardware`: app capture (level, turned down and back), whole-system capture, an input device, recording. `capctl.exe sessions | capture <pid> <s> | system <s> | ducktest <pid> <s> <level>` on the Windows box for a quick look.
