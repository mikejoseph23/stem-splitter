# stemaudio

The realtime audio shim: one C file over vendored [miniaudio](https://miniaud.io) that owns the device callback, the stem mixer, the gain ramps, the meters and the input monitor. `StemSplitter.Platform`'s `MiniAudioEngine` (`Platform/Audio/`) P/Invokes its flat `sa_*` ABI and implements `IAudioEngine` over it; `MacAudioEngine` is that engine on macOS. Managed code only fills a lock-free ring and reads the taps, so the .NET garbage collector can never cause a dropout. The pattern follows LymeScribe's `lymescribe-audio` shim.

## Files

| File | What it is |
|---|---|
| `miniaudio.h` | miniaudio 0.11.26 (2026-10-31), public domain or MIT-0. Vendored unmodified. |
| `stemaudio.c` | The shim. Its header comment explains the threads, the rings, the generations, the speed and the transpose. |
| `stretch.cpp` | A C face on Signalsmith Stretch for `stemaudio.c` (C++17): create, latencies, prime, process, transpose. |
| `signalsmith/` | Signalsmith Stretch 1.4.0 and the two headers of Signalsmith Linear 0.6.6 it needs (MIT, licences beside them). Vendored unmodified. |
| `build.sh` | Builds `libstemaudio.dylib` into `native/src/StemSplitter.Platform/runtimes/<rid>/native/` (gitignored). `build.sh win-x64` hands over to `build-win.sh`. |
| `build-win.sh` | On a Mac: copies the sources to a Windows machine over SSH, builds `stemaudio.dll` there with `build.ps1`, copies it back into `runtimes/win-x64/native/` (gitignored). |
| `build.ps1` | On Windows: MSVC (`cl`) builds `stemaudio.dll`, the C runtime linked statically. |
| `build-linux.sh` | On a Mac: copies the sources and `build.sh` to a Linux x64 box (default WSL Ubuntu on BEAST), builds `libstemaudio.so` there, copies it back into `runtimes/linux-x64/native/` (gitignored). |
| `resampler-check.c` | Measures sample rate conversion quality (not part of the library or the gate). |

## Building

```bash
native/shim/stemaudio/build.sh            # this machine (osx-arm64 on the Mac Studio), about 2 s
native/shim/stemaudio/build.sh --force    # rebuild even if up to date
```

`clang` and `clang++` only, no admin rights. The script is incremental: it does nothing when the library is newer than its sources, so `native/gate.sh` runs it on every lane for free. The Platform project copies the library for the RID being built next to its assembly, where `DllImport("stemaudio")` finds it; a build with no library still compiles, and the engine then reports `Capability(false, "audio library not built; run native/shim/stemaudio/build.sh")`.

`osx-arm64` and `osx-x64` build on the Mac. **`win-x64`** is built by MSVC on a Windows machine (no cross compiler exists on the Mac, and the Windows SDK headers do not travel): `build.sh win-x64` (or `build-win.sh`) copies the three sources to the build box named by `STEM_WIN_BUILD_HOST` (default BEAST, `michaeljoseph@192.168.50.39`; a folder `STEM_WIN_BUILD_DIR` under that account's home, default `stem-audio-build`), runs `build.ps1` there and fetches `stemaudio.dll`. It needs Visual Studio or the Build Tools with the C++ workload and nothing else; it is incremental the same way. On a Windows machine itself, run `powershell -File build.ps1`. `dotnet publish -r win-x64` then copies the DLL next to the program (`StemAudioRid`).

**`linux-x64`** is built with the C compiler of a Linux x64 machine: on Linux, `build.sh` builds `libstemaudio.so` in place; on a Mac, `build.sh linux-x64` (or `build-linux.sh`) copies `stemaudio.c`, `miniaudio.h` and `build.sh` to `STEM_LINUX_BUILD_HOST` (default BEAST) and builds there inside the WSL distro `STEM_LINUX_BUILD_DISTRO` (default `Ubuntu`; set it empty for a plain Linux host), in the folder `STEM_LINUX_BUILD_DIR` under that account's home (default `stem-audio-build-linux`), then fetches the `.so`. It needs gcc or clang and nothing else: no audio headers (miniaudio `dlopen()`s `libpulse` and `libasound`), no sudo. The build strips the build path and the build id, so the same compiler gives the same bytes; the reference build is WSL Ubuntu 24.04 with gcc 13.3 (it needs glibc 2.34 or later at run time). `dotnet publish -r linux-x64` copies it next to the program.

## Updating miniaudio

1. Replace `miniaudio.h` wholesale with the release's file (`https://raw.githubusercontent.com/mackron/miniaudio/<tag>/miniaudio.h`). Never edit it.
2. Check the release notes for changes to `ma_device_config`, the notification types and `ma_resampling_backend_vtable` (the sinc resampler implements it).
3. Run `build.sh --force`, then `native/gate.sh fast` and `native/gate.sh hardware`.
4. Update the version here and in the plan's Sources.

## File decoding

`sa_decode_*` reads a song file to float32 for the app's built-in decoder: ExtAudioFile (AudioToolbox) on macOS, Media Foundation's source reader on Windows (loaded with `LoadLibrary` so the DLL still loads on N editions without it; links `ole32.lib` and `uuid.lib`), and miniaudio's decoders on Linux (WAV, FLAC and MP3 only; `MA_NO_DECODING` is no longer defined there). Windows returns the encoder's priming and padding untrimmed; the managed side trims it (`GaplessInfo`).

## ABI

`sa_abi_version()` must equal `StemAudioNative.AbiVersion` in `Platform/Audio/StemAudioNative.cs`; bump both together whenever a function signature, a constant or a record changes. It is 5 since M4A encoding for stem export (`sa_encode_available`, `sa_encode_m4a_open`, `sa_encode_write`, `sa_encode_finish` and `sa_encode_discard` are new: AudioToolbox's AAC encoder on macOS, Media Foundation's on Windows, none on Linux, where `sa_encode_available` returns 0). 4 was file decoding (`sa_decode_available`, `sa_decode_open`, `sa_decode_read`, `sa_decode_close` and `sa_decode_tags` are new; `sa_decode_open` returns the file's own rate and 1 or 2 channels, the caller resamples). 3 was the transpose control (`sa_set_transpose` is new). 2 was the speed control (`sa_get_clock` gained `held` and `speed`; `sa_set_speed`, `sa_has_stretch` and `sa_set_unstretched_stem` are new). The managed side also checks `sa_stats_size()` (184 bytes: 8 doubles, then 15 int64s) and `sa_device_rec_size()` (520 bytes: `char id[256]; char name[256]; int32 is_default; int32 reserved;`), and refuses a library that differs with `Capability(false, "audio library is out of date; ...")` rather than reading records at the wrong offsets.

## How it works

- **Stem ring.** One single-producer single-consumer ring of interleaved frames (`stems * 2` floats each, 2 s by default), so stems can never drift apart. `sa_write` is the producer, the device callback the consumer.
- **The mix, per frame:** each stem times its ramped gain, summed to stereo; plus the monitor input times its ramped gain; times the ramped master gain. Ramps are linear over 662 frames (15 ms) from wherever the gain is when a new target arrives. Stem meters are post-fader, pre-master; the master meter is post-master and includes the monitor. The record tap gets exactly what goes to the device.
- **Realtime rules.** The callback uses atomics only: no lock, no allocation, no system call. Every buffer, including the resampler's, is allocated when a device is opened.
- **Generations.** `sa_flush` records the ring's write index and publishes the new generation; the callback skips everything before that index before it plays another frame. Stale audio is never played after a seek, and the clock reports 0 frames of the new generation the moment `Flush` returns. With no device running the flush is applied at once.
- **Clock.** Frames actually taken from the ring, the generation being played, and the underrun count, published with a seqlock so the three always agree; plus the device's output latency. On Core Audio the latency is the device's own report (`kAudioDevicePropertyLatency` + safety offset + stream latency + buffer size) plus the resampler's delay.
- **Underruns** count episodes: the ring running dry while a generation is playing counts once however long it lasts, and silence before anything of a generation has been queued is not counted. `AudioEngineStats.UnderrunFrames` has the silent frames.
- **Input, same device:** one duplex miniaudio device; the input arrives in the output callback and feeds the monitor directly.
- **Input, different devices:** a second capture device writes a monitor ring. The output callback reads it through a fractional (linearly interpolated) reader whose rate follows a PI controller on the ring's fill level, smoothed over 1 s (natural frequency 0.1 rad/s, critically damped, rate limited to 1 %). The fill target is at least 20 ms and grows to 1.5 times both devices' callback sizes. The controller's integral is the measured drift (`AudioEngineStats.DriftPpm`). Offline, 500 ppm and -300 ppm of drift are absorbed with no underrun, no overrun and the estimate within 25 ppm (`InputAndDeviceTests`).
- **Taps.** The raw input tap and the post-master record tap are separate stereo 44.1 kHz rings (4 s each) read by managed threads. `ResetTaps()` drops what they hold; a reader that falls behind loses the newest frames and they are counted.
- **Devices.** Ids are the backend's stable id strings (the device UID on Core Audio). Opening with no output id follows the system default, including when it changes (miniaudio reroutes; counted in `Reroutes`). A device that disappears (a stop nobody asked for, or `kAudioDevicePropertyDeviceIsAlive` going false) puts the engine in `Lost`: `Status` says so, `Output` becomes `Capability(false, "The audio device was disconnected. Choose another output device.")` and `Start` throws with that sentence. A separate input device that disappears only sets `AudioEngineStats.InputLost`: the monitor and the input tap go quiet and the output keeps playing.

## Speed (time stretch)

`sa_set_speed(e, speed)` (0.25 to 2; the player allows 0.5 to 1.25) plays the stem mix slower or faster without changing its pitch.

- **Engine.** [Signalsmith Stretch](https://github.com/Signalsmith-Audio/signalsmith-stretch) (MIT), the licence-safe choice: SoundTouch (LGPL) and Rubber Band (GPL) are ruled out. Default preset (120 ms blocks, 30 ms interval) with split computation, so each block's work is spread over the callbacks of one interval rather than landing in one.
- **Where.** In the device callback, on the summed stereo mix after the stem faders and before the monitor input and the master: one stretcher whatever the stem count, faders and mutes still act at once, the monitor is never delayed, and the meters stay post-fader. It allocates nothing while processing. The transpose uses the same instance (see Transpose below).
- **Speed 1 is a bypass**, bit for bit the old mix. Entering or leaving the stretcher fades out and in over 128 frames (3 ms); a change between two other speeds only changes the ratio. Entering primes the stretcher with `outputSeek` on the frames about to play, so its output starts exactly there; leaving rewinds the stem ring by what the stretcher held, so nothing is skipped. The ring keeps 16384 played frames behind its read index for that (`SA_HISTORY`; the ring is allocated that much larger, so the queue the feeder sees is unchanged).
- **Clock.** `sa_get_clock` still counts stem frames taken from the ring, and also returns `held` (frames taken that the stretcher has not played: its input latency plus its output side, which follows a change of speed over its own length rather than jumping) and the speed. The frame being heard is `frames - held - latency * 44100 * speed` (`PlaybackSpeed.Heard` in Core). At the end of a track the ring runs dry and silence pushes the held audio out; `held` falls to 0 and the player ends the track then. A flush (seek) resets the stretcher and primes it on the new generation.
- **One stem left out** (`sa_set_unstretched_stem`, set while closed; the count-in's clicks). While stretching it is not summed into the stretcher; it is read from the ring at the frame being heard (`taken - held`), interpolated, and added after the stretcher, so it is neither smeared nor delayed and stays in step with the music. Its frames still pass at the speed, so the producer writes it compressed by the speed to have it heard in output time. At speed 1 it is mixed like any stem.
- **Cost** (Mac Studio M3 Ultra, offline, 4 stems): about 0.7 % of one core at any speed other than 1, worst 10 ms callback 0.7 ms; 0.03 % at 1. `SpeedRenderTests` check that a stretched 440 Hz tone stays within 1 Hz and 1.5 dB at 50, 75 and 125 %, that the source heard is the output length times the speed, and that the heard position never jumps through changes of speed.

## Transpose (pitch shift)

`sa_set_transpose(e, semitones)` (-24 to 24; the player allows -6 to +6 in whole semitones) shifts the pitch of the stem mix without changing its speed, on the same stretcher and at any speed.

- **When the stretcher runs.** Whenever the speed is not 1 or the transpose is not 0; only both at rest bypass it. So at speed 1 a transpose enters and leaves the stretcher exactly as a change of speed does: the same 3 ms fades, the same priming with `outputSeek` on the frames about to play, the same rewind by what it held on the way out. The clock then reports what the stretcher holds at speed 1, and the heard frame (`frames - held - latency * 44100 * speed`) stays continuous.
- **Changes.** A change between two transposes while stretching (or a change of speed while transposed) only changes the stretcher's settings: the new transpose takes effect from its next block (`setTransposeSemitones` allocates nothing, so it is set on the audio thread). The target is set before priming, so the pre-roll is already at the new pitch.
- **Not transposed.** The unstretched stem (the count-in's clicks) is added after the stretcher, so it keeps its pitch.
- **Quality.** Plain frequency scaling with no tonality limit or formant correction: a true transpose of the whole mix, so voices change character at large shifts as they would on any pitch shifter. `TransposeRenderTests` check that a 440 Hz tone peaks within one DFT bin (2.7 Hz) of `440 * 2^(n/12)` for -6, -1, +2 and +6 at speed 1 and for -1 and +3 at 75 %, that the source heard is the output length times the speed, and that the heard frame never jumps as a transpose engages and leaves at speed 1. `SpeedRenderTests` check that the clicks keep their pitch and timing while transposed.

## Sample rate conversion on Core Audio

**Finding.** On macOS desktop, miniaudio does not let Core Audio convert the rate: it fixes the Audio Unit's stream format at the device's own nominal rate (changing the device's rate system-wide only if `coreaudio.allowNominalSampleRateChange` is set, which it is not here), and converts 44.1 kHz to that rate itself in its data converter. Its stock converter is a linear interpolator followed by an optional low-pass. The Mac Studio's speakers run at 48 kHz, so this conversion is always active here.

**Measured** with `resampler-check.c`, 44.1 to 48 kHz, full-scale sine, residual = everything that is not the tone:

| Tone | Linear, low-pass order 4 (miniaudio default) | Linear, order 8 | Sinc (stemaudio) |
|---|---|---|---|
| 1 kHz | -0.01 dB, residual -62 dB | same | 0.00 dB, -116 dB |
| 5 kHz | -0.37 dB, -34 dB | same | 0.00 dB, -116 dB |
| 10 kHz | -1.49 dB, -20 dB | same | 0.00 dB, -109 dB |
| 15 kHz | -3.44 dB, -11 dB | same | 0.00 dB, -103 dB |
| 20 kHz | -6.35 dB, -17 dB | same | 0.00 dB, -91 dB |

Raising the low-pass order changes nothing measurable: the loss is the linear interpolation itself (a sinc-squared droop, and images that alias back into the audible band), which a filter after it cannot undo.

**Choice.** Neither of the two options the plan offered is good enough on its own: raising the filter order does not help, and opening the device at its own rate still needs something to convert. So the devices use a windowed-sinc resampler (`stemaudio.c`, Kaiser window with beta 8.96, 32 zero crossings each side, cutoff at half the lower rate), plugged in through miniaudio's own custom resampler vtable so `miniaudio.h` stays unmodified. It applies to output (44.1 kHz to the device) and to input (device to 44.1 kHz), costs about 64 multiply-adds per channel per output frame, adds 32 input frames (0.7 ms) of delay that is included in the reported latency, and is allocation-free on the audio thread. Content between 20 and 22 kHz images into 22 to 24 kHz, inside the transition band, where it is only partly removed; that is inaudible, and at 48 kHz output it stays above 22 kHz. `ResamplerTests` keep the gain within 0.01 dB and the residual below -85 dB.

## Measured on the Mac Studio (hardware lane, 2026-12-01)

Default output "Mac Studio Speakers", Core Audio, device at 48 kHz with a 480-frame (10 ms) period. Callbacks asked for 441 frames at 44.1 kHz (473 on the first, while the resampler filled). Reported output latency 17.3 ms (device latency, safety offset, buffer and the resampler's 0.7 ms). 60 s of four quiet stems played with zero underruns while a managed thread allocated about 15 million objects (a churning 64 MB live set) and forced 147 blocking compacting gen-2 collections (longest 7 ms), on a machine with a load average of 326 from parallel builds; repeated with the same result. The test writes its numbers to `native/artifacts/gate/audio-hardware.json`.

The callback is immune to the collector, but the feeder that fills the ring is managed code: a pause longer than the feeder's lead (one second in the test, about one second in the player) still runs the ring dry. An earlier version of the test kept a 640 MB live set and, under the same load, hit single pauses of several seconds and two underrun episodes while the callback kept running and played silence, as designed.

## Windows (WASAPI)

The same C file and the same `MiniAudioEngine`; `WindowsAudioEngine` is that engine on miniaudio's WASAPI backend. What differs:

- **Ids.** A WASAPI endpoint id is a UTF-16 string (`{0.0.0.00000000}.{guid}`); `id_to_string` converts it to UTF-8, so ids are readable and stable. Output ids start `{0.0.0.`, input ids `{0.0.1.`.
- **Rate conversion.** `wasapi.noAutoConvertSRC` is set, so Windows does not convert 44.1 kHz to the mix rate (`AUTOCONVERTPCM`); the windowed-sinc resampler does, as on the Mac, and miniaudio can use low-latency shared mode (`IAudioClient3`), which `AUTOCONVERTPCM` disables.
- **Thread priority.** `wasapi.usage = pro_audio` asks MMCSS to schedule the callback thread as pro audio, so a CPU bound worker (the model) does not starve it.
- **Device loss.** miniaudio reports a pinned device that went away as a stop nobody asked for, which the engine turns into `Lost`, as on the Mac. A device left at the system default is followed (a reroute, counted in `Reroutes`). Both paths are covered offline by `InputAndDeviceTests`; unplugging a device is not part of the hardware lane, because BEAST's endpoints are not ours to remove.
- **Latency** is the period times the period count plus the resampler's delay (there is no per-device query like Core Audio's).
- **Build.** See Building. The DLL has the C runtime linked in (`/MT`) and depends only on system DLLs.

**Measured on BEAST (hardware lane, 2026-12-03).** Default output "Realtek Digital Output (Realtek USB Audio)", WASAPI shared mode, device at 48 kHz with a 480 frame (10 ms) period, callbacks of 441 or 473 frames at 44.1 kHz, reported output latency 30.7 ms. Silent (master gain 0 from the first frame; the meter reads 0 throughout). `DeviceHardwareTests`: 60 s of four stems, 0 underruns with a managed thread allocating 15 million objects and 153 forced compacting gen-2 collections (longest 17.5 ms). `PlayWhileSeparatingHardwareTests`: a 210 s synthetic song through the real `StemPlayer`, library and job manager, playing from its first chunk (4 s after Play) while a model standing in for the real one held a core busy at four times realtime (the last of 21 chunks was ready 121 s in): 0 underruns before the last second (one at the end of the track, which the player does not count), device clock drift -6 ppm against the system clock, the feeder's queue never below 43,000 frames (1 s). The numbers are in `audio-play-while-separating.json` (`STEM_REPORT_DIR`).

**Gain at start.** Gains set while the device is stopped (a fader at the bottom stop, a muted stem, set before the first play) now take effect from the first frame: `sa_start` snaps the ramps to their targets when no callback is running. Before, the callback ramped to them from unity over 15 ms and that 15 ms was heard.

## Linux (PulseAudio, PipeWire, ALSA)

The same C file and the same `MiniAudioEngine`; `LinuxAudioEngine` is that engine on miniaudio's PulseAudio backend, which PipeWire also serves (`pipewire-pulse`), with ALSA as the fallback. What differs:

- **Ids** are PulseAudio's sink and source names (`alsa_output.pci-….analog-stereo`). A sink's monitor source, `<sink>.monitor` ("Monitor of …"), is listed as an input device; that is how `LinuxCaptureProvider` captures the system's sound.
- **Names.** The client is "Stem Splitter" and its streams "Stem Splitter" and "Stem Splitter input", so the system's volume mixer shows them by name.
- **Latency** is the period times the period count plus the resampler's delay, as on Windows.
- **Build.** See Building.

## Smoke check after a change

1. `native/gate.sh fast`: the offline mix tests (`MixerRenderTests`, `InputAndDeviceTests`, `ResamplerTests`, `SpeedRenderTests`, `TransposeRenderTests`) run the callback's own code through `sa_test_render`, `sa_test_push_input` and `sa_test_resample`.
2. `native/gate.sh hardware`: enumeration, start and stop, and the 60 s playback. Tones are -30 dBFS or lower. On Windows publish the test host (`native/dotnet.sh publish native/tests/StemSplitter.Platform.Tests -r win-x64 --self-contained`) and run its exe there with `-trait "Lane=Hardware"`; the tests are silent on Windows (`STEM_SILENT_AUDIO=1` makes them silent on a Mac).
3. Input and monitoring on a real device need the microphone permission, which belongs to the app bundle; they are exercised through the bundle in M15, M18 and M20, never from a test process in a terminal.
