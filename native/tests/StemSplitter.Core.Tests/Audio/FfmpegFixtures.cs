using System.Diagnostics;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Real audio files made once by the user's ffmpeg and kept under <c>native/artifacts/test-fixtures/ffmpeg</c>, so
/// every later slow run reuses them. Delete the folder to regenerate.
/// </summary>
internal static class FfmpegFixtures
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static SystemToolLocator Locator { get; } = new(CurrentOs());

    private static PlatformKind CurrentOs() =>
        OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux;

    public static string FFmpeg =>
        Locator.FFmpeg.Path ?? throw new InvalidOperationException("The slow lane needs ffmpeg on this machine: " + Locator.FFmpeg.Availability.Reason);

    public static string NativeRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("native/StemSplitter.slnx was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The fixture folder, generating any file that is missing.</summary>
    public static string Folder()
    {
        lock (Gate)
        {
            if (_directory is not null) return _directory;
            var dir = Path.Combine(NativeRoot(), "artifacts", "test-fixtures", "ffmpeg");
            System.IO.Directory.CreateDirectory(dir);
            var stereo = "sine=frequency=440:duration=1:sample_rate=44100[a];sine=frequency=660:duration=1:sample_rate=44100[b];[a][b]amerge=inputs=2";
            Make(dir, "stereo.wav", "-filter_complex", stereo);
            Make(dir, "stereo.mp3", "-filter_complex", stereo, "-codec:a", "libmp3lame", "-b:a", "192k");
            Make(dir, "stereo.flac", "-filter_complex", stereo);
            Make(dir, "tagged.mp3", "-filter_complex", stereo, "-codec:a", "libmp3lame", "-b:a", "192k", "-metadata", "title=Test Song", "-metadata", "artist=Test Band");
            Make(dir, "mono.wav", "-f", "lavfi", "-i", "sine=frequency=440:duration=1:sample_rate=44100", "-ac", "1");
            Make(dir, "rate48k.wav", "-filter_complex", "sine=frequency=440:duration=1:sample_rate=48000[a];sine=frequency=660:duration=1:sample_rate=48000[b];[a][b]amerge=inputs=2");
            var notAudio = Path.Combine(dir, "notaudio.txt");
            if (!File.Exists(notAudio)) File.WriteAllText(notAudio, "This is a text file, not music.\n");
            _directory = dir;
            return dir;
        }
    }

    public static string PathOf(string name) => Path.Combine(Folder(), name);

    private static void Make(string dir, string name, params string[] args)
    {
        var target = Path.Combine(dir, name);
        if (File.Exists(target)) return;
        var temp = Path.Combine(dir, "tmp-" + name); // the extension stays last so ffmpeg picks the format from it
        var info = new ProcessStartInfo(FFmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-nostdin", "-v", "error", "-y" }) info.ArgumentList.Add(a);
        foreach (var a in args) info.ArgumentList.Add(a);
        info.ArgumentList.Add(temp);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg could not make {name}: {error}");
        File.Move(temp, target, overwrite: true);
    }
}
