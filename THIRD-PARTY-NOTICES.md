# Third-Party Notices

The native solution (`native/`) uses the packages below. Only permissive licenses are allowed (MIT, BSD, Apache-2.0, zlib, public domain); no GPL or LGPL code is linked or bundled. Versions are pinned in `native/Directory.Packages.props`. Adding a package means one line there and one line here.

## Direct packages

| Package | Version | License | Used by |
|---|---|---|---|
| Avalonia | 12.1.6 | MIT | App |
| Avalonia.Desktop | 12.1.6 | MIT | App |
| Avalonia.Themes.Fluent | 12.1.6 | MIT | App |
| Avalonia.Fonts.Inter | 12.1.6 | MIT (the Inter font itself is SIL OFL 1.1) | App |
| Avalonia.Headless | 12.1.6 | MIT | App tests (pulled in by Avalonia.Headless.XUnit) |
| Avalonia.Headless.XUnit | 12.1.6 | MIT | App tests |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | ViewModels |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | MIT | Hosting |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | MIT | Core |
| Microsoft.Extensions.Logging | 10.0.15 | MIT | Hosting |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | MIT | Core |
| xunit.v3 | 3.2.2 | Apache-2.0 | every test project |

## Pinned now, referenced by later milestones

These versions are in `native/Directory.Packages.props` already so the milestones that first reference them do not edit the shared file. All three resolved on 2026-12-01.

| Package | Version | License | First referenced by |
|---|---|---|---|
| System.CommandLine | 3.0.0 | MIT | M11 (CLI) |
| StreamJsonRpc | 2.26.150 | MIT | M11 (control channel) |
| ModelContextProtocol | 2.4.0 | Apache-2.0 | M19 (MCP server) |

## Notable transitive packages

| Package | License |
|---|---|
| SkiaSharp and SkiaSharp.NativeAssets.* | MIT (Skia itself is BSD-3-Clause) |
| HarfBuzzSharp and HarfBuzzSharp.NativeAssets.* | MIT (HarfBuzz is MIT) |
| Avalonia.Native, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Win32, Avalonia.X11, Avalonia.FreeDesktop | MIT |
| Avalonia.Angle.Windows.Natives | BSD-3-Clause (ANGLE; Windows only) |
| Avalonia.BuildServices | MIT (build-time telemetry collector; `native/dotnet.sh` sets `AVALONIA_TELEMETRY_OPTOUT=1`) |
| MicroCom.Runtime, Tmds.DBus.Protocol | MIT |
| Microsoft.Extensions.Options, Microsoft.Extensions.Primitives | MIT |
| xunit.v3.* (assert, common, core, runner), xunit.analyzers | Apache-2.0 |
| Microsoft.Testing.Platform and extensions | MIT |
| MessagePack, Nerdbank.MessagePack, Nerdbank.Streams, PolyType, Microsoft.VisualStudio.Threading.Only, Microsoft.VisualStudio.Validation (via StreamJsonRpc) | MIT |
| Newtonsoft.Json (via StreamJsonRpc) | MIT |
| Microsoft.Extensions.AI.Abstractions, ModelContextProtocol.Core (via ModelContextProtocol) | MIT, Apache-2.0 |

## Vendored or downloaded, not yet present

- miniaudio 0.11.26 (public domain or MIT-0), vendored unmodified into `native/shim/stemaudio/` by M9 (present now) and compiled into `libstemaudio`.
- The Demucs model weights are never bundled or committed. They are a user-installed download behind a manifest with a mandatory SHA-256; the Demucs author states they carry no clear license grant and are for research use.
- `ffmpeg` is a user-installed program run as a separate process. Nothing from it is linked or bundled.
