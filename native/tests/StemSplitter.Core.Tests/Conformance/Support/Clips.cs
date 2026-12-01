using System.Diagnostics;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;

namespace StemSplitter.Conformance;

/// <summary>
/// The first minute of each of the owner's test songs, cut once by ffmpeg into float32 WAV files (so a decode of the
/// clip is the decode of the song's first minute, with no 16-bit rounding) and kept under
/// <c>native/artifacts/test-fixtures/m8</c>. Delete the folder to regenerate.
/// </summary>
internal static class Clips
{
    private static readonly object Gate = new();

    public static IToolLocator Locator { get; } = new SystemToolLocator(
        OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux);

    /// <summary>Path of the clip (<paramref name="seconds"/> long) of <c>test-tracks/&lt;number&gt;.m4a</c>.</summary>
    public static string First(int number, int seconds = 60)
    {
        var song = Repo.TestTrack(number);
        var target = Path.Combine(Repo.Fixtures, $"clip-{number}-{seconds}s.wav");
        lock (Gate)
        {
            if (File.Exists(target)) return target;
            Directory.CreateDirectory(Repo.Fixtures);
            var ffmpeg = Locator.FFmpeg.Path ?? throw new InvalidOperationException("The slow lane needs ffmpeg: " + Locator.FFmpeg.Availability.Reason);
            var temp = Path.Combine(Repo.Fixtures, $"tmp-{Environment.ProcessId}-{Path.GetFileName(target)}");
            var info = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "-nostdin", "-v", "error", "-y", "-i", song, "-t", seconds.ToString(), "-c:a", "pcm_f32le", "-f", "wav", temp })
                info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg could not cut {song}: {error}");
            try { File.Move(temp, target, overwrite: false); }
            catch (IOException) { File.Delete(temp); } // another test project made it first
            return target;
        }
    }
}
