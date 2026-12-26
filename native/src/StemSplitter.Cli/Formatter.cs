using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;

namespace StemSplitter.Cli;

/// <summary>Plain-text output for each command's result; a command without a formatter prints its JSON.</summary>
internal static class Formatter
{
    public static void Write(string command, JsonElement result, TextWriter output)
    {
        switch (command)
        {
            case CommandNames.Split or CommandNames.Export: Split(Read<SplitResult>(result), output); break;
            case CommandNames.LibraryList: LibraryList(Read<LibraryListResult>(result), output); break;
            case CommandNames.LibraryInfo: LibraryInfo(Read<LibraryInfoResult>(result), output); break;
            case CommandNames.LibraryKeep: Keep(Read<KeepResult>(result), output); break;
            case CommandNames.LibraryShare: Share(Read<LibraryShareResult>(result), output); break;
            case CommandNames.AppsList: Apps(Read<AppsListResult>(result), output); break;
            case CommandNames.AppsRemove: output.WriteLine($"Removed {Read<AppsRemoveResult>(result).Id}. It has to ask again."); break;
            case CommandNames.LibraryDelete: output.WriteLine($"Removed {Read<DeleteResult>(result).Id}."); break;
            case CommandNames.ModelsList: Models(Read<ModelsListResult>(result), output); break;
            case CommandNames.ModelsInstall: output.WriteLine(Read<ModelsInstallResult>(result).Message); break;
            case CommandNames.Bench: Bench(Read<BenchResult>(result), output); break;
            case CommandNames.Doctor: Doctor(Read<DoctorResult>(result), output); break;
            case CommandNames.Status: Status(Read<PlayerSnapshotWire>(result), output); break;
            case CommandNames.Levels: Levels(Read<LevelsResult>(result), output); break;
            case CommandNames.Load: Load(Read<LoadResult>(result), output); break;
            case CommandNames.Play or CommandNames.Pause or CommandNames.Seek: Transport(Read<TransportResult>(result), output); break;
            case CommandNames.LoopSet or CommandNames.LoopToggle or CommandNames.LoopClear or CommandNames.LoopBars or CommandNames.LoopShift or CommandNames.LoopScale: output.WriteLine(Loop(Read<LoopResult>(result).Loop)); break;
            case CommandNames.CountInSet or CommandNames.TempoClear: output.WriteLine(CountIn(Read<CountInResult>(result).CountIn)); break;
            case CommandNames.TempoTap:
            {
                var tap = Read<TapTempoResult>(result);
                output.WriteLine(tap.Bpm is { } bpm ? $"{bpm:0.#} bpm ({tap.Taps} taps)" : $"{tap.Taps} tap, tap again.");
                break;
            }
            case CommandNames.StemGain or CommandNames.StemMute or CommandNames.StemSolo or CommandNames.MasterGain or CommandNames.MixerReset or CommandNames.SoloOthers:
                Mixer(Read<MixerResult>(result), output); break;
            case CommandNames.PlaybackSpeed: output.WriteLine($"Speed {Read<PlaybackSpeedResult>(result).Percent} %"); break;
            case CommandNames.TrainerSet or CommandNames.TrainerStop: output.WriteLine(Trainer(Read<TrainerResult>(result).Trainer)); break;
            case CommandNames.PlaybackTranspose: output.WriteLine($"Transpose {Semitones(Read<PlaybackTransposeResult>(result).Semitones)}"); break;
            case CommandNames.DevicesList: Devices(Read<DevicesResult>(result), output); break;
            case CommandNames.SettingsGet or CommandNames.SettingsSet: Settings(Read<SettingsResult>(result), output); break;
            case CommandNames.ShellReveal: output.WriteLine("Shown in the file manager."); break;
            case CommandNames.PermissionsRequest: output.WriteLine($"Permission: {Read<PermissionsResult>(result).State}."); break;
            case CommandNames.CaptureSources: CaptureSources(Read<CaptureSourcesResult>(result), output); break;
            case CommandNames.CaptureStart: CaptureStart(Read<CaptureStartResult>(result), output); break;
            case CommandNames.CaptureStop: CaptureStop(Read<CaptureStopResult>(result), output); break;
            case CommandNames.MonitorSet: Monitor(Read<MonitorSetResult>(result), output); break;
            case CommandNames.RecordStart: output.WriteLine($"Recording to {Read<RecordResult>(result).Path}"); break;
            case CommandNames.RecordStop: RecordStop(Read<RecordResult>(result), output); break;
            default: output.WriteLine(Pretty(result)); break;
        }
    }

    public static string Pretty(JsonElement element) =>
        JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });

    private static T Read<T>(JsonElement result) =>
        result.Deserialize<T>(CommandJson.Options) ?? throw new InvalidOperationException("The reply was empty.");

    private static void Split(SplitResult r, TextWriter o)
    {
        foreach (var file in r.Files) o.WriteLine($"  Saved: {file}");
        o.WriteLine();
        o.WriteLine($"Done! Stems saved to {r.OutputDir}{Path.DirectorySeparatorChar}");
    }

    private static void LibraryList(LibraryListResult r, TextWriter o)
    {
        if (r.Notice is not null) o.WriteLine(r.Notice);
        if (r.Tracks.Count == 0) { o.WriteLine("The library is empty."); return; }
        o.WriteLine($"{"ID",-24} {"Length",-8} {"Parts",-9} Title");
        foreach (var t in r.Tracks)
            o.WriteLine($"{t.Id,-24} {Clock(t.Duration),-8} {t.ChunksReady.Count(x => x) + "/" + t.NumChunks,-9} {t.Title}{(t.Kept == true ? " (kept)" : "")}");
        if (r.Space is { } space) { o.WriteLine(); Space(space, o); }
    }

    private static void Space(LibrarySpace s, TextWriter o) =>
        o.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Kept: {s.KeptBytes / GiB:0.#} GB. Other songs: {s.OtherBytes / GiB:0.#} of {s.MaxBytes / GiB:0.#} GB."));

    private const double GiB = 1024.0 * 1024 * 1024;

    private static void Keep(KeepResult r, TextWriter o) =>
        o.WriteLine(r.Kept ? $"{r.Id} is kept." : $"{r.Id} is no longer kept.");

    private static void Share(LibraryShareResult r, TextWriter o)
    {
        string songs = r.Songs == 1 ? "1 song" : $"{r.Songs} songs";
        o.WriteLine(r.Status switch
        {
            LibraryShareResult.Unsupported => "There is no Play Music Online on Linux, so there is nothing to share with.",
            LibraryShareResult.FolderNamed => $"The song folder was set outside the app: {r.Folder}",
            LibraryShareResult.TurnedOn => "Sharing with Play Music Online is on. " + (r.Restarts
                ? "Stem Splitter restarts and moves your songs as soon as nothing is playing, being split or recorded."
                : "Your songs move the next time Stem Splitter starts."),
            LibraryShareResult.On => $"Sharing with Play Music Online is on. Your songs are in {r.Folder}",
            _ => $"Your songs are not shared with Play Music Online.\n"
                + $"--accept turns it on: {songs} ({(r.Bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} GB) move to {r.Folder}. This can't be turned off again.",
        });
        if (r.Moving) o.WriteLine($"Moving: {r.MoveDone} of {r.MoveTotal}.");
        else if (r.Waiting > 0) o.WriteLine($"Still in use, to be moved later: {r.Waiting}.");
    }

    private static void Apps(AppsListResult r, TextWriter o)
    {
        if (r.Apps.Count == 0) { o.WriteLine("No app may ask for splits."); return; }
        foreach (var a in r.Apps) o.WriteLine($"{a.Id}  {a.Name}, allowed {a.Allowed.ToLocalTime():yyyy-MM-dd}");
    }

    private static void LibraryInfo(LibraryInfoResult r, TextWriter o)
    {
        var t = r.Track;
        o.WriteLine($"{t.Title}");
        o.WriteLine($"  id        {t.Id}");
        o.WriteLine($"  model     {t.Model}");
        o.WriteLine($"  stems     {string.Join(", ", t.Sources)}");
        o.WriteLine($"  length    {Clock(t.Duration)}");
        o.WriteLine($"  separated {t.ChunksReady.Count(x => x)} of {t.NumChunks} parts{(t.Complete ? " (complete)" : "")}");
        if (t.Used is { } used) o.WriteLine($"  last used {used.ToLocalTime():yyyy-MM-dd HH:mm}");
        if (t.Kept == true) o.WriteLine("  kept      yes");
        if (r.Peaks is { } p) o.WriteLine($"  waveform  {p.Buckets} buckets");
    }

    private static void Models(ModelsListResult r, TextWriter o)
    {
        o.WriteLine($"Models from {r.ManifestSource}");
        if (r.Warning is not null) o.WriteLine($"  Note: {r.Warning}");
        foreach (var m in r.Models)
        {
            string state = m.Installed ? "installed" : m.PartialBytes > 0 ? "partly downloaded" : "not installed";
            o.WriteLine($"  {m.Id}{(m.IsDefault ? " (default)" : "")}: {state}, {m.Engine} engine, stems {string.Join(", ", m.Sources)}");
            if (!m.Installed && m.Reason is not null) o.WriteLine($"    {m.Reason}");
            if (!m.Installed && m.DownloadBytes > 0) o.WriteLine($"    Download size: {Megabytes(m.DownloadBytes)}");
            if (m.BuildsFromCheckpoint && m.Source is not null) o.WriteLine($"    Built on this computer from {m.Source}");
            if (m.InstalledUtc is { } built) o.WriteLine($"    Installed {built.ToLocalTime():yyyy-MM-dd HH:mm} in {m.Folder}");
            if (m.BuildsFromCheckpoint)
                o.WriteLine(m.ConsentUtc is { } yes
                    ? $"    You agreed to the download on {yes.ToLocalTime():yyyy-MM-dd HH:mm}."
                    : $"    Setting it up asks for your agreement first: stem-splitter models install {m.Id}");
        }
    }

    private static void Bench(BenchResult r, TextWriter o)
    {
        var b = r.Report;
        o.WriteLine($"{b.Model} on {b.Engine}, {b.Machine.Cpu}");
        o.WriteLine($"  {"load",-22} {b.LoadSeconds,8:0.00} s");
        o.WriteLine($"  {"cold 10 s chunk",-22} {b.ColdChunkSeconds,8:0.00} s");
        o.WriteLine($"  {"warm 10 s chunk",-22} {b.WarmChunkSeconds,8:0.00} s");
        o.WriteLine($"  {"realtime factor",-22} {b.RealtimeFactor,8:0.0} x   ({b.ClipSeconds:0} s clip in {b.ClipProcessSeconds:0.0} s)");
        o.WriteLine($"  {"window p50 / p99",-22} {b.WindowP50Seconds,8:0.000} / {b.WindowP99Seconds:0.000} s");
        o.WriteLine($"  {"peak memory",-22} {Megabytes(b.PeakMemoryBytes),10}");
        o.WriteLine($"  {"tier",-22} {b.Tier.ToString().ToLowerInvariant(),10}");
        if (b.LiveDelaySeconds > 0) o.WriteLine($"  {"live delay",-22} {b.LiveDelaySeconds,8:0.00} s");
        o.WriteLine($"Report written to {r.Path}");
        if (r.Share is { } share)
        {
            o.WriteLine();
            o.WriteLine(share.Summary);
        }
        if (r.SharePath is not null) o.WriteLine($"Short report (hardware and timing only, to send back) written to {r.SharePath}");
    }

    private static void Doctor(DoctorResult r, TextWriter o)
    {
        if (r.Decoder is not null) Check(o, "decoder", r.Decoder);
        Check(o, "ffmpeg", r.FFmpeg);
        Check(o, $"model ({r.ModelId}, {r.Engine} engine)", r.Model);
        o.WriteLine($"[info] tier ({r.Tier.ToString().ToLowerInvariant()}): {r.TierSentence}");
        Check(o, "audio", r.Audio);
        Check(o, "library", r.Library);
        Check(o, "socket", r.Socket);
        if (r.Underruns > 0) o.WriteLine($"[FIX!] playback: the audio device ran out of audio {r.Underruns} time{(r.Underruns == 1 ? "" : "s")} since the player started.");
    }

    private static void Check(TextWriter o, string name, DoctorCheck c)
    {
        // An optional check that is not ok (ffmpeg, while the built-in decoder reads songs) is information, not a fix.
        o.WriteLine($"[{(c.Ok ? " ok " : c.Optional ? "info" : "FIX!")}] {name}: {c.Summary}");
        if (!c.Ok && c.Fix is not null) o.WriteLine($"       {c.Fix}");
        if (!c.Ok && c.FixCommand is not null) o.WriteLine($"       {(c.Optional ? "To install" : "Run")}: {c.FixCommand}");
    }

    private static void Status(PlayerSnapshotWire s, TextWriter o)
    {
        o.WriteLine($"Status: {s.Status.ToString().ToLowerInvariant()}{(s.Mode == StemSplitter.Core.Player.PlayerMode.Live ? " (live)" : "")}");
        if (s.Track is null) { o.WriteLine("No track is open."); }
        else
        {
            o.WriteLine($"Track:  {s.Track.Title} ({s.Track.Id})");
            o.WriteLine($"Time:   {Clock(s.Position)} of {Clock(s.Duration)}");
            if (s.Loop is not null) o.WriteLine($"Loop:   {Loop(s.Loop)}");
            if (s.CountIn is { On: true } ci) o.WriteLine($"Count-in: {CountIn(ci)}");
            if (Math.Abs(s.Speed - 1) > 1e-9) o.WriteLine($"Speed:  {Math.Round(s.Speed * 100)} %");
            if (s.Transpose != 0) o.WriteLine($"Transpose: {Semitones(s.Transpose)}");
            o.WriteLine($"Parts:  {s.ChunksReady.Count(x => x)} of {s.ChunksReady.Count} separated");
            foreach (var stem in s.Stems)
                o.WriteLine($"  {stem.Name,-8} {Db(stem.GainDb),9}{(stem.Mute ? "  muted" : "")}{(stem.Solo ? "  solo" : "")}");
            o.WriteLine($"  {"master",-8} {Db(s.MasterDb),9}");
        }
        o.WriteLine($"Tier:   {s.Tier.ToString().ToLowerInvariant()}");
        o.WriteLine($"Dropouts: {s.Underruns}");
        if (s.Error is not null) o.WriteLine($"Problem: {s.Error}");
    }

    private static void Levels(LevelsResult r, TextWriter o)
    {
        foreach (var s in r.Stems) o.WriteLine($"  {s.Name,-8} {Peak(s.Peak)}");
        o.WriteLine($"  {"master",-8} {Peak(r.Master)}");
    }

    private static void Load(LoadResult r, TextWriter o) =>
        o.WriteLine($"Opened {r.Track.Title} ({Clock(r.Track.Duration)}), {r.Track.ChunksReady.Count(x => x)} of {r.Track.NumChunks} parts separated.");

    private static string Loop(StemSplitter.Core.Player.PlayerLoop? l) =>
        l is null ? "No loop."
            : $"{Clock(l.Start)} to {Clock(l.End)}{l.Snap switch
            {
                StemSplitter.Core.Player.LoopSnap.Bar when l.Bars is { } bars => bars == 1 ? ", 1 bar" : $", {bars} bars",
                StemSplitter.Core.Player.LoopSnap.Beat => ", on the beat",
                _ => "",
            }}, {(l.On ? "on" : "off")}";

    private static string Trainer(StemSplitter.Core.Player.PlayerTrainer? t) =>
        t is null ? "The speed trainer has not been started on this track."
            : $"Speed trainer {(t.On ? "on" : "off")}: from {t.Start} % to {t.Target} %, {(t.Target >= t.Start ? "up" : "down")} {t.Step} % every {t.Every} {(t.Every == 1 ? "pass" : "passes")}"
              + (t.Done ? ", done." : $", pass {t.Pass} of {t.Every}, {t.PassesLeft} {(t.PassesLeft == 1 ? "pass" : "passes")} to go.");

    private static string CountIn(StemSplitter.Core.Player.PlayerCountIn? c) =>
        c is null ? "No count-in in a live session."
            : $"{(c.On ? "on" : "off")}, {Tempo(c)}{(c.FromLoopStart ? ", from the loop's start" : "")}";

    private static string Tempo(StemSplitter.Core.Player.PlayerCountIn c) => c.Source switch
    {
        StemSplitter.Core.Player.TempoSource.Detected => $"{c.Beats} clicks at {c.Bpm:0.#} bpm (detected, {c.Confidence:P0} sure)",
        StemSplitter.Core.Player.TempoSource.Tapped => $"{c.Beats} clicks at {c.Bpm:0.#} bpm (tapped{(c.DetectedBpm is { } d ? $"; detected {d:0.#}" : "")})",
        _ => $"no steady beat found{(c.DetectedBpm is { } d ? $" ({d:0.#} bpm, {c.Confidence:P0} sure)" : "")}: play starts {StemSplitter.Core.Player.CountInMath.PreRollSeconds:0} s early instead",
    };

    private static void Transport(TransportResult r, TextWriter o) =>
        o.WriteLine($"{r.Status.ToString().ToLowerInvariant()} at {Clock(r.Position)}");

    private static void Mixer(MixerResult r, TextWriter o)
    {
        foreach (var s in r.Stems)
            o.WriteLine($"  {s.Name,-8} {Db(s.GainDb),9}{(s.Mute ? "  muted" : "")}{(s.Solo ? "  solo" : "")}");
        o.WriteLine($"  {"master",-8} {Db(r.MasterDb),9}");
        if (r.SoloOthersDb > Core.Mixer.MixerLogic.SoloOthersOff) o.WriteLine($"  soft solo: the others at {Db(r.SoloOthersDb)}");
    }

    private static void Devices(DevicesResult r, TextWriter o)
    {
        if (r.Devices.Count == 0) { o.WriteLine("No devices."); return; }
        foreach (var d in r.Devices) o.WriteLine($"  {d.Id,-40} {d.Name}{(d.IsDefault ? " (default)" : "")}");
    }

    private static void Settings(SettingsResult r, TextWriter o)
    {
        o.WriteLine($"  keep live stems  {(r.KeepLiveStems ? "yes" : "no")}");
        o.WriteLine($"  output device    {r.OutputDevice ?? "(system default)"}");
        o.WriteLine($"  input device     {r.InputDevice ?? "(none)"}");
        o.WriteLine($"  first run done   {(r.FirstRunDone ? "yes" : "no")}");
    }

    private static void CaptureSources(CaptureSourcesResult r, TextWriter o)
    {
        if (r.TierRefusal is not null) o.WriteLine($"Live capture is not offered on this computer: {r.TierRefusal}");
        if (r.Sources.Count == 0) o.WriteLine("Nothing can be captured right now.");
        foreach (var s in r.Sources) o.WriteLine($"  {s.Kind,-7} {s.Name}{(string.Equals(s.Name, s.Id, StringComparison.OrdinalIgnoreCase) ? "" : $"  ({s.Id})")}{(s.Idle ? "  not playing; a capture waits for it" : "")}");
        if (!r.App.Supported) o.WriteLine($"Capturing an app: {r.App.Reason ?? "not available."}");
        if (!r.System.Supported) o.WriteLine($"Capturing the system: {r.System.Reason ?? "not available."}");
        if (!r.Input.Supported) o.WriteLine($"Capturing an input device: {r.Input.Reason ?? "not available."}");
        o.WriteLine($"System audio permission: {PermissionWords(r.SystemAudioPermission)}");
        o.WriteLine($"Microphone permission:   {PermissionWords(r.MicrophonePermission)}");
    }

    private static string PermissionWords(string state) => state switch
    {
        "granted" => "allowed",
        "denied" => "denied (turn it on in the system's privacy settings)",
        "notDetermined" => "not asked yet (the app asks the first time you capture)",
        "unsupported" => "not available here",
        _ => "not known",
    };

    private static void CaptureStart(CaptureStartResult r, TextWriter o)
    {
        string what = r.Kind == "simulate" ? $"Simulating a capture of {r.Source}" : $"Capturing {r.Source}";
        o.WriteLine($"{what}. The separated stems play {r.DelaySeconds:0.0} s after the original{(r.SourceMuted ? ", and the original sound is silenced" : "")}.");
        if (r.KeepingStems) o.WriteLine("The session is added to the library when you stop.");
        o.WriteLine("Mix it with `stem mute`, `stem gain` and `stem solo`; end it with `capture stop`.");
    }

    private static void CaptureStop(CaptureStopResult r, TextWriter o)
    {
        o.WriteLine($"Stopped capturing {r.Source} after {Clock(r.SecondsCaptured)}{(r.LateWindows > 0 ? $"; {r.LateWindows} part{(r.LateWindows == 1 ? "" : "s")} arrived late and played as silence" : "")}.");
        if (r.Kept is { } kept) o.WriteLine($"Kept in the library as \"{kept.Title}\" ({kept.Id}).");
        if (r.RestoredTrack is not null) o.WriteLine($"Back to the track that was open ({r.RestoredTrack}).");
    }

    private static void Monitor(MonitorSetResult r, TextWriter o)
    {
        o.WriteLine($"Monitoring: {(r.On ? "on" : "off")}");
        o.WriteLine($"  input       {r.Device ?? "(system default)"}");
        o.WriteLine($"  level       {Db(r.GainDb)}");
        o.WriteLine($"  microphone  {PermissionWords(r.Microphone)}");
    }

    private static void RecordStop(RecordResult r, TextWriter o)
    {
        o.WriteLine($"Saved {r.Path} ({Clock(r.Seconds)})");
        if (r.Mp3Path is not null) o.WriteLine($"MP3 copy: {r.Mp3Path}");
        if (r.Aligned) o.WriteLine($"The stems were shifted by {r.ShiftMs:0.#} ms to line up with what you played.");
        foreach (var warning in r.Warnings ?? []) o.WriteLine($"Note: {warning}");
    }

    internal static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static string Semitones(int n) => n switch
    {
        0 => "0 (none)",
        1 or -1 => $"{n.ToString("+0;-0", CultureInfo.InvariantCulture)} semitone",
        _ => $"{n.ToString("+0;-0", CultureInfo.InvariantCulture)} semitones",
    };

    private static string Db(double db) => db <= -60 ? "-inf dB" : $"{db.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)} dB";

    private static string Peak(float linear) => linear <= 0 ? "-inf dB" : $"{20 * Math.Log10(linear):0.0} dB";

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:0} MB";
}
